// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Mute;

#pragma warning disable IDE0065
using Mute = Domain.Mute;
#pragma warning restore IDE0065

/// <summary>
///     What follows a mute's apply, shared by the processor and the rejoin handler: the role setting to fall back on,
///     and what an apply's result records, logs and reports.
/// </summary>
public static class MuteOutcomes<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IGuildIssueIO>
{
    /// <summary>The guild's mute role setting, the fallback when the recorded role is gone.</summary>
    public static Eff<RT, Option<RoleId>> Configured(GuildId guild) =>
        Settings<RT>.Read<ModerationConfig>(guild).Map(config => Optional(config.MuteRole));

    /// <summary>
    ///     After an apply, by the processor or a rejoin of a member whose mute is still Pending. An absent member's
    ///     mute is parked until they rejoin, and uses up no try.
    /// </summary>
    public static Eff<RT, Unit> AfterApply(
        Mute mute,
        MuteApplication application,
        DateTimeOffset now,
        string via = MuteTelemetry.ViaProcessor
    ) =>
        application switch
        {
            MuteApplication.Applied applied => from _ in MuteTelemetry<RT>.Applied(applied, via)
            from __ in ModerationLog<RT>.Line(mute.Guild, now, MuteActions.NowInForceLog(mute.User))
            select unit,
            MuteApplication.AwaitingRejoin
            or MuteApplication.Queued(_, { IsSome: true, Case: ItemFailure.TargetGone }) => Db<RT>
                .Execute(MuteSql.Park(mute.Sin, OutboxSchedule.Parked(now, mute.EndTime)))
                .Map(_ => unit),
            MuteApplication.Queued(var error, var failure) => failure.Match(
                None: () => Eff<RT, Unit>.Fail(error),
                Some: stored =>
                    from _ in Failed(
                        mute,
                        OutboxSchedule.NextApply(mute.Retry.Attempts + 1, now, mute.EndTime),
                        stored
                    )
                    from __ in ReportRefusal(mute, stored)
                    from ___ in Effect.When(stored is ItemFailure.Defect, Eff<RT, Unit>.Fail(error))
                    select unit
            ),
        };

    /// <summary>A try that failed: the failure stored and the next try scheduled.</summary>
    public static Eff<RT, Unit> Failed(Mute mute, DateTimeOffset next, ItemFailure failure) =>
        from _ in Telemetry<RT>.Event(
            ModerationTelemetry.OutboxFailedEvent,
            Tags.Of(
                (ModerationTelemetry.OutboxFailure, failure.ToString()),
                (
                    TelemetryNames.Attempt,
                    (mute.Retry.Attempts + 1).ToString(CultureInfo.InvariantCulture)
                )
            )
        )
        from __ in Db<RT>.Execute(MuteSql.Failed(mute, next, failure))
        select unit;

    /// <summary>Reports a refusal or a missing role to the guild as a guild issue.</summary>
    private static Eff<RT, Unit> ReportRefusal(Mute mute, ItemFailure stored) =>
        stored switch
        {
            ItemFailure.Refused => Report(
                GuildIssueCatalog.CannotMuteMember(mute.Guild, mute.User)
            ),
            ItemFailure.RoleGone => Report(GuildIssueCatalog.MuteRoleMissing(mute.Guild)),
            _ => Effect.Done<RT>(),
        };

    /// <summary>A guild issue for the moderators. Never fails.</summary>
    public static Eff<RT, Unit> Report(GuildIssue issue) =>
        Boundary<RT>.Quietly(
            GuildIssues<RT>.Report(issue),
            Category,
            "Could not report guild issue {Code}",
            issue.Code
        );

    private const string Category = "Grimoire.Moderation.Mute";
}

/// <summary>What happened when a mute's role was to be given. Never a failure.</summary>
public closed record MuteApplication
{
    /// <summary>The role is on. <paramref name="Activated" /> is false when the Active update itself failed.</summary>
    public sealed record Applied(DateTimeOffset At, bool Activated = true) : MuteApplication;

    /// <summary>They aren't in the server: the mute applies if they rejoin before it ends.</summary>
    public sealed record AwaitingRejoin : MuteApplication;

    /// <summary>
    ///     Not applied yet; the processor retries. The error says why; <paramref name="Failure" /> is what a retry
    ///     stores, None for an outage, which doesn't use up a try.
    /// </summary>
    public sealed record Queued(Error Error, Option<ItemFailure> Failure) : MuteApplication
    {
        public static Queued Of(Error error) => new(error, ItemFailures.Of(error));
    }

    /// <summary>This case as a <see cref="MuteApplication" />.</summary>
    public MuteApplication As() => this;
}

/// <summary>
///     The one way to record, give and take a mute: record first, as Pending, then apply. Used by <c>/Mute</c>, the
///     processor, the rejoin handler, the startup check and the spam filter.
/// </summary>
public static class MuteActions<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, ITimeIO>
{
    /// <summary>
    ///     The sin and a Pending mute, in one transaction, replacing the member's mute in force, which is Removed by
    ///     <paramref name="replacedBy" />. Never retried.
    /// </summary>
    public static Eff<RT, Mute> Record(NewSin sin, MuteOrder order, ModeratorId replacedBy) =>
        Db<RT>.Transaction(MuteSql.Record(sin, order, replacedBy));

    /// <summary>
    ///     The sin and a Pending mute, in one transaction, unless the member has a mute in force: that one stands and
    ///     nothing is written. Never replaces, so a System order never ends a moderator's mute. A mute that came into
    ///     force during the transaction rolls it back, and is read again. Never retried.
    /// </summary>
    public static Eff<RT, MuteRecording> RecordUnlessMuted(NewSin sin, MuteOrder order) =>
        Boundary<RT>
            .Attempt(Db<RT>.Transaction(MuteSql.RecordUnlessInForce(sin, order)))
            .Bind(result =>
                result.Match(Eff<RT, MuteRecording>.Pure, error =>
                    error == MuteSql.InForceMeanwhile
                        ? AlreadyMuted(order, error)
                        : Eff<RT, MuteRecording>.Fail(error)
                )
            );

    /// <summary>The mute that came into force meanwhile; the transaction's error when there's none after all.</summary>
    private static Eff<RT, MuteRecording> AlreadyMuted(MuteOrder order, Error error) =>
        Db<RT>
            .Query<MuteSql.MuteRecord>(MuteSql.InForce(order.Guild, order.User))
            .Bind(rows =>
                rows.Head.Match(
                    row =>
                        Eff<RT, MuteRecording>.Pure(new MuteRecording.AlreadyMuted(row.ToMute())),
                    () => Eff<RT, MuteRecording>.Fail(error)
                )
            );

    /// <summary>
    ///     Finds the member and the role, then <see cref="Give" />s it. Never fails: an absent member is
    ///     <see cref="MuteApplication.AwaitingRejoin" />, and any other failure is
    ///     <see cref="MuteApplication.Queued" />, which the processor retries. Shutdown still stops it.
    /// </summary>
    public static Eff<RT, MuteApplication> Apply(
        Mute mute,
        Option<RoleId> configured,
        string auditReason
    ) =>
        Settled(
            from member in Discord<RT>.FindMember(mute.Guild, mute.User)
            from application in member.Match(
                None: () => Eff<RT, MuteApplication>.Pure(new MuteApplication.AwaitingRejoin()),
                Some: present =>
                    from role in ResolveRole(mute.Guild, mute.MuteRole, configured)
                    from given in role.Match(
                        found => Give(mute, present, found, auditReason),
                        () =>
                            Eff<RT, MuteApplication>.Pure(
                                new MuteApplication.Queued(
                                    new NotFound("The mute role no longer exists."),
                                    ItemFailure.RoleGone
                                )
                            )
                    )
                    select given
            )
            select application
        );

    private static Eff<RT, MuteApplication> Settled(Eff<RT, MuteApplication> apply) =>
        Settled(apply, error => MuteApplication.Queued.Of(error));

    private static Eff<RT, A> Settled<A>(Eff<RT, A> work, Func<Error, A> settle) =>
        OutboxSteps<RT>.Settled(work, settle);

    /// <summary>
    ///     The first of <paramref name="recorded" /> and <paramref name="configured" /> that still exists. A deleted
    ///     role is skipped; any other failure (an outage) fails.
    /// </summary>
    public static Eff<RT, Option<RoleId>> ResolveRole(
        GuildId guild,
        Option<RoleId> recorded,
        Option<RoleId> configured
    ) =>
        MuteRoles
            .Candidates(recorded, configured)
            .Fold(Eff<RT, Option<RoleId>>.Pure(None), (found, candidate) =>
                found.Bind(role =>
                    role.IsSome ? Eff<RT, Option<RoleId>>.Pure(role) : Existing(guild, candidate)
                )
            );

    /// <summary>The role when it still exists; None when it was deleted.</summary>
    private static Eff<RT, Option<RoleId>> Existing(GuildId guild, RoleId candidate) =>
        Effect
            .OrNone(Discord<RT>.GetRole(guild, candidate))
            .Map(lookup => lookup.Map(_ => candidate));

    /// <summary>
    ///     Gives <paramref name="member" /> the role and, for a Pending mute, makes it Active. For callers that already
    ///     hold the member and the role, as <c>/Mute</c> does. Never fails, as <see cref="Apply" />.
    /// </summary>
    public static Eff<RT, MuteApplication> Give(
        Mute mute,
        MemberSnapshot member,
        RoleId role,
        string auditReason
    ) =>
        Settled(
            from _ in Effect.Unless(
                MuteRoles.Holds(member, role),
                Discord<RT>.GrantRole(
                    mute.Guild,
                    mute.User,
                    role,
                    Optional(auditReason).Filter(text => text.Length > 0)
                )
            )
            from at in Clock<RT>.UtcNow
            from activated in ActivateIfPending(mute, at)
            select new MuteApplication.Applied(at, activated).As()
        );

    /// <summary>
    ///     A Pending mute becomes Active; an Active one (a rejoin) has nothing to activate and counts as activated.
    /// </summary>
    private static Eff<RT, bool> ActivateIfPending(Mute mute, DateTimeOffset at) =>
        mute.State is ItemState.Pending ? Activate(mute, at) : Eff<RT, bool>.Pure(true);

    /// <summary>
    ///     Marks the mute Active, true when that worked. A failed update is logged as a warning and returns false: the
    ///     row stays Pending, and the processor gives the role again (a no-op) and activates it. Fails only at
    ///     shutdown.
    /// </summary>
    private static Eff<RT, bool> Activate(Mute mute, DateTimeOffset at) =>
        Boundary<RT>
            .Attempt(Db<RT>.Execute(MuteSql.Activate(mute.Sin, at)))
            .Bind(result =>
                result.Match(_ => Eff<RT, bool>.Pure(true), error => ActivateFailed(mute, error))
            );

    /// <summary>A mute left Pending: logged, and not activated; at shutdown it fails.</summary>
    private static Eff<RT, bool> ActivateFailed(Mute mute, Error error) =>
        Rethrow<bool>(error)
            .Bind(_ =>
                Log<RT>
                    .Warning(
                        Category,
                        Boundary<RT>.ExceptionOf(error),
                        "Gave the mute role to user {UserId} in guild {GuildId}, but could not mark mute {SinId} "
                            + "Active: {Reason}",
                        mute.User.Value,
                        mute.Guild.Value,
                        mute.Sin.Value,
                        error.Message
                    )
                    .Map(_ => false)
            );

    /// <summary>Fails with <paramref name="error" /> at shutdown; succeeds otherwise.</summary>
    private static Eff<RT, Unit> Rethrow<A>(Error error) =>
        OutboxSteps<RT>.RethrowAtShutdown(error);

    private const string Category = "Grimoire.Moderation.Mute";

    /// <summary>
    ///     Takes an ended mute's role off. Never fails for a Discord or database problem:
    ///     <see cref="LiftOutcome.Failed" /> carries it, and the caller decides about retries.
    /// </summary>
    public static Eff<RT, LiftOutcome> Lift(Mute mute, Option<RoleId> configured) =>
        Settled(
            from member in Discord<RT>.FindMember(mute.Guild, mute.User)
            from outcome in member.Match(
                None: () =>
                    Eff<RT, LiftOutcome>.Pure(
                        new LiftOutcome.NothingToLift(ItemFailure.TargetGone)
                    ),
                Some: present =>
                    from role in ResolveRole(mute.Guild, mute.MuteRole, configured)
                    from lifted in role.Match(
                        None: () =>
                            Eff<RT, LiftOutcome>.Pure(
                                new LiftOutcome.NothingToLift(ItemFailure.RoleGone)
                            ),
                        Some: found =>
                            MuteRoles.Holds(present, found)
                                ? Discord<RT>
                                    .RevokeRole(mute.Guild, mute.User, found, Some("Mute expired"))
                                    .Map(_ => new LiftOutcome.Lifted(present).As())
                                : Eff<RT, LiftOutcome>.Pure(new LiftOutcome.Lifted(present))
                    )
                    select lifted
            )
            select outcome,
            error => new LiftOutcome.Failed(error)
        );
}

/// <summary>What recording a mute unless one is in force came to.</summary>
public closed record MuteRecording
{
    /// <summary>The sin and a Pending mute are written.</summary>
    public sealed record Recorded(Mute Mute) : MuteRecording;

    /// <summary>The member already has a mute in force; nothing was written.</summary>
    public sealed record AlreadyMuted(Mute InForce) : MuteRecording;

    /// <summary>This case as a <see cref="MuteRecording" />.</summary>
    public MuteRecording As() => this;
}

/// <summary>Which role a mute gives or takes, and whether the bot can. Pure.</summary>
public static class MuteRoles
{
    /// <summary>The recorded role first, then the configured one, without duplicates.</summary>
    [Pure]
    public static Seq<RoleId> Candidates(Option<RoleId> recorded, Option<RoleId> configured) =>
        (recorded.ToSeq() + configured.ToSeq()).Distinct();

    [Pure]
    public static bool Holds(MemberSnapshot member, RoleId role) =>
        member.Roles.Exists(held => held == role);

    /// <summary>The reply's and the log's wording for a mute that isn't on yet. None once it's applied.</summary>
    [Pure]
    public static Option<string> Status(MuteApplication application) =>
        application switch
        {
            MuteApplication.Applied => None,
            MuteApplication.AwaitingRejoin => "Applies if they rejoin before it ends.",
            MuteApplication.Queued(var error, _) =>
                $"Queued: {Why(error)}. I'll keep trying until the mute ends.",
        };

    /// <summary>Why the role couldn't be given or taken, worded from the error's case.</summary>
    [Pure]
    public static string Why(Error error) =>
        error switch
        {
            Unavailable => "Discord didn't answer",
            Forbidden => "I'm not allowed to change the mute role",
            NotFound => "the member or the mute role couldn't be found",
            _ => "something went wrong",
        };
}

/// <summary>What lifting an ended mute came to.</summary>
public closed record LiftOutcome
{
    /// <summary>The role is off, or was already: the mute can be Expired, and the member told.</summary>
    public sealed record Lifted(MemberSnapshot Member) : LiftOutcome;

    /// <summary>Nothing to take off, and retrying wouldn't change that: Expired at once, with the reason.</summary>
    public sealed record NothingToLift(ItemFailure Why) : LiftOutcome;

    /// <summary>Discord refused or failed; the caller decides whether to retry.</summary>
    public sealed record Failed(Error Error) : LiftOutcome;

    /// <summary>This case as a <see cref="LiftOutcome" />.</summary>
    public LiftOutcome As() => this;
}

public static class MuteActions
{
    /// <summary>A queued or waiting mute that's now in force.</summary>
    [Pure]
    public static string NowInForceLog(UserId user) =>
        $"Mute on {MentionText.Of(user)} is now in force.";
}
