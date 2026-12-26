// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Logging.UserLogging;

/// <summary>The shell: copies the member who joined.</summary>
[UsedImplicitly]
internal sealed class MemberJoinEvents(EventRunner runner)
    : IEventHandler<GuildMemberAddedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, GuildMemberAddedEventArgs args)
    {
        var joined = JoinedMember.From(args);
        return runner.Run(RecordJoin<GrimoireRuntime>.Handler, joined.Profile.Guild, () =>
            RecordJoin<GrimoireRuntime>.Run(joined)
        );
    }
}

/// <summary>A member who joined.</summary>
/// <param name="Created">When the account was created.</param>
/// <param name="MemberCount">The guild's members, this one included.</param>
public sealed record JoinedMember(MemberProfile Profile, DateTimeOffset Created, int MemberCount)
{
    [Pure]
    public static JoinedMember From(GuildMemberAddedEventArgs args) =>
        new(
            MemberProfile.From(args.Guild.GetGuildId(), args.Member),
            args.Member.CreationTimestamp,
            args.Guild.MemberCount
        );
}

/// <summary>
///     A join. What changed while the member was away is recorded quietly, whatever the modules say; then the join is
///     logged with the invite it used.
/// </summary>
public static class RecordJoin<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IKnownProfilesIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IInviteTrackerIO>
{
    public const string Handler = "GuildMemberAdded";

    public static Eff<RT, Unit> Run(JoinedMember joined) =>
        from at in Clock<RT>.UtcNow
        from stored in ProfileHistory<RT>.Latest(joined.Profile.Guild, joined.Profile.User)
        let changes = ProfileDiff.Of(stored, joined.Profile, DiffMode.Sync)
        from _ in UserLogTelemetry<RT>.Changes(changes)
        from __ in ProfileHistory<RT>.Record(joined.Profile, changes, at)
        from ___ in KnownProfiles<RT>.Fill(
            joined.Profile.Guild,
            [(joined.Profile.User, StoredProfile.Of(joined.Profile))]
        )
        from ____ in GuildLogs<RT>.Post(
            joined.Profile.Guild,
            GuildLogType.UserJoined,
            JoinLog(joined, at)
        )
        select unit;

    /// <summary>The invite is read only when the join log is on.</summary>
    private static Eff<RT, GuildLogMessage> JoinLog(JoinedMember joined, DateTimeOffset at) =>
        from invite in Invites<RT>.Used(joined.Profile.Guild)
        from _ in UserLogTelemetry<RT>.Invite(invite)
        select GuildLogMessage.Embed(
            joined.Profile.Guild,
            GuildLogType.UserJoined,
            at,
            RecordJoin.Joined(joined, invite, at)
        );
}

/// <summary>Which invite a join used: the guild's invites listed now, compared with the tracked ones.</summary>
public static class Invites<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IInviteTrackerIO>
{
    /// <summary>
    ///     Never fails: a refused listing forgets the guild's invites and is CannotSee; any other failure is logged
    ///     and Unknown, with the state untouched.
    /// </summary>
    public static Eff<RT, InviteUsed> Used(GuildId guild) =>
        from at in Clock<RT>.UtcNow
        from read in Boundary<RT>.Attempt(Discord<RT>.GetInvites(guild))
        from used in Compared(guild, read, at)
        select used;

    private static Eff<RT, InviteUsed> Compared(
        GuildId guild,
        Fin<InviteListing> read,
        DateTimeOffset at
    ) =>
        read.Match(
            listing =>
                InviteTracker<RT>
                    .Listed(guild, listing, at)
                    .Map(match => InviteUsed.Of(match, listing.HasVanityUrl)),
            error =>
                error is Forbidden
                    ? InviteTracker<RT>.Forget(guild).Map(_ => InviteUsed.Of(error, false))
                    : Log<RT>
                        .Warning(
                            Category,
                            Boundary<RT>.ExceptionOf(error),
                            "Could not tell which invite a join used in guild {GuildId}: {Reason}",
                            guild.Value,
                            error.Message
                        )
                        .Map(_ => InviteUsed.Of(error, false))
        );

    private const string Category = "Grimoire.UserLog";
}

public static class RecordJoin
{
    /// <summary>The join log's invite field.</summary>
    [Pure]
    public static string InviteText(InviteUsed invite) =>
        invite switch
        {
            InviteUsed.Invite(var url, var uses, var creator) =>
                $"{url.Value} ({uses} uses)\n**Created By:** {creator.Map(name => name.Value).IfNone("Unknown")}",
            InviteUsed.Several(var urls, var count) => SeveralText(urls, count),
            InviteUsed.Vanity => "Vanity Invite",
            InviteUsed.CannotSee => "Unknown (I need Manage Server to see invites)",
            InviteUsed.Unknown => "Unknown Invite",
        };

    [Pure]
    public static DiscordEmbed Joined(JoinedMember joined, InviteUsed invite, DateTimeOffset at)
    {
        var isNew = joined.Created > at - NewAccount;
        var embed = new DiscordEmbedBuilder()
            .WithAuthor("User Joined")
            .AddField("Name", UserLogEmbeds.Mention(joined.Profile.User), true)
            .AddField("Created", Formatter.Timestamp(joined.Created), true)
            .AddField("Invite Used", InviteText(invite))
            .WithColor(isNew ? GrimoireColor.Yellow : GrimoireColor.Green)
            .WithThumbnail(joined.Profile.Avatar.Value)
            .WithFooter($"Total Members: {joined.MemberCount}")
            .WithTimestamp(at);
        return (
            isNew
                ? embed.AddField("New Account", $"Created {Formatter.Timestamp(joined.Created)}")
                : embed
        ).Build();
    }

    /// <summary>An account younger than this is flagged on its join.</summary>
    public static readonly TimeSpan NewAccount = TimeSpan.FromDays(7);

    /// <summary>"Unknown Invite (one of a, b, c)", with "and N more" past the URLs shown.</summary>
    private static string SeveralText(Seq<InviteUrl> urls, int count)
    {
        var shown = string.Join(", ", urls.Map(url => url.Value));
        return count > urls.Count
            ? $"Unknown Invite (one of {shown} and {count - urls.Count} more)"
            : $"Unknown Invite (one of {shown})";
    }
}
