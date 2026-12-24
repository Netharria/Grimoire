// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Logging.UserLogging;

/// <summary>
///     The shell: at startup and when the bot joins a guild, copies each guild's members from DSharpPlus's cache. When
///     a guild goes away (the bot removed, or Discord's outage), forgets its
///     members' last-known values.
/// </summary>
[UsedImplicitly]
internal sealed class ProfileSyncEvents(EventRunner runner)
    : IEventHandler<GuildDownloadCompletedEventArgs>,
        IEventHandler<GuildCreatedEventArgs>,
        IEventHandler<GuildDeletedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, GuildCreatedEventArgs args)
    {
        var guild = GuildMembers.From(args.Guild);
        return runner.Run(SyncProfiles<GrimoireRuntime>.Handler, guild.Guild, () =>
            SyncProfiles<GrimoireRuntime>.Run([guild])
        );
    }

    public Task HandleEventAsync(DiscordClient sender, GuildDeletedEventArgs args)
    {
        var guild = args.Guild.GetGuildId();
        return runner.Run(SyncProfiles<GrimoireRuntime>.ForgetHandler, guild, () =>
            KnownProfiles<GrimoireRuntime>.ForgetGuild(guild)
        );
    }

    public Task HandleEventAsync(DiscordClient sender, GuildDownloadCompletedEventArgs args)
    {
        var guilds = toSeq(args.Guilds.Values.Select(GuildMembers.From).ToArray());
        return runner.Run(SyncProfiles<GrimoireRuntime>.Handler, None, () =>
            SyncProfiles<GrimoireRuntime>.Run(guilds)
        );
    }
}

/// <summary>A guild's members, as the guild download cached them.</summary>
public sealed record GuildMembers(GuildId Guild, Seq<MemberProfile> Members)
{
    [Pure]
    public static GuildMembers From(DiscordGuild guild)
    {
        var id = guild.GetGuildId();
        return new GuildMembers(
            id,
            toSeq(guild.Members.Values.Select(member => MemberProfile.From(id, member)).ToArray())
        );
    }
}

/// <summary>
///     Records what changed while the bot couldn't see it, quietly, for every member of each guild, and fills the
///     last-known cache. Each guild on its own: a failure is logged, and the next guild still syncs.
/// </summary>
public static class SyncProfiles<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IKnownProfilesIO>
{
    public const string Handler = "ProfileSync";

    public static Eff<RT, Unit> Run(Seq<GuildMembers> guilds) =>
        from written in SyncEach(guilds)
        let members = guilds.Sum(guild => guild.Members.Count)
        from _ in UserLogTelemetry<RT>.Synced(members, written)
        from __ in Log<RT>.Information(
            Category,
            "The profile sync saw {Members} members in {Guilds} guilds and recorded {Usernames} usernames, {DisplayNames} display names and {Avatars} avatars",
            members,
            guilds.Count,
            written.Usernames,
            written.DisplayNames,
            written.Avatars
        )
        select unit;

    private static readonly UserLogSql.RecordedCounts _nothing = new(0, 0, 0);

    /// <summary>What every guild wrote, added up, each guild synced one after another.</summary>
    private static Eff<RT, UserLogSql.RecordedCounts> SyncEach(Seq<GuildMembers> guilds) =>
        guilds.Fold(Eff<RT, UserLogSql.RecordedCounts>.Pure(_nothing), (total, guild) =>
            total.Bind(sum =>
                Attempted(guild)
                    .Map(one => new UserLogSql.RecordedCounts(
                        sum.Usernames + one.Usernames,
                        sum.DisplayNames + one.DisplayNames,
                        sum.Avatars + one.Avatars
                    ))
            )
        );

    private static Eff<RT, UserLogSql.RecordedCounts> Attempted(GuildMembers guild) =>
        Boundary<RT>
            .Attempt(Sync(guild))
            .Bind(result =>
                result.Match(Eff<RT, UserLogSql.RecordedCounts>.Pure, error =>
                    SyncFailed(guild, error)
                )
            );

    /// <summary>A failed sync is logged and counts nothing; at shutdown it fails.</summary>
    private static Eff<RT, UserLogSql.RecordedCounts> SyncFailed(GuildMembers guild, Error error) =>
        Boundary<RT>.ShuttingDown.Bind(shuttingDown =>
            shuttingDown
                ? Eff<RT, UserLogSql.RecordedCounts>.Fail(error)
                : Log<RT>
                    .Warning(
                        Category,
                        Boundary<RT>.ExceptionOf(error),
                        "Could not sync the profiles of guild {GuildId}: {Reason}",
                        guild.Guild.Value,
                        error.Message
                    )
                    .Map(_ => _nothing)
        );

    /// <summary>
    ///     The guild's members, the newest stored value of each, the ones that differ, then one insert per table.
    /// </summary>
    public static Eff<RT, UserLogSql.RecordedCounts> Sync(GuildMembers guild) =>
        from at in Clock<RT>.UtcNow
        from stored in Stored(guild)
        let writes = Writes(guild, stored)
        from written in Write(guild.Guild, writes, at)
        from _ in KnownProfiles<RT>.Fill(
            guild.Guild,
            guild.Members.Map(member => (member.User, StoredProfile.Of(member)))
        )
        select written;

    /// <summary>The newest stored values of every member, streamed.</summary>
    private static Eff<RT, HashMap<UserId, StoredProfile>> Stored(GuildMembers guild) =>
        Db<RT>.Fold<UserLogSql.LatestOfRow, HashMap<UserId, StoredProfile>>(
            UserLogSql.LatestOf(guild.Guild, guild.Members.Map(member => member.User)),
            HashMap<UserId, StoredProfile>(),
            (found, row) => found.AddOrUpdate(row.Id, row.ToStored())
        );

    /// <summary>Each member whose stored values differ, with the values to record. Pure.</summary>
    [Pure]
    public static Seq<(MemberProfile Profile, Seq<ProfileField> Fields)> Writes(
        GuildMembers guild,
        HashMap<UserId, StoredProfile> stored
    ) =>
        guild
            .Members.Map(member =>
                (
                    member,
                    ProfileDiff
                        .Of(stored.Find(member.User).IfNone(Unrecorded), member, DiffMode.Sync)
                        .Map(change => change.Field)
                )
            )
            .Filter(write => !write.Item2.IsEmpty);

    private static StoredProfile Unrecorded => new(None, new StoredDisplayName.Missing(), None);

    private static Eff<RT, UserLogSql.RecordedCounts> Write(
        GuildId guild,
        Seq<(MemberProfile Profile, Seq<ProfileField> Fields)> writes,
        DateTimeOffset at
    ) =>
        writes.IsEmpty
            ? Eff<RT, UserLogSql.RecordedCounts>.Pure(_nothing)
            : Db<RT>.WriteReturning<UserLogSql.RecordedCounts>(
                UserLogSql.RecordMany(guild, writes, at)
            );

    public const string ForgetHandler = "ProfileForget";
    private const string Category = "Grimoire.UserLog";
}
