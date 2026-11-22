// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>The command's arguments, as the shell copied them (spec 3.5, section 3.1). Unchecked.</summary>
/// <param name="Duration">The length as typed: "2h", "5 minutes". Validation parses it.</param>
/// <param name="ModeratorName">The moderator's username, for the audit-log reason.</param>
public sealed record LockInput(
    TargetInput Target,
    ActingMembers Acting,
    string ModeratorName,
    string Duration,
    string? Reason);

/// <summary>A lock that may go ahead. Only <see cref="Validate" /> makes one.</summary>
public sealed record LockRequest
{
    private LockRequest(GuildId guild, ModeratorId moderator, string moderatorName, ActingMembers acting,
        TargetInput target, ModerationDuration duration, Option<ModerationReason> reason, DateTimeOffset at)
    {
        this.Guild = guild;
        this.Moderator = moderator;
        this.ModeratorName = moderatorName;
        this.Acting = acting;
        this.Target = target;
        this.Duration = duration;
        this.Reason = reason;
        this.At = ItemState.Stored(at);
    }

    public GuildId Guild { get; }
    public ModeratorId Moderator { get; }
    public string ModeratorName { get; }
    public ActingMembers Acting { get; }

    /// <summary>A known channel's kind is checked here; a text id's is checked once it's looked up.</summary>
    public TargetInput Target { get; }

    public ModerationDuration Duration { get; }
    public Option<ModerationReason> Reason { get; }

    /// <summary>The invocation's time, to the microsecond: the lock's key, the reply's and the log's.</summary>
    public DateTimeOffset At { get; }

    /// <summary>Pure and applicative (Q2a): the guild, the duration (Q31), the target's kind, the reason (Q30).</summary>
    public static Validation<Error, LockRequest> Validate(Invocation invocation, LockInput input) =>
        (ModerationChecks.InGuild(invocation),
            ModerationDuration.Parse(input.Duration),
            LockChecks.KindOf(input.Target),
            ModerationChecks.OptionalReason(input.Reason))
        .Apply((guild, duration, _, reason) => new LockRequest(guild, new ModeratorId(invocation.User.Value),
            input.ModeratorName, input.Acting, input.Target, duration, reason, invocation.CreatedAt))
        .As();

    /// <summary>The audit log's reason for the overwrite: who asked, and why.</summary>
    public string AuditReason => LockChecks.AuditReason("Locked", this.ModeratorName, this.Reason);
}

/// <summary>The checks <c>/Lock</c> and <c>/Unlock</c> share (spec 3.5, sections 2.1 and 2.3).</summary>
public static class LockChecks
{
    /// <summary>A known channel's kind; a text id passes until it's looked up.</summary>
    [Pure]
    public static Validation<Error, Unit> KindOf(TargetInput target) => target switch
    {
        TargetInput.Known(var channel) => LockTarget.Of(channel).Map(_ => unit),
        TargetInput.ById => Success<Error, Unit>(unit),
        _ => throw new UnreachableException($"Unhandled target {target}.")
    };

    /// <summary>"Locked by name" or "Locked by name: reason", for the audit log.</summary>
    [Pure]
    public static string AuditReason(string action, string moderatorName, Option<ModerationReason> reason) =>
        reason.Match(value => $"{action} by {moderatorName}: {value.Value}", () => $"{action} by {moderatorName}");

    [Pure]
    public static NotFound NotInThisServer(ChannelId channel) =>
        new($"I can't find <#{channel.Value}> in this server.");
}

/// <summary>The effects of the shared checks.</summary>
public static class LockChecks<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>
    ///     The target: a known channel as it is, a text id looked up. An id that isn't a channel of this server is
    ///     <c>NotFound</c> (spec 3.5, section 2.1.1); a kind that can't be locked is <c>Invalid</c>.
    /// </summary>
    public static Eff<RT, LockTarget> Resolve(GuildId guild, TargetInput input) =>
        from channel in input switch
        {
            TargetInput.Known(var known) => Eff<RT, ChannelSnapshot>.Pure(known),
            TargetInput.ById(var id) =>
                from found in Effect.OrNone(Discord<RT>.GetChannel(id))
                from inGuild in Effect.Require<RT, ChannelSnapshot>(
                    found.Filter(channel => channel.Guild.Exists(owner => owner == guild)),
                    LockChecks.NotInThisServer(id))
                select inGuild,
            _ => throw new UnreachableException($"Unhandled target {input}.")
        }
        from target in Effect.Validated<RT, LockTarget>(LockTarget.Of(channel))
        select target;

    /// <summary>The moderator needs Manage Messages in the target, not only where they ran the command (M-4).</summary>
    public static Eff<RT, Unit> Moderator(GuildId guild, LockTarget target, UserId moderator) =>
        from permissions in Discord<RT>.PermissionsIn(guild, target.Snapshot.Id, moderator)
        from _ in LockPermissions.ModeratorCan(permissions)
            ? Effect.Done<RT>()
            : Eff<RT, Unit>.Fail(LockPermissions.ModeratorRefusal(target.Snapshot.Id))
        select unit;

    /// <summary>
    ///     What the bot needs to change the target (spec 3.5, section 2.1, OQ-6), checked before anything is recorded
    ///     (KI-04's intent; KI-102 for <c>/Unlock</c>). Returns the channel's overwrites, which the caller reads next.
    /// </summary>
    public static Eff<RT, Seq<OverwriteSnapshot>> Bot(GuildId guild, LockTarget target, MemberSnapshot bot) =>
        from inTarget in Discord<RT>.PermissionsIn(guild, target.Snapshot.Id, bot.User.Id)
        from inParent in target is LockTarget.Channel && target.Snapshot.Parent.Case is ChannelId parent
            ? Discord<RT>.PermissionsIn(guild, parent, bot.User.Id).Map(Some)
            : Eff<RT, Option<DiscordPermissions>>.Pure(None)
        from overwrites in target is LockTarget.Channel
            ? Discord<RT>.GetOverwrites(guild, target.Snapshot.Id)
            : Eff<RT, Seq<OverwriteSnapshot>>.Pure([])
        from _ in LockPermissions.BotLacks(target, inTarget, bot.Permissions, inParent,
                Overwrites.BotAllows(overwrites, bot))
            .Match(
                Some: missing => Eff<RT, Unit>.Fail(LockPermissions.BotRefusal(guild, target.Snapshot.Id, missing)),
                None: Effect.Done<RT>)
        select overwrites;
}

/// <summary>
///     Everything <c>/Lock</c> does, in order (spec 3.5, section 2.1): the target, the checks that can refuse before
///     anything is recorded, the record, the first try at the overwrite, then the reply. The processor retries
///     anything this try couldn't do.
/// </summary>
public static class LockChannel<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>,
    Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, IThreadLockIO>
{
    public const string Action = "lock";

    public static Eff<RT, Reply> Run(LockRequest request) =>
        from target in LockChecks<RT>.Resolve(request.Guild, request.Target)
        from _ in LockChecks<RT>.Moderator(request.Guild, target, new UserId(request.Moderator.Value))
        from overwrites in LockChecks<RT>.Bot(request.Guild, target, request.Acting.Bot)
        from application in target switch
        {
            LockTarget.Channel channel => LockTheChannel(request, channel, overwrites),
            LockTarget.Thread => LockTheThread(request, target),
            _ => throw new UnreachableException($"Unhandled lock target {target}.")
        }
        from __ in ModerationTelemetry<RT>.Acted(Action)
        from ___ in LockTelemetry<RT>.Applied(application, LockTelemetry.ViaCommand, LockTelemetry.KindOf(target))
        select Reply.Of(LockEmbeds.Locked(request, target, application))
            .Logged(request.Guild, GuildLogType.Moderation, request.At);

    /// <summary>
    ///     Captures @everyone's lock bits, records the lock, then sets the overwrite. A lock on a locked channel keeps
    ///     the first lock's bits (MOD-151); the overwrite is already locked, so nothing is sent.
    /// </summary>
    private static Eff<RT, LockApplication> LockTheChannel(LockRequest request, LockTarget.Channel target,
        Seq<OverwriteSnapshot> overwrites)
    {
        var current = Overwrites.Everyone(overwrites, request.Guild);
        var captured = LockPermissions.Capture(current, target.LockSet);
        return from channelLock in LockActions<RT>.Record(new NewChannelLock(Order(request, target),
                captured.Allowed, captured.Denied))
            from application in LockActions<RT>.Set(channelLock, target.LockSet, current, request.AuditReason)
            from _ in application is LockApplication.ChannelGone
                ? Db<RT>.Execute(LockSql.ExpireChannel(channelLock, request.At, Some(ItemFailure.TargetGone)))
                    .Map(_ => unit)
                : Effect.Done<RT>()
            select application;
    }

    /// <summary>A thread lock changes nothing in Discord: it's Active from the commit (OQ-1), in the index at once.</summary>
    private static Eff<RT, LockApplication> LockTheThread(LockRequest request, LockTarget target) =>
        LockActions<RT>.Record(new NewThreadLock(Order(request, target)))
            .Map(threadLock => (LockApplication)new LockApplication.Applied(threadLock.SetAt));

    private static LockOrder Order(LockRequest request, LockTarget target) =>
        new(request.Guild, target.Snapshot.Id, request.Moderator, request.At, request.Duration, request.Reason);
}

/// <summary>The telemetry the lock effects add (spec 3.5, section 7). Every tag is bounded.</summary>
public static class LockTelemetry
{
    public const string ViaCommand = "command";
    public const string ViaProcessor = "processor";
    public const string Channel = "channel";
    public const string Thread = "thread";

    [Pure]
    public static string KindOf(LockTarget target) => target is LockTarget.Thread ? Thread : Channel;

    [Pure]
    public static string Of(LockApplication application) => application switch
    {
        LockApplication.Applied => "applied",
        LockApplication.Queued => "queued",
        LockApplication.ChannelGone => "channel_gone",
        _ => throw new UnreachableException($"Unhandled lock application {application}.")
    };
}

public static class LockTelemetry<RT> where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>Tags the root span with how the lock went, and counts an activation.</summary>
    public static Eff<RT, Unit> Applied(LockApplication application, string via, string kind) =>
        from _ in Telemetry<RT>.Tag(Tags.Of((TelemetryNames.LockApplication, LockTelemetry.Of(application)),
            (TelemetryNames.LockKind, kind)))
        from __ in application is LockApplication.Applied { Activated: true }
            ? Transition("activated", via, kind)
            : Effect.Done<RT>()
        select unit;

    /// <summary>A lock changing state: <c>activated</c>, <c>expired</c>, <c>gave_up</c> or <c>removed</c>.</summary>
    public static Eff<RT, Unit> Transition(string transition, string via, string kind) =>
        Telemetry<RT>.Count(Counter.LockTransitions,
            Tags.Of((TelemetryNames.LockTransition, transition), (TelemetryNames.LockVia, via),
                (TelemetryNames.LockKind, kind)));
}

/// <summary>The lock's embeds and log lines (spec 3.5, section 3.8). Pure.</summary>
public static class LockEmbeds
{
    /// <summary>The reply, and the mod log post (UX 1): Channel, Moderator and Length, then Reason, and Status when not on.</summary>
    [Pure]
    public static DiscordEmbed Locked(LockRequest request, LockTarget target, LockApplication application)
    {
        var embed = new DiscordEmbedBuilder()
            .WithAuthor("Lock")
            .AddField("Channel", Mention(target.Snapshot.Id), true)
            .AddField("Moderator", ModerationEmbeds.Mention(request.Moderator), true)
            .AddField("Length", request.Duration.ToString(), true)
            .WithColor(GrimoireColor.Purple)
            .WithTimestamp(request.At);
        request.Reason.IfSome(reason => embed.AddField("Reason", reason.Value));
        LockWording.Status(application).IfSome(status => embed.AddField("Status", status));
        return embed.Build();
    }

    /// <summary>The <c>/Unlock</c> reply and log (UX 1, UX 4).</summary>
    [Pure]
    public static DiscordEmbed Unlocked(ChannelId channel, ModeratorId moderator, Option<ModerationReason> reason,
        DateTimeOffset at)
    {
        var embed = new DiscordEmbedBuilder()
            .WithAuthor("Unlock")
            .AddField("Channel", Mention(channel), true)
            .AddField("Moderator", ModerationEmbeds.Mention(moderator), true)
            .WithColor(GrimoireColor.Purple)
            .WithTimestamp(at);
        reason.IfSome(value => embed.AddField("Reason", value.Value));
        return embed.Build();
    }

    /// <summary>The expiry's announcement in the channel and its log line (today's text).</summary>
    [Pure]
    public static string ExpiredLog(ChannelId channel) => $"Lock on {Mention(channel)} has expired.";

    /// <summary>A queued lock that's now in force (UX 3).</summary>
    [Pure]
    public static string NowInForceLog(ChannelId channel) => $"Lock on {Mention(channel)} is now in force.";

    /// <summary>A Pending lock that ran out before it could be applied (UX 3).</summary>
    [Pure]
    public static string EndedUnappliedLog(ChannelId channel) =>
        $"Lock on {Mention(channel)} ended before it could be applied.";

    /// <summary>An expiry that gave up (TD-4, OQ-7): the channel may still be locked.</summary>
    [Pure]
    public static string GaveUpLog(ChannelId channel, ItemFailure failure) =>
        $"Lock on {Mention(channel)} ended, but I couldn't restore its permissions: {GaveUpWhy(failure)}. "
        + $"Run `/Unlock` on it once I have **Manage Roles** there.";

    [Pure]
    public static string Mention(ChannelId channel) => $"<#{channel.Value}>";

    [Pure]
    private static string GaveUpWhy(ItemFailure failure) => failure switch
    {
        ItemFailure.Refused => "I'm not allowed to (Manage Roles in that channel)",
        ItemFailure.Defect => "something went wrong",
        ItemFailure.TargetGone => "the channel no longer exists",
        ItemFailure.RoleGone => "something went wrong",
        _ => throw new UnreachableException($"Unhandled failure {failure}.")
    };
}
