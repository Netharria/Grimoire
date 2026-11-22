// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Functional.Workers;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Mute;

using Mute = Grimoire.Settings.Domain.Mute;

/// <summary>
///     The mute outbox's worker (spec 3.4, section 2.3), replacing <c>MuteBackgroundTasks</c>. Every 5 seconds it reads
///     the due mutes of the bot's guilds and runs each as its own item: a Pending one is applied, one past its end is
///     lifted. Retries live on the row, so a restart keeps them.
/// </summary>
internal sealed class MuteProcessor(GrimoireEnv env, OutboxBacklog backlog)
    : EffectBackgroundService(env, TimeSpan.FromSeconds(5))
{
    /// <summary>The most mutes one tick takes; the rest wait for the next, earliest end first.</summary>
    public const int Limit = 50;

    protected override Eff<GrimoireRuntime, Unit> Tick() =>
        from guilds in Discord<GrimoireRuntime>.JoinedGuilds
        // Before the guild download there's nothing the bot can reach: today's "keep for later".
        from _ in guilds.IsEmpty ? Effect.Done<GrimoireRuntime>() : this.Process(guilds)
        select unit;

    private Eff<GrimoireRuntime, Unit> Process(Seq<GuildId> guilds) =>
        from now in Clock<GrimoireRuntime>.UtcNow
        from rows in Db<GrimoireRuntime>.Query<MuteSql.MuteRecord>(MuteSql.Due(now, guilds, Limit))
        let mutes = rows.Map(row => row.ToMute())
        from _ in Eff<GrimoireRuntime, Unit>.Lift(() =>
        {
            var work = mutes.Map(mute => MuteWork.Decide(mute, now));
            backlog.Record(OutboxBacklog.MuteKind, work.Count(item => item is MuteWork.Apply),
                work.Count(item => item is MuteWork.Lift));
            return unit;
        })
        from __ in mutes.Fold(Effect.Done<GrimoireRuntime>(), (done, mute) => done.Bind(_ =>
            this.Items.Item($"mute {mute.SinId.Value}", MuteProcessing<GrimoireRuntime>.Process(mute, now))))
        select unit;
}

/// <summary>
///     The outbox backlog the <c>grimoire.outbox.due</c> gauge reports (spec 3.4, section 7): how many due items the
///     last tick of each outbox found, by phase. A value stuck at the tick's limit means the worker is behind.
/// </summary>
internal sealed class OutboxBacklog
{
    public const string MuteKind = "mute";
    public const string ChannelLockKind = "channel_lock";
    public const string ThreadLockKind = "thread_lock";

    private readonly Atom<HashMap<(string Kind, string Phase), int>> _due = Atom(HashMap<(string, string), int>());

    public IEnumerable<(string Kind, string Phase, int Count)> Due =>
        this._due.Value.AsIterable().Select(entry => (entry.Key.Kind, entry.Key.Phase, entry.Value));

    /// <summary>The due items the last tick of <paramref name="kind" />'s worker found, by phase (specs 3.4, 3.5).</summary>
    public void Record(string kind, int apply, int lift) =>
        this._due.Swap(due => due
            .AddOrUpdate((kind, "apply"), apply)
            .AddOrUpdate((kind, "lift"), lift));
}

/// <summary>
///     What the processor does with one due mute, and what it records afterwards (spec 3.4, section 2.3). Expected
///     failures (Discord's refusals, a member or role that's gone) are stored on the row and reported to the guild;
///     the item succeeds. Only an outage and a defect fail it: an outage uses up no try (TD-4), a defect is alerted.
/// </summary>
public static class MuteProcessing<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>,
    Has<Eff<RT>, IAlertIO>, Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, IGuildLogIO>,
    Has<Eff<RT>, IGuildIssueIO>
{
    private const string Category = "Grimoire.Moderation.Mute";

    public static Eff<RT, Unit> Process(Mute mute, DateTimeOffset now) =>
        MuteWork.Decide(mute, now) switch
        {
            MuteWork.Apply => Configured(mute.GuildId).Bind(configured =>
                MuteActions<RT>.Apply(mute, configured, "Mute applied")
                    .Bind(application => AfterApply(mute, application, now))),
            MuteWork.Lift => Configured(mute.GuildId).Bind(configured =>
                MuteActions<RT>.Lift(mute, configured)
                    .Bind(outcome => AfterLift(mute, configured, outcome, now))),
            _ => Effect.Done<RT>()
        };

    /// <summary>The guild's mute role setting, the fallback when the recorded role is gone.</summary>
    public static Eff<RT, Option<RoleId>> Configured(GuildId guild) =>
        Settings<RT>.Read<ModerationConfig>(guild).Map(config => Optional(config.MuteRole));

    /// <summary>After an apply, by the processor or a rejoin of a member whose mute is still Pending.</summary>
    public static Eff<RT, Unit> AfterApply(Mute mute, MuteApplication application, DateTimeOffset now,
        string via = MuteTelemetry.ViaProcessor) =>
        application switch
        {
            MuteApplication.Applied applied =>
                from _ in MuteTelemetry<RT>.Applied(applied, via)
                from __ in Log(mute.GuildId, now, MuteEmbeds.NowInForceLog(mute.UserId))
                select unit,
            // TD-4: an absent member's mute waits for them, and uses up no try.
            MuteApplication.AwaitingRejoin or MuteApplication.Queued(_, { IsSome: true, Case: ItemFailure.TargetGone }) =>
                Db<RT>.Execute(MuteSql.Park(mute.SinId, OutboxSchedule.Parked(now, mute.EndTime))).Map(_ => unit),
            MuteApplication.Queued(var error, var failure) => failure.Match(
                None: () => Eff<RT, Unit>.Fail(error),
                Some: stored =>
                    from _ in Failed(mute, OutboxSchedule.NextApply(mute.Retry.Attempts + 1, now, mute.EndTime),
                        stored)
                    from __ in stored switch
                    {
                        ItemFailure.Refused => Report(GuildIssueCatalog.CannotMuteMember(mute.GuildId, mute.UserId)),
                        ItemFailure.RoleGone => Report(GuildIssueCatalog.MuteRoleMissing(mute.GuildId)),
                        _ => Effect.Done<RT>()
                    }
                    from ___ in stored is ItemFailure.Defect ? Eff<RT, Unit>.Fail(error) : Effect.Done<RT>()
                    select unit),
            _ => throw new UnreachableException($"Unhandled mute application {application}.")
        };

    private static Eff<RT, Unit> AfterLift(Mute mute, Option<RoleId> configured, LiftOutcome outcome,
        DateTimeOffset now) =>
        outcome switch
        {
            LiftOutcome.Lifted(var member) =>
                from expired in Expire(mute, now, None)
                from _ in expired
                    ? Expired(mute, member, now)
                    : ReapplyNewer(mute, configured, now)
                select unit,
            LiftOutcome.NothingToLift(var why) =>
                from expired in Expire(mute, now, Some(why))
                from _ in expired ? NothingLifted(mute, configured, why, now) : Effect.Done<RT>()
                select unit,
            LiftOutcome.Failed(var error) => ItemFailures.Of(error).Match(
                None: () => Eff<RT, Unit>.Fail(error),
                Some: failure => LiftFailed(mute, failure, error, now)),
            _ => throw new UnreachableException($"Unhandled lift outcome {outcome}.")
        };

    /// <summary>The role is off: the DM and the log, unless the mute was never applied (UX 5).</summary>
    private static Eff<RT, Unit> Expired(Mute mute, MemberSnapshot member, DateTimeOffset now) =>
        mute.State is ItemState.Pending
            ? Log(mute.GuildId, now, MuteEmbeds.EndedUnappliedLog(mute.UserId))
            : from name in GuildName(mute.GuildId)
              from _ in ModerationDirectMessages<RT>.Send("mute expiry", mute.GuildId, member.User, Some(member),
                  MuteEmbeds.Ended(name))
              from __ in Log(mute.GuildId, now, MuteEmbeds.ExpiredLog(mute.UserId))
              select unit;

    /// <summary>
    ///     Nothing to take off: the member left (OQ-2) or the role is gone (MOD-136). The mute ended on time either way.
    ///     A Pending mute that never reached its member says so in the log.
    /// </summary>
    private static Eff<RT, Unit> NothingLifted(Mute mute, Option<RoleId> configured, ItemFailure why,
        DateTimeOffset now) =>
        from _ in why is ItemFailure.RoleGone && configured.IsSome
            ? Report(GuildIssueCatalog.MuteRoleMissing(mute.GuildId))
            : Effect.Done<RT>()
        from __ in mute.State is ItemState.Pending
            ? Log(mute.GuildId, now, MuteEmbeds.EndedUnappliedLog(mute.UserId))
            : Effect.Done<RT>()
        select unit;

    /// <summary>A refused or failed lift: try again at about 1, 5 and 15 minutes, then give up (TD-4).</summary>
    private static Eff<RT, Unit> LiftFailed(Mute mute, ItemFailure failure, Error error, DateTimeOffset now) =>
        from _ in OutboxSchedule.NextLift(mute.Retry.Attempts + 1, now).Match(
            Some: next => Failed(mute, next, failure),
            None: () =>
                from expired in Expire(mute, now, Some(failure))
                from __ in expired
                    ? from counted in MuteTelemetry<RT>.Transition("gave_up", MuteTelemetry.ViaProcessor)
                      from logged in GuildLogs<RT>.Post(mute.GuildId, GuildLogType.Moderation,
                          Eff<RT, GuildLogMessage>.Pure(GuildLogMessage.Text(mute.GuildId, GuildLogType.Moderation,
                              now, MuteEmbeds.GaveUpLog(mute.UserId, failure), GrimoireColor.Red, "Mute ended")))
                      select logged
                    : Effect.Done<RT>()
                select unit)
        from __ in failure is ItemFailure.Refused
            ? Report(GuildIssueCatalog.CannotUnmuteMember(mute.GuildId, mute.UserId))
            : Effect.Done<RT>()
        from ___ in failure is ItemFailure.Defect ? Eff<RT, Unit>.Fail(error) : Effect.Done<RT>()
        select unit;

    /// <summary>
    ///     The expiry lost a race: an unmute or a newer mute ended this one first. If a newer mute is in force, its role
    ///     may just have been taken off by this lift, so it's given again (spec 3.4, section 4; OQ-5).
    /// </summary>
    private static Eff<RT, Unit> ReapplyNewer(Mute mute, Option<RoleId> configured, DateTimeOffset now) =>
        from current in Db<RT>.QueryOptional<MuteSql.MuteRecord>(MuteSql.InForce(mute.GuildId, mute.UserId))
        from _ in Effect.ForSome(current.Map(row => row.ToMute()).Filter(newer => newer.SinId != mute.SinId),
            newer => MuteActions<RT>.Apply(newer, configured, "Mute applied").Map(_ => unit))
        select unit;

    /// <summary>
    ///     Expires the mute, recording why when it couldn't do its work. False when it had already ended (a race). A
    ///     give-up (a refusal or a defect) is counted by its caller as <c>gave_up</c>.
    /// </summary>
    private static Eff<RT, bool> Expire(Mute mute, DateTimeOffset now, Option<ItemFailure> why) =>
        from rows in Db<RT>.Execute(MuteSql.Expire(mute.SinId, now, why))
        from _ in rows == 1 && !why.Exists(failure => failure is ItemFailure.Refused or ItemFailure.Defect)
            ? MuteTelemetry<RT>.Transition("expired", MuteTelemetry.ViaProcessor)
            : Effect.Done<RT>()
        select rows == 1;

    private static Eff<RT, Unit> Failed(Mute mute, DateTimeOffset next, ItemFailure failure) =>
        from _ in Telemetry<RT>.Event(TelemetryNames.OutboxFailedEvent,
            Tags.Of((TelemetryNames.OutboxFailure, failure.ToString()),
                (TelemetryNames.Attempt, (mute.Retry.Attempts + 1).ToString(CultureInfo.InvariantCulture))))
        from __ in Db<RT>.Execute(MuteSql.Failed(mute, next, failure))
        select unit;

    private static Eff<RT, Unit> Report(GuildIssue issue) =>
        Boundary<RT>.Quietly(GuildIssues<RT>.Report(issue), Category, "Could not report guild issue {Code}",
            issue.Code);

    private static Eff<RT, Unit> Log(GuildId guild, DateTimeOffset now, string text) =>
        GuildLogs<RT>.Post(guild, GuildLogType.Moderation,
            Eff<RT, GuildLogMessage>.Pure(GuildLogMessage.Text(guild, GuildLogType.Moderation, now, text)));

    /// <summary>The server's name for the DM; "the server" if it can't be looked up, since the DM never fails.</summary>
    private static Eff<RT, string> GuildName(GuildId guild) =>
        Boundary<RT>.Attempt(Discord<RT>.GetGuild(guild))
            .Map(result => result.Match(Succ: found => found.Name, Fail: _ => "the server"));
}
