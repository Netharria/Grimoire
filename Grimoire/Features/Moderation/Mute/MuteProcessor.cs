// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Workers;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Mute;

using Mute = Domain.Mute;

/// <summary>
///     The mute outbox's worker. Every 5 seconds it reads the due mutes of the bot's guilds and runs each as its own
///     item: a Pending one is applied, one past its end is lifted. Retries live on the row, so a restart keeps them. A
///     tick before the guild download, with no guilds joined, does nothing.
/// </summary>
internal sealed class MuteProcessor(GrimoireEnv env, OutboxBacklog backlog)
    : EffectBackgroundService(env, TimeSpan.FromSeconds(5))
{
    protected override Eff<GrimoireRuntime, Unit> Tick() =>
        from guilds in Discord<GrimoireRuntime>.JoinedGuilds
        from _ in Effect.Unless(guilds.IsEmpty, Process(guilds))
        select unit;

    private Eff<GrimoireRuntime, Unit> Process(Seq<GuildId> guilds) =>
        from now in Clock<GrimoireRuntime>.UtcNow
        from rows in Db<GrimoireRuntime>.Query<MuteSql.MuteRecord>(MuteSql.Due(now, guilds, Limit))
        let mutes = rows.Map(row => row.ToMute())
        from _ in RecordBacklog(mutes, now)
        from __ in ProcessMutes(mutes, now)
        select unit;

    /// <summary>The most mutes one tick takes; the rest wait for the next, earliest end first.</summary>
    public const int Limit = 50;

    /// <summary>The backlog gauge: how many mutes wait to be applied or lifted.</summary>
    private Eff<GrimoireRuntime, Unit> RecordBacklog(Seq<Mute> mutes, DateTimeOffset now) =>
        Eff<GrimoireRuntime, Unit>.Lift(() =>
        {
            var work = mutes.Map(mute => MuteWork.Decide(mute, now));
            backlog.Record(
                OutboxBacklog.MuteKind,
                work.Count(item => item is MuteWork.Apply),
                work.Count(item => item is MuteWork.Lift)
            );
            return unit;
        });

    /// <summary>Each due mute as its own item, one after another.</summary>
    private Eff<GrimoireRuntime, Unit> ProcessMutes(Seq<Mute> mutes, DateTimeOffset now) =>
        mutes.Fold(Effect.Done<GrimoireRuntime>(), (done, mute) =>
            done.Bind(_ =>
                Items.Item(
                    $"mute {mute.Sin.Value}",
                    MuteProcessing<GrimoireRuntime>.Process(mute, now)
                )
            )
        );
}

/// <summary>What the processor does with a due mute.</summary>
public closed record MuteWork
{
    [Pure]
    public static MuteWork Decide(Mute mute, DateTimeOffset now) =>
        mute.State switch
        {
            ItemState.Pending or ItemState.Active when mute.EndTime <= now => new Lift(mute),
            ItemState.Pending => new Apply(mute),
            ItemState.Expired or ItemState.Removed or ItemState.Active => new Nothing(),
        };

    /// <summary>Pending, its end still ahead: give the role.</summary>
    public sealed record Apply(Mute Mute) : MuteWork;

    /// <summary>In force, its end reached: take the role off and expire it.</summary>
    public sealed record Lift(Mute Mute) : MuteWork;

    /// <summary>Not due: the query shouldn't have returned it.</summary>
    public sealed record Nothing : MuteWork;
}

/// <summary>
///     What the processor does with one due mute, and what it records afterwards. Expected failures (Discord's
///     refusals, a member or role that's gone) are stored on the row and reported to the guild; the item succeeds. Only
///     an outage and a defect fail it: an outage uses up no try, a defect is alerted.
/// </summary>
public static class MuteProcessing<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IAlertIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IGuildIssueIO>
{
    private const string Category = "Grimoire.Moderation.Mute";

    public static Eff<RT, Unit> Process(Mute mute, DateTimeOffset now) =>
        MuteWork.Decide(mute, now) switch
        {
            MuteWork.Apply => MuteOutcomes<RT>
                .Configured(mute.Guild)
                .Bind(configured =>
                    MuteActions<RT>
                        .Apply(mute, configured, "Mute applied")
                        .Bind(application => MuteOutcomes<RT>.AfterApply(mute, application, now))
                ),
            MuteWork.Lift => MuteOutcomes<RT>
                .Configured(mute.Guild)
                .Bind(configured =>
                    MuteActions<RT>
                        .Lift(mute, configured)
                        .Bind(outcome => AfterLift(mute, configured, outcome, now))
                ),
            MuteWork.Nothing => Effect.Done<RT>(),
        };

    private static Eff<RT, Unit> AfterLift(
        Mute mute,
        Option<RoleId> configured,
        LiftOutcome outcome,
        DateTimeOffset now
    ) =>
        outcome switch
        {
            LiftOutcome.Lifted(var member) => from expired in Expire(mute, now, None)
            from _ in AfterRevoke(mute, member, configured, expired, now)
            select unit,
            LiftOutcome.NothingToLift(var why) => from expired in Expire(mute, now, Some(why))
            from _ in Effect.When(expired, NothingLifted(mute, configured, why, now))
            select unit,
            LiftOutcome.Failed(var error) => ItemFailures
                .Of(error)
                .Match(
                    None: () => Eff<RT, Unit>.Fail(error),
                    Some: failure => LiftFailed(mute, failure, error, now)
                ),
        };

    /// <summary>
    ///     Expires the mute, recording why when it couldn't do its work. False when it had already ended (a race). A
    ///     give-up (a refusal or a defect) is counted by its caller as <c>gave_up</c>.
    /// </summary>
    private static Eff<RT, bool> Expire(Mute mute, DateTimeOffset now, Option<ItemFailure> why) =>
        from rows in Db<RT>.Execute(MuteSql.Expire(mute.Sin, now, why))
        from _ in Effect.When(
            rows == 1
                && !why.Exists(failure => failure is ItemFailure.Refused or ItemFailure.Defect),
            MuteTelemetry<RT>.Transition("expired", MuteTelemetry.ViaProcessor)
        )
        select rows == 1;

    /// <summary>Expired by this lift: tell the member and log it. Not expired: a newer mute replaced it.</summary>
    private static Eff<RT, Unit> AfterRevoke(
        Mute mute,
        MemberSnapshot member,
        Option<RoleId> configured,
        bool expired,
        DateTimeOffset now
    ) => expired ? Expired(mute, member, now) : ReapplyNewer(mute, configured, now);

    /// <summary>The role is off: the DM and the log, unless the mute was never applied.</summary>
    private static Eff<RT, Unit> Expired(Mute mute, MemberSnapshot member, DateTimeOffset now) =>
        mute.State is ItemState.Pending
            ? MuteOutcomes<RT>.Log(mute.Guild, now, MuteProcessing.EndedUnappliedLog(mute.User))
            : from name in GuildName(mute.Guild)
            from _ in ModerationDirectMessages<RT>.Send(
                "mute expiry",
                mute.Guild,
                member.User,
                Some(member),
                MuteProcessing.Ended(name)
            )
            from __ in MuteOutcomes<RT>.Log(mute.Guild, now, MuteProcessing.ExpiredLog(mute.User))
            select unit;

    /// <summary>The server's name for the DM; "the server" if it can't be looked up. Never fails.</summary>
    private static Eff<RT, string> GuildName(GuildId guild) =>
        Boundary<RT>
            .Attempt(Discord<RT>.GetGuild(guild))
            .Map(result => result.Match(found => found.Name, _ => "the server"));

    /// <summary>
    ///     The expiry lost a race: an unmute or a newer mute ended this one first. If a newer mute is in force, its
    ///     role may just have been taken off by this lift, so it's given again.
    /// </summary>
    private static Eff<RT, Unit> ReapplyNewer(
        Mute mute,
        Option<RoleId> configured,
        DateTimeOffset now
    ) =>
        from current in Db<RT>.QueryOptional<MuteSql.MuteRecord>(
            MuteSql.InForce(mute.Guild, mute.User)
        )
        from _ in Effect.ForSome(
            current.Map(row => row.ToMute()).Filter(newer => newer.Sin != mute.Sin),
            newer => MuteActions<RT>.Apply(newer, configured, "Mute applied").Map(_ => unit)
        )
        select unit;

    /// <summary>
    ///     Nothing to take off: the member left or the role is gone. The mute ended on time either way. A Pending mute
    ///     that never reached its member says so in the log.
    /// </summary>
    private static Eff<RT, Unit> NothingLifted(
        Mute mute,
        Option<RoleId> configured,
        ItemFailure why,
        DateTimeOffset now
    ) =>
        from _ in Effect.When(
            why is ItemFailure.RoleGone && configured.IsSome,
            MuteOutcomes<RT>.Report(GuildIssueCatalog.MuteRoleMissing(mute.Guild))
        )
        from __ in Effect.When(
            mute.State is ItemState.Pending,
            MuteOutcomes<RT>.Log(mute.Guild, now, MuteProcessing.EndedUnappliedLog(mute.User))
        )
        select unit;

    /// <summary>A refused or failed lift: try again at about 1, 5 and 15 minutes, then give up.</summary>
    private static Eff<RT, Unit> LiftFailed(
        Mute mute,
        ItemFailure failure,
        Error error,
        DateTimeOffset now
    ) =>
        from _ in OutboxSchedule
            .NextLift(mute.Retry.Attempts + 1, now)
            .Match(
                next => MuteOutcomes<RT>.Failed(mute, next, failure),
                () =>
                    from expired in Expire(mute, now, Some(failure))
                    from __ in Effect.When(
                        expired,
                        from counted in MuteTelemetry<RT>.Transition(
                            "gave_up",
                            MuteTelemetry.ViaProcessor
                        )
                        from logged in GuildLogs<RT>.Post(
                            mute.Guild,
                            GuildLogType.Moderation,
                            Eff<RT, GuildLogMessage>.Pure(
                                GuildLogMessage.Text(
                                    mute.Guild,
                                    GuildLogType.Moderation,
                                    now,
                                    MuteProcessing.GaveUpLog(mute.User, failure),
                                    GrimoireColor.Red,
                                    "Mute ended"
                                )
                            )
                        )
                        select logged
                    )
                    select unit
            )
        from __ in Effect.When(
            failure is ItemFailure.Refused,
            MuteOutcomes<RT>.Report(GuildIssueCatalog.CannotUnmuteMember(mute.Guild, mute.User))
        )
        from ___ in Effect.When(failure is ItemFailure.Defect, Eff<RT, Unit>.Fail(error))
        select unit;
}

public static class MuteProcessing
{
    /// <summary>What the member is sent when the mute ends.</summary>
    [Pure]
    public static DiscordEmbed Ended(string guildName) =>
        ModerationEmbeds.DirectMessage(
            "Mute ended",
            $"Your mute in **{guildName}** has ended.",
            GrimoireColor.Green
        );

    /// <summary>A Pending mute that ran out before it could be applied.</summary>
    [Pure]
    public static string EndedUnappliedLog(UserId user) =>
        $"Mute on {MentionText.Of(user)} ended before it could be applied.";

    /// <summary>The mod log's line for an expiry.</summary>
    [Pure]
    public static string ExpiredLog(UserId user) => $"Mute on {MentionText.Of(user)} has expired.";

    /// <summary>An expiry that gave up: the role may still be on the member.</summary>
    [Pure]
    public static string GaveUpLog(UserId user, ItemFailure failure) =>
        $"Mute on {MentionText.Of(user)} ended, but I couldn't take the mute role off: "
        + $"{GaveUpWhy(failure)}. Remove it by hand.";

    [Pure]
    private static string GaveUpWhy(ItemFailure failure) =>
        failure switch
        {
            ItemFailure.Refused => "I'm not allowed to (Manage Roles, or the role order)",
            ItemFailure.Defect => "something went wrong",
            ItemFailure.TargetGone => "they weren't in the server",
            ItemFailure.RoleGone => "the mute role no longer exists",
            _ => throw new UnreachableException($"Unhandled failure {failure}."),
        };
}
