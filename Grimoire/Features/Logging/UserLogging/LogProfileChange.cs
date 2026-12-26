// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Logging.UserLogging;

/// <summary>The shell: copies the member as Discord shows them now.</summary>
[UsedImplicitly]
internal sealed class MemberUpdateEvents(EventRunner runner)
    : IEventHandler<GuildMemberUpdatedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, GuildMemberUpdatedEventArgs args)
    {
        var profile = MemberProfile.From(args.Guild.GetGuildId(), args.MemberAfter);
        return runner.Run(LogProfileChange<GrimoireRuntime>.Handler, profile.Guild, () =>
            LogProfileChange<GrimoireRuntime>.Run(profile)
        );
    }
}

/// <summary>
///     A member update. The member's username, display name and avatar are compared with what was last recorded: the
///     last-known cache, or on a miss the newest stored values. What changed is always recorded; it's logged only
///     where the log is on.
/// </summary>
public static class LogProfileChange<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IAttachmentIO>,
        Has<Eff<RT>, IKnownProfilesIO>
{
    public const string Handler = "GuildMemberUpdated";

    public static Eff<RT, Unit> Run(MemberProfile profile) =>
        from known in KnownProfiles<RT>.Find(profile.Guild, profile.User)
        from _ in UserLogTelemetry<RT>.Cache(known.IsSome)
        from stored in Stored(profile, known)
        let changes = ProfileDiff.Of(stored, profile, DiffMode.Update)
        from __ in UserLogTelemetry<RT>.Changes(changes)
        from ___ in Apply(profile, known, stored, changes)
        select unit;

    /// <summary>The cache entry, or on a miss the newest stored values.</summary>
    private static Eff<RT, StoredProfile> Stored(
        MemberProfile profile,
        Option<StoredProfile> known
    ) =>
        known.Match(Eff<RT, StoredProfile>.Pure, () =>
            ProfileHistory<RT>.Latest(profile.Guild, profile.User)
        );

    /// <summary>Nothing changed: a miss fills the cache. Otherwise the change is recorded, then logged.</summary>
    private static Eff<RT, Unit> Apply(
        MemberProfile profile,
        Option<StoredProfile> known,
        StoredProfile stored,
        Seq<ProfileChange> changes
    ) =>
        changes.IsEmpty
            ? Effect.When(
                known.IsNone,
                KnownProfiles<RT>.Claim(profile.Guild, profile.User, None, stored).Map(_ => unit)
            )
            : Record(profile, known, changes);

    /// <summary>Records the change, then posts only if this event moves the cache entry.</summary>
    private static Eff<RT, Unit> Record(
        MemberProfile profile,
        Option<StoredProfile> known,
        Seq<ProfileChange> changes
    ) =>
        from at in Clock<RT>.UtcNow
        from _ in ProfileHistory<RT>.Record(profile, changes, at)
        from claimed in KnownProfiles<RT>.Claim(
            profile.Guild,
            profile.User,
            known,
            StoredProfile.Of(profile)
        )
        from __ in Effect.When(claimed, PostAll(profile, changes, at))
        select unit;

    private static Eff<RT, Unit> PostAll(
        MemberProfile profile,
        Seq<ProfileChange> changes,
        DateTimeOffset at
    ) =>
        changes.Fold(Effect.Done<RT>(), (posted, change) =>
            posted.Bind(_ => Post(profile, change, at))
        );

    private static Eff<RT, Unit> Post(
        MemberProfile profile,
        ProfileChange change,
        DateTimeOffset at
    ) =>
        change switch
        {
            ProfileChange.UsernameChanged(var before, var after) => GuildLogs<RT>.Post(
                GuildLogMessage.Embed(
                    profile.Guild,
                    GuildLogType.UsernameUpdated,
                    at,
                    LogProfileChange.UsernameChanged(profile, before, after, at)
                )
            ),
            ProfileChange.DisplayNameChanged(var before, var after) => GuildLogs<RT>.Post(
                GuildLogMessage.Embed(
                    profile.Guild,
                    GuildLogType.NicknameUpdated,
                    at,
                    LogProfileChange.DisplayNameChanged(profile, before, after, at)
                )
            ),
            ProfileChange.AvatarChanged(var before, var after) => GuildLogs<RT>.Post(
                profile.Guild,
                GuildLogType.AvatarUpdated,
                AvatarLog(profile, before, after, at)
            ),
            ProfileChange.Silent => Effect.Done<RT>(),
        };

    /// <summary>The avatar log, with the new avatar downloaded and attached.</summary>
    private static Eff<RT, GuildLogMessage> AvatarLog(
        MemberProfile profile,
        AvatarUrl before,
        AvatarUrl after,
        DateTimeOffset at
    ) =>
        Attachments<RT>
            .Download([after.Value])
            .Map(files =>
                GuildLogMessage.Of(
                    profile.Guild,
                    GuildLogType.AvatarUpdated,
                    at,
                    AttachmentEmbeds.Build(
                        LogProfileChange.AvatarChanged(profile, before, at),
                        profile.User,
                        files,
                        false
                    )
                )
            );
}

public static class LogProfileChange
{
    /// <summary>The avatar log's lead embed: the old avatar as thumbnail; the new one is attached below it.</summary>
    [Pure]
    public static DiscordEmbedBuilder AvatarChanged(
        MemberProfile member,
        AvatarUrl before,
        DateTimeOffset at
    ) =>
        new DiscordEmbedBuilder()
            .WithAuthor("Avatar Updated")
            .WithDescription(
                $"**User:** {UserLogEmbeds.Mention(member.User)}\n\nOld avatar in thumbnail. New avatar down below"
            )
            .WithThumbnail(before.Value)
            .WithColor(GrimoireColor.Purple)
            .WithTimestamp(at);

    [Pure]
    public static DiscordEmbed DisplayNameChanged(
        MemberProfile member,
        Option<DisplayName> before,
        DisplayName after,
        DateTimeOffset at
    ) =>
        new DiscordEmbedBuilder()
            .WithAuthor("Display Name Updated")
            .AddField("User", UserLogEmbeds.Mention(member.User))
            .AddField("Before", before.Map(name => name.Value).IfNone(LogProfileChange.None), true)
            .AddField("After", after.Value, true)
            .WithThumbnail(member.Avatar.Value)
            .WithTimestamp(at)
            .WithColor(GrimoireColor.Mint)
            .Build();

    [Pure]
    public static DiscordEmbed UsernameChanged(
        MemberProfile member,
        Username before,
        Username after,
        DateTimeOffset at
    ) =>
        new DiscordEmbedBuilder()
            .WithAuthor("Username Updated")
            .AddField("User", UserLogEmbeds.Mention(member.User))
            .AddField("Before", before.Value, true)
            .AddField("After", after.Value, true)
            .WithThumbnail(member.UserAvatarUrl)
            .WithTimestamp(at)
            .WithColor(GrimoireColor.Mint)
            .Build();

    public const string None = "`None`";
}
