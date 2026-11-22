// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>The command's arguments, as the shell copied them (spec 3.5, section 3.1). Unchecked.</summary>
public sealed record UnlockInput(TargetInput Target, ActingMembers Acting, string ModeratorName, string? Reason);

/// <summary>An unlock that may go ahead. Only <see cref="Validate" /> makes one.</summary>
public sealed record UnlockRequest
{
    private UnlockRequest(GuildId guild, ModeratorId moderator, string moderatorName, ActingMembers acting,
        TargetInput target, Option<ModerationReason> reason, DateTimeOffset at)
    {
        this.Guild = guild;
        this.Moderator = moderator;
        this.ModeratorName = moderatorName;
        this.Acting = acting;
        this.Target = target;
        this.Reason = reason;
        this.At = ItemState.Stored(at);
    }

    public GuildId Guild { get; }
    public ModeratorId Moderator { get; }
    public string ModeratorName { get; }
    public ActingMembers Acting { get; }
    public TargetInput Target { get; }

    /// <summary>The optional reason (UX 4), stored in the row's <c>RemoveReason</c> (TD-2).</summary>
    public Option<ModerationReason> Reason { get; }

    public DateTimeOffset At { get; }

    public string AuditReason => LockChecks.AuditReason("Unlocked", this.ModeratorName, this.Reason);

    /// <summary>Pure and applicative (Q2a): the guild, the target's kind, the reason.</summary>
    public static Validation<Error, UnlockRequest> Validate(Invocation invocation, UnlockInput input) =>
        (ModerationChecks.InGuild(invocation),
            LockChecks.KindOf(input.Target),
            ModerationChecks.OptionalReason(input.Reason))
        .Apply((guild, _, reason) => new UnlockRequest(guild, new ModeratorId(invocation.User.Value),
            input.ModeratorName, input.Acting, input.Target, reason, invocation.CreatedAt))
        .As();
}

/// <summary>What <c>/Unlock</c> has to do, from what it found (spec 3.5, section 3.5). Pure: <see cref="Of" />.</summary>
public abstract record UnlockCase
{
    private UnlockCase()
    {
    }

    public sealed record NotLocked : UnlockCase;

    /// <summary>In force: restore the overwrite, then Removed.</summary>
    public sealed record Channel(ChannelLock Lock) : UnlockCase;

    /// <summary>In force: Removed, and out of the index.</summary>
    public sealed record Thread(ThreadLock Lock) : UnlockCase;

    /// <summary>The expiry gave up and the channel may still be locked (OQ-7): restore only; the lock did end.</summary>
    public sealed record GaveUp(ChannelLock Lock) : UnlockCase;

    [Pure]
    public static UnlockCase Of(LockTarget target, Option<ChannelLock> channelInForce, Option<ThreadLock> threadInForce,
        Option<ChannelLock> latest) => target switch
    {
        LockTarget.Thread => threadInForce.Match<UnlockCase>(found => new Thread(found), () => new NotLocked()),
        LockTarget.Channel => channelInForce.Match<UnlockCase>(
            found => new Channel(found),
            () => latest
                .Filter(found => found.State is ItemState.Expired
                                 && found.Retry.LastFailure.Exists(failure => failure is ItemFailure.Refused
                                     or ItemFailure.Defect))
                .Match<UnlockCase>(found => new GaveUp(found), () => new NotLocked())),
        _ => throw new UnreachableException($"Unhandled lock target {target}.")
    };
}

/// <summary>
///     Everything <c>/Unlock</c> does, in order (spec 3.5, section 2.3): the target, the moderator's check, the case,
///     then the overwrite before the record, so a refusal leaves the lock in force to try again.
/// </summary>
public static class UnlockChannel<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>,
    Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, IThreadLockIO>
{
    public const string Action = "unlock";

    public static Eff<RT, Reply> Run(UnlockRequest request) =>
        from target in LockChecks<RT>.Resolve(request.Guild, request.Target)
        from _ in LockChecks<RT>.Moderator(request.Guild, target, new UserId(request.Moderator.Value))
        from found in Find(request.Guild, target)
        from __ in found switch
        {
            UnlockCase.NotLocked => Eff<RT, Unit>.Fail(new NotFound($"{LockEmbeds.Mention(target.Snapshot.Id)} is not locked.")),
            UnlockCase.Channel(var channelLock) =>
                from checkedBot in LockChecks<RT>.Bot(request.Guild, target, request.Acting.Bot)
                from restored in LockActions<RT>.Restore(channelLock, target.Snapshot, request.AuditReason)
                from removed in Db<RT>.Execute(LockSql.RemoveChannel(request.Guild, target.Snapshot.Id,
                    request.Moderator, request.Reason, request.At))
                from counted in Counted(removed, LockTelemetry.Channel)
                select unit,
            UnlockCase.Thread =>
                from removed in Db<RT>.Execute(LockSql.RemoveThread(request.Guild, target.Snapshot.Id,
                    request.Moderator, request.Reason, request.At))
                from unindexed in ThreadLocks<RT>.Remove(request.Guild, target.Snapshot.Id)
                from counted in Counted(removed, LockTelemetry.Thread)
                select unit,
            UnlockCase.GaveUp(var channelLock) =>
                from checkedBot in LockChecks<RT>.Bot(request.Guild, target, request.Acting.Bot)
                from restored in LockActions<RT>.Restore(channelLock, target.Snapshot, request.AuditReason)
                select unit,
            _ => throw new UnreachableException($"Unhandled unlock case {found}.")
        }
        from ___ in ModerationTelemetry<RT>.Acted(Action)
        select Reply.Of(LockEmbeds.Unlocked(target.Snapshot.Id, request.Moderator, request.Reason, request.At))
            .Logged(request.Guild, GuildLogType.Moderation, request.At);

    private static Eff<RT, UnlockCase> Find(GuildId guild, LockTarget target) =>
        target is LockTarget.Thread
            ? Db<RT>.QueryOptional<LockSql.ThreadLockRecord>(LockSql.ThreadInForce(guild, target.Snapshot.Id))
                .Map(row => UnlockCase.Of(target, None, row.Map(found => found.ToLock()), None))
            : from inForce in Db<RT>.QueryOptional<LockSql.ChannelLockRecord>(
                  LockSql.ChannelInForce(guild, target.Snapshot.Id))
              from latest in inForce.IsSome
                  ? Eff<RT, Option<LockSql.ChannelLockRecord>>.Pure(None)
                  : Db<RT>.QueryOptional<LockSql.ChannelLockRecord>(LockSql.ChannelLatest(guild, target.Snapshot.Id))
              select UnlockCase.Of(target, inForce.Map(row => row.ToLock()), None, latest.Map(row => row.ToLock()));

    /// <summary>A Remove that updated no row lost a race with the processor's expiry: done, and not counted.</summary>
    private static Eff<RT, Unit> Counted(int removed, string kind) =>
        removed > 0 ? LockTelemetry<RT>.Transition("removed", LockTelemetry.ViaCommand, kind) : Effect.Done<RT>();
}
