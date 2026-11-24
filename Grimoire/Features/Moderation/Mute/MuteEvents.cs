// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using JetBrains.Annotations;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Mute;

using Mute = Grimoire.Settings.Domain.Mute;

/// <summary>The two mute events' shells: they copy the ids and hand the effect to the runner (C5).</summary>
[UsedImplicitly]
internal sealed class MuteEventHandlers(EventRunner runner)
    : IEventHandler<GuildMemberAddedEventArgs>, IEventHandler<GuildDownloadCompletedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, GuildMemberAddedEventArgs args)
    {
        var guild = args.Guild.GetGuildId();
        var user = args.Member.GetUserId();
        return runner.Run(MuteRejoined<GrimoireRuntime>.Handler, guild,
            () => MuteRejoined<GrimoireRuntime>.Handle(guild, user));
    }

    public Task HandleEventAsync(DiscordClient sender, GuildDownloadCompletedEventArgs args)
    {
        var guilds = toSeq(args.Guilds.Keys.Select(id => new GuildId(id)).ToArray());
        return runner.Run(MuteRestore<GrimoireRuntime>.Handler, None, () => MuteRestore<GrimoireRuntime>.Handle(guilds));
    }
}

/// <summary>
///     A member joins (spec 3.4, section 2.4), replacing <c>UserJoinedWhileMuted</c>. Leaving and rejoining doesn't
///     escape a mute (owner, 2026-11-21): a mute still in force gives its role back. A Pending one becomes Active
///     (TD-4); an Active one gets its role again and stays as it is (MOD-128).
/// </summary>
public static class MuteRejoined<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>,
    Has<Eff<RT>, IAlertIO>, Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, IGuildLogIO>,
    Has<Eff<RT>, IGuildIssueIO>
{
    public const string Handler = "MuteRejoined";
    private const string Category = "Grimoire.Moderation.Mute";

    // The module gate first (MOD-10): a guild with Moderation off pays no query per join.
    public static Eff<RT, Unit> Handle(GuildId guild, UserId user) =>
        Settings<RT>.IsEnabled(guild, Module.Moderation)
            .Bind(enabled => enabled ? Reapply(guild, user) : Effect.Done<RT>());

    private static Eff<RT, Unit> Reapply(GuildId guild, UserId user) =>
        from now in Clock<RT>.UtcNow
        from row in Db<RT>.QueryOptional<MuteSql.MuteRecord>(MuteSql.InForce(guild, user))
        // Past its end, it's the processor's to close (MOD-129, MOD-130): rejoining after the end gives nothing.
        from _ in Effect.ForSome(row.Map(record => record.ToMute()).Filter(mute => mute.EndTime > now),
            mute => Give(mute, now))
        select unit;

    private static Eff<RT, Unit> Give(Mute mute, DateTimeOffset now) =>
        from configured in MuteProcessing<RT>.Configured(mute.GuildId)
        from application in MuteActions<RT>.Apply(mute, configured, "Rejoined while muted")
        from _ in AfterGive(mute, application, now)
        select unit;

    /// <summary>A Pending mute goes the processor's way (Active, or a retry); an Active one was given again.</summary>
    private static Eff<RT, Unit> AfterGive(Mute mute, MuteApplication application, DateTimeOffset now) =>
        mute.State is ItemState.Pending
            ? MuteProcessing<RT>.AfterApply(mute, application, now, MuteTelemetry.ViaRejoin)
            : Reapplied(mute, application, now);

    /// <summary>An Active mute's role given again. A failure is reported, not stored: there's no try to count.</summary>
    private static Eff<RT, Unit> Reapplied(Mute mute, MuteApplication application, DateTimeOffset now) =>
        application switch
        {
            MuteApplication.Applied =>
                from _ in MuteTelemetry<RT>.Restored(MuteTelemetry.ViaRejoin)
                from __ in GuildLogs<RT>.Post(mute.GuildId, GuildLogType.Moderation,
                    Eff<RT, GuildLogMessage>.Pure(GuildLogMessage.Text(mute.GuildId, GuildLogType.Moderation, now,
                        MuteEmbeds.RejoinedLog(mute.UserId))))
                select unit,
            MuteApplication.Queued(var error, var failure) => failure.Match(
                None: () => Eff<RT, Unit>.Fail(error),
                Some: stored => stored switch
                {
                    ItemFailure.Refused => Boundary<RT>.Quietly(
                        GuildIssues<RT>.Report(GuildIssueCatalog.CannotMuteMember(mute.GuildId, mute.UserId)),
                        Category, "Could not report the mute issue to guild {GuildId}", mute.GuildId.Value),
                    ItemFailure.RoleGone => Boundary<RT>.Quietly(
                        GuildIssues<RT>.Report(GuildIssueCatalog.MuteRoleMissing(mute.GuildId)),
                        Category, "Could not report the mute issue to guild {GuildId}", mute.GuildId.Value),
                    ItemFailure.Defect => Eff<RT, Unit>.Fail(error),
                    _ => Effect.Done<RT>()
                }),
            _ => Effect.Done<RT>()
        };
}

/// <summary>
///     The startup check (spec 3.4, section 2.5): after a guild download, gives the role back to members whose mute is
///     still Active but who don't hold it, because they rejoined while the bot couldn't see the join. A role taken off
///     by hand comes back too: the mute is in force until <c>/Unmute</c> or its end.
/// </summary>
public static class MuteRestore<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>,
    Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, IGuildLogIO>, Has<Eff<RT>, IGuildIssueIO>
{
    public const string Handler = "MuteRestore";
    private const string Category = "Grimoire.Moderation.Mute";
    public const string AuditReason = "Mute restored: rejoined while I was offline";

    /// <summary>Each mute on its own: a failure on one is logged, and the rest are still checked.</summary>
    public static Eff<RT, Unit> Handle(Seq<GuildId> guilds) =>
        from now in Clock<RT>.UtcNow
        from rows in Db<RT>.Query<MuteSql.MuteRecord>(MuteSql.ActiveInGuilds(guilds, now))
        from restored in RestoreEach(rows, now)
        from _ in Telemetry<RT>.Tag(Tags.Of((TelemetryNames.MutesChecked, rows.Count),
            (TelemetryNames.MutesRestoredCount, restored)))
        from __ in Log<RT>.Information(Category, "The startup check looked at {Checked} mutes and restored {Restored}",
            rows.Count, restored)
        select unit;

    /// <summary>How many mutes were given back, each tried one after another.</summary>
    private static Eff<RT, int> RestoreEach(Seq<MuteSql.MuteRecord> rows, DateTimeOffset now) =>
        rows.Map(row => row.ToMute()).Fold(Eff<RT, int>.Pure(0), (count, mute) =>
            count.Bind(sum => Attempted(mute, now).Map(one => one ? sum + 1 : sum)));

    private static Eff<RT, bool> Attempted(Mute mute, DateTimeOffset now) =>
        Boundary<RT>.Attempt(Restore(mute, now)).Bind(result => result.Match(
            Succ: Eff<RT, bool>.Pure,
            Fail: error => Boundary<RT>.ShuttingDown.Bind(shuttingDown => shuttingDown
                ? Eff<RT, bool>.Fail(error)
                : from _ in Log<RT>.Warning(Category, Boundary<RT>.ExceptionOf(error),
                      "Could not restore mute {SinId} in guild {GuildId}: {Reason}", mute.SinId.Value,
                      mute.GuildId.Value, error.Message)
                  from __ in BotRefusals<RT>.Report(error, Category)
                  select false)));

    /// <summary>True when the role was given back.</summary>
    private static Eff<RT, bool> Restore(Mute mute, DateTimeOffset now) =>
        from enabled in Settings<RT>.IsEnabled(mute.GuildId, Module.Moderation)
        from restored in RestoreWhen(enabled, mute, now)
        select restored;

    /// <summary>Nothing is given back while the module is off.</summary>
    private static Eff<RT, bool> RestoreWhen(bool enabled, Mute mute, DateTimeOffset now) =>
        enabled ? RestoreMember(mute, now) : Eff<RT, bool>.Pure(false);

    private static Eff<RT, bool> RestoreMember(Mute mute, DateTimeOffset now) =>
        from member in Discord<RT>.FindMember(mute.GuildId, mute.UserId)
        from restored in member.Match(
            // Absent: the rejoin handler gives it back when they return.
            None: () => Eff<RT, bool>.Pure(false),
            Some: present =>
                from configured in Settings<RT>.Read<Settings.Domain.Documents.ModerationConfig>(mute.GuildId)
                    .Map(config => Optional(config.MuteRole))
                from role in MuteActions<RT>.ResolveRole(mute.GuildId, Optional(mute.MuteRoleId), configured)
                from given in role.Match(
                    None: () => (configured.IsSome
                            ? GuildIssues<RT>.Report(GuildIssueCatalog.MuteRoleMissing(mute.GuildId))
                            : Effect.Done<RT>())
                        .Map(_ => false),
                    Some: found => MuteRoles.Holds(present, found)
                        ? Eff<RT, bool>.Pure(false)
                        : from _ in Discord<RT>.GrantRole(mute.GuildId, mute.UserId, found, AuditReason)
                          from __ in MuteTelemetry<RT>.Restored(MuteTelemetry.ViaStartup)
                          from ___ in GuildLogs<RT>.Post(mute.GuildId, GuildLogType.Moderation,
                              Eff<RT, GuildLogMessage>.Pure(GuildLogMessage.Text(mute.GuildId,
                                  GuildLogType.Moderation, now, MuteEmbeds.RestoredLog(mute.UserId))))
                          select true)
                select given)
        select restored;
}
