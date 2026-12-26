// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.ChannelLocks;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>The effects of the shared checks.</summary>
public static class LockChecks<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>
    ///     The target: a known channel as it is, a text id looked up. An id that isn't a channel of this server is
    ///     <c>NotFound</c>; a kind that can't be locked is <c>Invalid</c>.
    /// </summary>
    public static Eff<RT, LockTarget> Resolve(GuildId guild, TargetInput input) =>
        from channel in ChannelOf(guild, input)
        from target in Effect.Validated<RT, LockTarget>(LockTarget.Of(channel))
        select target;

    /// <summary>A known channel as it is; a text id looked up, and kept only if it's this server's.</summary>
    private static Eff<RT, ChannelSnapshot> ChannelOf(GuildId guild, TargetInput input) =>
        input switch
        {
            TargetInput.Known(var known) => Eff<RT, ChannelSnapshot>.Pure(known),
            TargetInput.ById(var id) => from found in Effect.OrNone(Discord<RT>.GetChannel(id))
            from inGuild in Effect.Require<RT, ChannelSnapshot>(
                found.Filter(channel => channel.Guild.Exists(owner => owner == guild)),
                LockChecks.NotInThisServer(id)
            )
            select inGuild,
        };

    /// <summary>The moderator needs Manage Messages (or Administrator) in the target itself.</summary>
    public static Eff<RT, Unit> Moderator(GuildId guild, LockTarget target, UserId moderator) =>
        from permissions in Discord<RT>.PermissionsIn(guild, target.Snapshot.Id, moderator)
        from _ in Effect.Unless(
            LockRules.ModeratorCan(permissions),
            Eff<RT, Unit>.Fail(LockRules.ModeratorRefusal(target.Snapshot.Id))
        )
        select unit;

    /// <summary>
    ///     What the bot needs to change the target, checked before anything is recorded. Returns the channel's
    ///     overwrites, which the caller reads next.
    /// </summary>
    public static Eff<RT, Seq<OverwriteSnapshot>> Bot(
        GuildId guild,
        LockTarget target,
        MemberSnapshot bot
    ) =>
        from inTarget in Discord<RT>.PermissionsIn(guild, target.Snapshot.Id, bot.User.Id)
        from inParent in InParent(guild, target, bot)
        from overwrites in OverwritesOf(guild, target)
        from _ in LockPermissions
            .BotLacks(
                target,
                inTarget,
                bot.Permissions,
                inParent,
                Overwrites.BotAllows(overwrites, bot)
            )
            .Match(
                missing =>
                    Eff<RT, Unit>.Fail(
                        LockRules.BotRefusal(
                            guild,
                            target.Snapshot,
                            missing,
                            LockRules.RemedyFor(target, missing, inTarget)
                        )
                    ),
                Effect.Done<RT>
            )
        select overwrites;

    /// <summary>The bot's permissions in a channel's category, which the overwrite rule reads.</summary>
    private static Eff<RT, Option<DiscordPermissions>> InParent(
        GuildId guild,
        LockTarget target,
        MemberSnapshot bot
    ) =>
        target is LockTarget.Channel && target.Snapshot.Parent.Case is ChannelId parent
            ? Discord<RT>.PermissionsIn(guild, parent, bot.User.Id).Map(Some)
            : Eff<RT, Option<DiscordPermissions>>.Pure(None);

    /// <summary>A channel's overwrites; a thread has none of its own, so there's nothing to read.</summary>
    private static Eff<RT, Seq<OverwriteSnapshot>> OverwritesOf(GuildId guild, LockTarget target) =>
        target is LockTarget.Channel
            ? Discord<RT>.GetOverwrites(guild, target.Snapshot.Id)
            : Eff<RT, Seq<OverwriteSnapshot>>.Pure([]);
}

/// <summary>The checks <c>/Lock</c> and <c>/Unlock</c> share.</summary>
public static class LockChecks
{
    /// <summary>A known channel's kind; a text id passes until it's looked up.</summary>
    [Pure]
    public static Validation<Error, Unit> KindOf(TargetInput target) =>
        target switch
        {
            TargetInput.Known(var channel) => LockTarget.Of(channel).Map(_ => unit),
            TargetInput.ById => Success<Error, Unit>(unit),
        };

    /// <summary>"Locked by name" or "Locked by name: reason", for the audit log.</summary>
    [Pure]
    public static string AuditReason(
        string action,
        string moderatorName,
        Option<ModerationReason> reason
    ) =>
        reason.Match(
            value => $"{action} by {moderatorName}: {value.Value}",
            () => $"{action} by {moderatorName}"
        );

    [Pure]
    public static NotFound NotInThisServer(ChannelId channel) =>
        new($"I can't find <#{channel.Value}> in this server.");
}
