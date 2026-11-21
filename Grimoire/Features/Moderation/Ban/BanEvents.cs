// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Sins;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Ban;

/// <summary>Who banned, as far as the bot can tell (spec 3.3, section 3.5).</summary>
public abstract record BanAttribution
{
    private BanAttribution()
    {
    }

    /// <summary>Through <c>/Ban</c>: the claim says who, why and when.</summary>
    public sealed record ByCommand(PendingBan Pending) : BanAttribution;

    /// <summary>From Discord's client, and the audit log names the moderator (or nobody: System).</summary>
    public sealed record FromAuditLog(ModerationActor Actor, Option<ModerationReason> Reason) : BanAttribution;

    /// <summary>The audit log couldn't say. The ban itself may still carry its reason (KI-08, M-10).</summary>
    public sealed record Unattributed(Option<ModerationReason> Reason) : BanAttribution;
}

/// <summary>
///     <c>GUILD_BAN_ADD</c>, the only writer of ban sins (KI-03): it takes <c>/Ban</c>'s claim when there is one, else
///     asks the audit log, records the sin and posts the mod log (spec 3.3, section 2.1).
/// </summary>
public static class BanAdded<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>, Has<Eff<RT>, IDatabaseIO>,
    Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, IBanHandoffIO>, Has<Eff<RT>, IGuildLogIO>,
    Has<Eff<RT>, IGuildIssueIO>
{
    public const string Handler = "BanAdded";
    private const string Category = "Grimoire.Moderation";

    public static Eff<RT, Unit> Handle(GuildId guild, UserId user) =>
        Settings<RT>.IsEnabled(guild, Module.Moderation)
            .Bind(enabled => enabled ? Record(guild, user) : Effect.Done<RT>());

    private static Eff<RT, Unit> Record(GuildId guild, UserId user) =>
        from claim in BanHandoff<RT>.TakeBan(guild, user)
        from now in Clock<RT>.UtcNow
        from attribution in claim.Match(
            Some: pending => Eff<RT, BanAttribution>.Pure(new BanAttribution.ByCommand(pending)),
            None: () => Attribute(guild, user))
        let newSin = NewSinOf(attribution, guild, user, now)
        from sin in Db<RT>.WriteReturning<SinId>(SinSql.Insert(newSin))
        from _ in WakeCommand(attribution, sin)
        from __ in Telemetry<RT>.Count(Counter.BansRecorded, Tags.Of((TelemetryNames.BanSource, SourceOf(attribution))))
        from ___ in GuildLogs<RT>.Post(guild, GuildLogType.Moderation,
            Eff<RT, GuildLogMessage>.Pure(GuildLogMessage.Embed(guild, GuildLogType.Moderation, newSin.At,
                BanEmbeds.Logged(user, sin, attribution, newSin.At))))
        select unit;

    /// <summary>Wakes the waiting <c>/Ban</c>, when the ban came from it.</summary>
    private static Eff<RT, Unit> WakeCommand(BanAttribution attribution, SinId sin) =>
        attribution is BanAttribution.ByCommand command
            ? BanHandoff<RT>.Recorded(command.Pending, sin)
                .Bind(_ => Telemetry<RT>.Event(TelemetryNames.BanClaimedEvent, Tags.Empty))
            : Effect.Done<RT>();

    /// <summary>The sin to record. The command's ban takes the command's time; a client ban, the handler's.</summary>
    [Pure]
    public static NewSin NewSinOf(BanAttribution attribution, GuildId guild, UserId user, DateTimeOffset now) =>
        attribution switch
        {
            BanAttribution.ByCommand(var pending) => NewSin.Ban(new ModerationActor.Moderator(pending.Claim.Moderator),
                user, guild, pending.Claim.At, pending.Claim.Reason),
            BanAttribution.FromAuditLog(var actor, var reason) => NewSin.Ban(actor, user, guild, now, reason),
            BanAttribution.Unattributed(var reason) => NewSin.Ban(new ModerationActor.System(), user, guild, now,
                reason),
            // C# 15 can't prove this switch complete without closed (spec 4.1 Part B).
            _ => throw new UnreachableException($"Unhandled ban attribution {attribution}.")
        };

    /// <summary>The <c>grimoire.ban.source</c> tag. Pure and bounded.</summary>
    [Pure]
    public static string SourceOf(BanAttribution attribution) => attribution switch
    {
        BanAttribution.ByCommand => "command",
        BanAttribution.FromAuditLog => "audit_log",
        _ => "unattributed"
    };

    /// <summary>
    ///     A ban made outside the bot. Never fails, except at shutdown: if the audit log can't say who did it, the ban is
    ///     still recorded, as System, with the ban's own reason.
    /// </summary>
    private static Eff<RT, BanAttribution> Attribute(GuildId guild, UserId user) =>
        Boundary<RT>.Attempt(Discord<RT>.FindAuditLogEntry(guild, AuditLogAction.Ban, user))
            .Bind(found => found.Match(
                Succ: entry => entry.Match(
                    Some: value => ReasonOf(guild, value.Reason).Map(reason => (BanAttribution)
                        new BanAttribution.FromAuditLog(value.Responsible.Match(
                            responsible => (ModerationActor)new ModerationActor.Moderator(
                                new ModeratorId(responsible.Value)),
                            () => new ModerationActor.System()), reason)),
                    None: () => Unattributed(guild, user)),
                Fail: error => AuditLogFailed(guild, error).Bind(_ => Unattributed(guild, user))));

    private static Eff<RT, Unit> AuditLogFailed(GuildId guild, Error error) =>
        Boundary<RT>.ShuttingDown.Bind(shuttingDown => shuttingDown
            ? Eff<RT, Unit>.Fail(error)
            : error is Forbidden
                ? Log<RT>.Information(Category, "Could not read the audit log in guild {GuildId}: {Reason}",
                        guild.Value, error.Message)
                    .Bind(_ => Boundary<RT>.Quietly(GuildIssues<RT>.Report(GuildIssueCatalog.CannotReadAuditLog(guild)),
                        Category, "Could not report the audit log issue to guild {GuildId}", guild.Value))
                : Log<RT>.Information(Category, "Could not read the audit log in guild {GuildId}: {Reason}",
                    guild.Value, error.Message));

    /// <summary>The ban's own reason, through the ban lookup; any failure there means no reason.</summary>
    private static Eff<RT, BanAttribution> Unattributed(GuildId guild, UserId user) =>
        Boundary<RT>.Attempt(Discord<RT>.GetBan(guild, user))
            .Bind(found => found.Match(
                Succ: ban => ReasonOf(guild, ban.Reason),
                Fail: _ => Eff<RT, Option<ModerationReason>>.Pure(None)))
            .Map(reason => (BanAttribution)new BanAttribution.Unattributed(reason));

    /// <summary>An unusable reason, such as one over 1000 characters, is left out: never a lost ban.</summary>
    private static Eff<RT, Option<ModerationReason>> ReasonOf(GuildId guild, Option<string> text) =>
        ModerationReason.CreateIfNotBlank(text.OrNull()).Match(
            Succ: Eff<RT, Option<ModerationReason>>.Pure,
            Fail: error => Log<RT>.Information(Category, "Left out an unusable ban reason in guild {GuildId}: {Reason}",
                    guild.Value, error.Message)
                .Map(_ => Option<ModerationReason>.None));
}

/// <summary>
///     <c>GUILD_BAN_REMOVE</c>: logs the newest ban sin of the user, who banned them and who unbanned them (KI-09, spec
///     3.3 section 2.2). An unban with no ban on record logs nothing (MOD-35).
/// </summary>
public static class BanRemoved<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>, Has<Eff<RT>, IDatabaseIO>,
    Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, IBanHandoffIO>, Has<Eff<RT>, IGuildLogIO>
{
    public const string Handler = "BanRemoved";

    public static Eff<RT, Unit> Handle(GuildId guild, UserId user) =>
        Settings<RT>.IsEnabled(guild, Module.Moderation)
            .Bind(enabled => enabled ? Log(guild, user) : Effect.Done<RT>());

    // The claim is taken first, so an unban with no ban sin still clears it.
    private static Eff<RT, Unit> Log(GuildId guild, UserId user) =>
        from claim in BanHandoff<RT>.TakeUnban(guild, user)
        from latest in Db<RT>.QueryOptional<SinSql.LatestBanRow>(SinSql.LatestBan(guild, user))
        from _ in Effect.ForSome(latest, row =>
            from unbannedBy in claim.Match(
                Some: moderator => Eff<RT, Option<ModeratorId>>.Pure(Some(moderator)),
                None: () => WhoUnbanned(guild, user))
            from now in Clock<RT>.UtcNow
            from posted in GuildLogs<RT>.Post(guild, GuildLogType.Moderation,
                Eff<RT, GuildLogMessage>.Pure(GuildLogMessage.Embed(guild, GuildLogType.Moderation, now,
                    BanEmbeds.UnbanLogged(user, row.ToLatestBan(), unbannedBy, now))))
            select posted)
        select unit;

    /// <summary>An unban made outside the bot. Who did it is a nicety, so any failure just leaves it out.</summary>
    private static Eff<RT, Option<ModeratorId>> WhoUnbanned(GuildId guild, UserId user) =>
        Boundary<RT>.Attempt(Discord<RT>.FindAuditLogEntry(guild, AuditLogAction.Unban, user))
            .Map(found => found.Match(
                Succ: entry => entry.Bind(value => value.Responsible).Map(id => new ModeratorId(id.Value)),
                Fail: _ => Option<ModeratorId>.None));
}

/// <summary>The two ban events' shells: they copy the ids and hand the effect to the runner (C5).</summary>
[UsedImplicitly]
internal sealed class BanEventHandlers(EventRunner runner)
    : IEventHandler<GuildBanAddedEventArgs>, IEventHandler<GuildBanRemovedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, GuildBanAddedEventArgs args)
    {
        var guild = args.Guild.GetGuildId();
        var user = args.Member.GetUserId();
        return runner.Run(BanAdded<GrimoireRuntime>.Handler, guild, () => BanAdded<GrimoireRuntime>.Handle(guild, user));
    }

    public Task HandleEventAsync(DiscordClient sender, GuildBanRemovedEventArgs args)
    {
        var guild = args.Guild.GetGuildId();
        var user = args.Member.GetUserId();
        return runner.Run(BanRemoved<GrimoireRuntime>.Handler, guild,
            () => BanRemoved<GrimoireRuntime>.Handle(guild, user));
    }
}
