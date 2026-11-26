// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Mute;

using Mute = Grimoire.Settings.Domain.Mute;

/// <summary>What happened when a mute's role was to be given (spec 3.4, section 3.4). Never a failure.</summary>
public abstract record MuteApplication
{
    private MuteApplication()
    {
    }

    /// <summary>The role is on. <paramref name="Activated" /> is false when the Active update itself failed.</summary>
    public sealed record Applied(DateTimeOffset At, bool Activated = true) : MuteApplication;

    /// <summary>They aren't in the server: the mute applies if they rejoin before it ends (TD-4).</summary>
    public sealed record AwaitingRejoin : MuteApplication;

    /// <summary>
    ///     Not applied yet; the processor retries. The error says why; <paramref name="Failure" /> is what a retry
    ///     stores, None for an outage, which doesn't use up a try (TD-4).
    /// </summary>
    public sealed record Queued(Error Error, Option<ItemFailure> Failure) : MuteApplication
    {
        public static Queued Of(Error error) => new(error, ItemFailures.Of(error));
    }
}

/// <summary>What recording a mute unless one is in force came to (spec 3.7, section 3.6).</summary>
public abstract record MuteRecording
{
    private MuteRecording()
    {
    }

    /// <summary>The sin and a Pending mute are written.</summary>
    public sealed record Recorded(Mute Mute) : MuteRecording;

    /// <summary>The member already has a mute in force; nothing was written (spec 3.7, OQ-1).</summary>
    public sealed record AlreadyMuted(Mute InForce) : MuteRecording;
}

/// <summary>What lifting an ended mute came to (spec 3.4, section 2.3).</summary>
public abstract record LiftOutcome
{
    private LiftOutcome()
    {
    }

    /// <summary>The role is off, or was already: the mute can be Expired, and the member told.</summary>
    public sealed record Lifted(MemberSnapshot Member) : LiftOutcome;

    /// <summary>Nothing to take off, and retrying wouldn't change that: Expired at once, with the reason.</summary>
    public sealed record NothingToLift(ItemFailure Why) : LiftOutcome;

    /// <summary>Discord refused or failed; the caller decides whether to retry.</summary>
    public sealed record Failed(Error Error) : LiftOutcome;
}

/// <summary>What the processor does with a due mute (spec 3.4, section 3.4).</summary>
public abstract record MuteWork
{
    private MuteWork()
    {
    }

    /// <summary>Pending, its end still ahead: give the role.</summary>
    public sealed record Apply(Mute Mute) : MuteWork;

    /// <summary>In force, its end reached: take the role off and expire it.</summary>
    public sealed record Lift(Mute Mute) : MuteWork;

    /// <summary>Not due: the query shouldn't have returned it.</summary>
    public sealed record Nothing : MuteWork;

    [Pure]
    public static MuteWork Decide(Mute mute, DateTimeOffset now) => mute.State switch
    {
        ItemState.Pending or ItemState.Active when mute.EndTime <= now => new Lift(mute),
        ItemState.Pending => new Apply(mute),
        _ => new Nothing()
    };
}

/// <summary>Which role a mute gives or takes, and whether the bot can (spec 3.4). Pure.</summary>
public static class MuteRoles
{
    /// <summary>The recorded role first, so a changed setting doesn't strand it (MOD-116, MOD-138), then the configured one.</summary>
    [Pure]
    public static Seq<RoleId> Candidates(Option<RoleId> recorded, Option<RoleId> configured) =>
        (recorded.ToSeq() + configured.ToSeq()).Distinct();

    [Pure]
    public static bool Holds(MemberSnapshot member, RoleId role) => member.Roles.Exists(held => held == role);

    /// <summary>The reply's and the log's wording for a mute that isn't on yet (UX 2). None once it's applied.</summary>
    [Pure]
    public static Option<string> Status(MuteApplication application) => application switch
    {
        MuteApplication.Applied => None,
        MuteApplication.AwaitingRejoin => "Applies if they rejoin before it ends.",
        MuteApplication.Queued(var error, _) => $"Queued: {Why(error)}. I'll keep trying until the mute ends.",
        _ => throw new UnreachableException($"Unhandled mute application {application}.")
    };

    /// <summary>Why the role couldn't be given or taken, from the error's case (DD-10: the error carries no wording).</summary>
    [Pure]
    public static string Why(Error error) => error switch
    {
        Unavailable => "Discord didn't answer",
        Forbidden => "I'm not allowed to change the mute role",
        NotFound => "the member or the mute role couldn't be found",
        _ => "something went wrong"
    };
}

/// <summary>
///     The one way to record, give and take a mute (spec 3.4, KI-55's order): record first, as Pending, then apply.
///     Used by <c>/Mute</c>, the processor, the rejoin handler and the startup check, and by the spam filter from 3.7
///     (Q35).
/// </summary>
public static class MuteActions<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>,
    Has<Eff<RT>, ITimeIO>
{
    private const string Category = "Grimoire.Moderation.Mute";

    /// <summary>
    ///     The sin and a Pending mute, in one transaction, replacing the member's mute in force, which is Removed by
    ///     <paramref name="replacedBy" />. Never retried.
    /// </summary>
    public static Eff<RT, Mute> Record(NewSin sin, MuteOrder order, ModeratorId replacedBy) =>
        Db<RT>.Transaction(MuteSql.Record(sin, order, replacedBy));

    /// <summary>
    ///     The sin and a Pending mute, in one transaction, unless the member has a mute in force: that one stands and
    ///     nothing is written (spec 3.7, OQ-1). Never replaces, so a System order never ends a moderator's mute. A
    ///     mute that came into force during the transaction rolls it back, and is read again. Never retried.
    /// </summary>
    public static Eff<RT, MuteRecording> RecordUnlessMuted(NewSin sin, MuteOrder order) =>
        Boundary<RT>.Attempt(Db<RT>.Transaction(MuteSql.RecordUnlessInForce(sin, order)))
            .Bind(result => result.Match(
                Succ: Eff<RT, MuteRecording>.Pure,
                Fail: error => error == MuteSql.InForceMeanwhile
                    ? Db<RT>.Query<MuteSql.MuteRecord>(MuteSql.InForce(order.Guild, order.User))
                        .Bind(rows => rows.Head.Match(
                            Some: row => Eff<RT, MuteRecording>.Pure(new MuteRecording.AlreadyMuted(row.ToMute())),
                            None: () => Eff<RT, MuteRecording>.Fail(error)))
                    : Eff<RT, MuteRecording>.Fail(error)));

    /// <summary>
    ///     The first of <paramref name="recorded" /> and <paramref name="configured" /> that still exists. A deleted role
    ///     is skipped; any other failure (an outage) fails.
    /// </summary>
    public static Eff<RT, Option<RoleId>> ResolveRole(GuildId guild, Option<RoleId> recorded,
        Option<RoleId> configured) =>
        MuteRoles.Candidates(recorded, configured).Fold(
            Eff<RT, Option<RoleId>>.Pure(None),
            (found, candidate) => found.Bind(role => role.IsSome
                ? Eff<RT, Option<RoleId>>.Pure(role)
                : Effect.OrNone(Discord<RT>.GetRole(guild, candidate)).Map(lookup => lookup.Map(_ => candidate))));

    /// <summary>
    ///     Finds the member and the role, then <see cref="Give" />s it. Never fails: an absent member is
    ///     <see cref="MuteApplication.AwaitingRejoin" />, and any other failure is <see cref="MuteApplication.Queued" />,
    ///     which the processor retries. Shutdown still stops it.
    /// </summary>
    public static Eff<RT, MuteApplication> Apply(Mute mute, Option<RoleId> configured, string auditReason) =>
        Settled(
            from member in Discord<RT>.FindMember(mute.GuildId, mute.UserId)
            from application in member.Match(
                None: () => Eff<RT, MuteApplication>.Pure(new MuteApplication.AwaitingRejoin()),
                Some: present =>
                    from role in ResolveRole(mute.GuildId, Optional(mute.MuteRoleId), configured)
                    from given in role.Match(
                        Some: found => Give(mute, present, found, auditReason),
                        None: () => Eff<RT, MuteApplication>.Pure(new MuteApplication.Queued(
                            new NotFound("The mute role no longer exists."), ItemFailure.RoleGone)))
                    select given)
            select application);

    /// <summary>
    ///     Gives <paramref name="member" /> the role and, for a Pending mute, makes it Active (TD-1). For callers that
    ///     already hold the member and the role, as <c>/Mute</c> does. Never fails, as <see cref="Apply" />.
    /// </summary>
    public static Eff<RT, MuteApplication> Give(Mute mute, MemberSnapshot member, RoleId role, string auditReason) =>
        Settled(
            from _ in Effect.Unless(MuteRoles.Holds(member, role),
                Discord<RT>.GrantRole(mute.GuildId, mute.UserId, role,
                    Optional(auditReason).Filter(text => text.Length > 0)))
            from at in Clock<RT>.UtcNow
            from activated in ActivateIfPending(mute, at)
            select (MuteApplication)new MuteApplication.Applied(at, activated));

    /// <summary>
    ///     A Pending mute becomes Active; an Active one (a rejoin) has nothing to activate. Its own method, not a
    ///     conditional in the query, so the query's <c>SelectMany</c> overload is plain to Rider as well as Roslyn.
    /// </summary>
    private static Eff<RT, bool> ActivateIfPending(Mute mute, DateTimeOffset at) =>
        mute.State is ItemState.Pending ? Activate(mute, at) : Eff<RT, bool>.Pure(true);

    /// <summary>
    ///     Takes an ended mute's role off. Never fails for a Discord or database problem:
    ///     <see cref="LiftOutcome.Failed" /> carries it, and the caller decides about retries.
    /// </summary>
    public static Eff<RT, LiftOutcome> Lift(Mute mute, Option<RoleId> configured) =>
        Settled(
            from member in Discord<RT>.FindMember(mute.GuildId, mute.UserId)
            from outcome in member.Match(
                // OQ-2: they have no roles to take off, and the mute is over anyway.
                None: () => Eff<RT, LiftOutcome>.Pure(new LiftOutcome.NothingToLift(ItemFailure.TargetGone)),
                Some: present =>
                    from role in ResolveRole(mute.GuildId, Optional(mute.MuteRoleId), configured)
                    from lifted in role.Match(
                        None: () => Eff<RT, LiftOutcome>.Pure(new LiftOutcome.NothingToLift(ItemFailure.RoleGone)),
                        // A moderator may already have taken the role off by hand (MOD-126).
                        Some: found => MuteRoles.Holds(present, found)
                            ? Discord<RT>.RevokeRole(mute.GuildId, mute.UserId, found, Some("Mute expired"))
                                .Map(_ => (LiftOutcome)new LiftOutcome.Lifted(present))
                            : Eff<RT, LiftOutcome>.Pure(new LiftOutcome.Lifted(present)))
                    select lifted)
            select outcome,
            error => new LiftOutcome.Failed(error));

    /// <summary>
    ///     The role is on, so a failed update doesn't undo the mute: the row stays Pending, and the processor gives the
    ///     role again (a no-op) and activates it.
    /// </summary>
    private static Eff<RT, bool> Activate(Mute mute, DateTimeOffset at) =>
        Boundary<RT>.Attempt(Db<RT>.Execute(MuteSql.Activate(mute.SinId, at)))
            .Bind(result => result.Match(
                Succ: _ => Eff<RT, bool>.Pure(true),
                Fail: error => Rethrow<bool>(error).Bind(_ =>
                    Log<RT>.Warning(Category, Boundary<RT>.ExceptionOf(error),
                            "Gave the mute role to user {UserId} in guild {GuildId}, but could not mark mute {SinId} "
                            + "Active: {Reason}", mute.UserId.Value, mute.GuildId.Value, mute.SinId.Value,
                            error.Message)
                        .Map(_ => false))));

    private static Eff<RT, MuteApplication> Settled(Eff<RT, MuteApplication> apply) =>
        Settled(apply, error => MuteApplication.Queued.Of(error));

    private static Eff<RT, A> Settled<A>(Eff<RT, A> work, Func<Error, A> settle) =>
        OutboxSteps<RT>.Settled(work, settle);

    /// <summary>Fails with <paramref name="error" /> at shutdown, so a stopping bot doesn't record a false failure.</summary>
    private static Eff<RT, Unit> Rethrow<A>(Error error) => OutboxSteps<RT>.RethrowAtShutdown(error);
}
