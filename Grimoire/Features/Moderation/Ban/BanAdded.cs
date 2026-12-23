// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation.Ban;

/// <summary>The ban event's shell: it copies the ids and hands the effect to the runner.</summary>
[UsedImplicitly]
internal sealed class BanAddedHandler(EventRunner runner) : IEventHandler<GuildBanAddedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, GuildBanAddedEventArgs args)
    {
        var guild = args.Guild.GetGuildId();
        var user = args.Member.GetUserId();
        return runner.Run(BanAdded<GrimoireRuntime>.Handler, guild, () =>
            BanAdded<GrimoireRuntime>.Handle(guild, user)
        );
    }
}

/// <summary>
///     <c>GUILD_BAN_ADD</c>, the only writer of ban sins: it takes <c>/Ban</c>'s claim when there is one, else asks the
///     audit log, records the sin and posts the mod log.
/// </summary>
public static class BanAdded<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IBanHandoffIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IGuildIssueIO>
{
    public static Eff<RT, Unit> Handle(GuildId guild, UserId user) =>
        Settings<RT>
            .IsEnabled(guild, Module.Moderation)
            .Bind(enabled => enabled ? Record(guild, user) : Effect.Done<RT>());

    private static Eff<RT, Unit> Record(GuildId guild, UserId user) =>
        from claim in BanHandoff<RT>.TakeBan(guild, user)
        from now in Clock<RT>.UtcNow
        from attribution in claim.Match(
            pending => Eff<RT, BanAttribution>.Pure(new BanAttribution.ByCommand(pending)),
            () => Attribute(guild, user)
        )
        let newSin = NewSinOf(attribution, guild, user, now)
        from sin in Db<RT>.WriteReturning<SinId>(SinSql.Insert(newSin))
        from _ in WakeCommand(attribution, sin)
        from __ in Telemetry<RT>.Count(
            Counter.BansRecorded,
            Tags.Of((ModerationTelemetry.BanSource, SourceOf(attribution)))
        )
        from ___ in GuildLogs<RT>.Post(
            guild,
            GuildLogType.Moderation,
            Eff<RT, GuildLogMessage>.Pure(
                GuildLogMessage.Embed(
                    guild,
                    GuildLogType.Moderation,
                    newSin.At,
                    BanAdded.Logged(user, sin, attribution, newSin.At)
                )
            )
        )
        select unit;

    /// <summary>
    ///     A ban made outside the bot. Never fails, except at shutdown: if the audit log can't say who did it, the ban is
    ///     still recorded, as System, with the ban's own reason.
    /// </summary>
    private static Eff<RT, BanAttribution> Attribute(GuildId guild, UserId user) =>
        Boundary<RT>
            .Attempt(Discord<RT>.FindAuditLogEntry(guild, AuditLogAction.Ban, user))
            .Bind(found =>
                found.Match(
                    entry =>
                        entry.Match(
                            value =>
                                ReasonOf(guild, value.Reason)
                                    .Map(reason =>
                                        (BanAttribution)
                                            new BanAttribution.FromAuditLog(
                                                value.Responsible.Match(
                                                    responsible =>
                                                        (ModerationActor)
                                                            new ModerationActor.Moderator(
                                                                new ModeratorId(responsible.Value)
                                                            ),
                                                    () => new ModerationActor.System()
                                                ),
                                                reason
                                            )
                                    ),
                            () => Unattributed(guild, user)
                        ),
                    error => AuditLogFailed(guild, error).Bind(_ => Unattributed(guild, user))
                )
            );

    /// <summary>An unusable reason, such as one over 1000 characters, is left out: never a lost ban.</summary>
    private static Eff<RT, Option<ModerationReason>> ReasonOf(GuildId guild, Option<string> text) =>
        ModerationReason
            .CreateIfNotBlank(text.OrNull())
            .Match(Succ: Eff<RT, Option<ModerationReason>>.Pure, Fail: error =>
                Log<RT>
                    .Information(
                        Category,
                        "Left out an unusable ban reason in guild {GuildId}: {Reason}",
                        guild.Value,
                        error.Message
                    )
                    .Map(_ => Option<ModerationReason>.None)
            );

    public const string Handler = "BanAdded";
    private const string Category = "Grimoire.Moderation";

    /// <summary>The <c>grimoire.ban.source</c> tag. Pure and bounded.</summary>
    [Pure]
    public static string SourceOf(BanAttribution attribution) =>
        attribution switch
        {
            BanAttribution.ByCommand => "command",
            BanAttribution.FromAuditLog => "audit_log",
            BanAttribution.Unattributed => "unattributed",
        };

    /// <summary>The ban's own reason, through the ban lookup; any failure there means no reason.</summary>
    private static Eff<RT, BanAttribution> Unattributed(GuildId guild, UserId user) =>
        Boundary<RT>
            .Attempt(Discord<RT>.GetBan(guild, user))
            .Bind(found =>
                found.Match(
                    ban => ReasonOf(guild, ban.Reason),
                    _ => Eff<RT, Option<ModerationReason>>.Pure(None)
                )
            )
            .Map(reason => (BanAttribution)new BanAttribution.Unattributed(reason));

    private static Eff<RT, Unit> AuditLogFailed(GuildId guild, Error error) =>
        Boundary<RT>.ShuttingDown.Bind(shuttingDown =>
            shuttingDown ? Eff<RT, Unit>.Fail(error)
            : error is Forbidden
                ? Log<RT>
                    .Information(
                        Category,
                        "Could not read the audit log in guild {GuildId}: {Reason}",
                        guild.Value,
                        error.Message
                    )
                    .Bind(_ =>
                        Boundary<RT>.Quietly(
                            GuildIssues<RT>.Report(GuildIssueCatalog.CannotReadAuditLog(guild)),
                            Category,
                            "Could not report the audit log issue to guild {GuildId}",
                            guild.Value
                        )
                    )
            : Log<RT>.Information(
                Category,
                "Could not read the audit log in guild {GuildId}: {Reason}",
                guild.Value,
                error.Message
            )
        );

    /// <summary>The sin to record. The command's ban takes the command's time; a client ban, the handler's.</summary>
    [Pure]
    public static NewSin NewSinOf(
        BanAttribution attribution,
        GuildId guild,
        UserId user,
        DateTimeOffset now
    ) =>
        attribution switch
        {
            BanAttribution.ByCommand(var pending) => NewSin.Ban(
                new ModerationActor.Moderator(pending.Claim.Moderator),
                user,
                guild,
                pending.Claim.At,
                pending.Claim.Reason
            ),
            BanAttribution.FromAuditLog(var actor, var reason) => NewSin.Ban(
                actor,
                user,
                guild,
                now,
                reason
            ),
            BanAttribution.Unattributed(var reason) => NewSin.Ban(
                new ModerationActor.System(),
                user,
                guild,
                now,
                reason
            ),
        };

    /// <summary>Wakes the waiting <c>/Ban</c>, when the ban came from it.</summary>
    private static Eff<RT, Unit> WakeCommand(BanAttribution attribution, SinId sin) =>
        attribution is BanAttribution.ByCommand command
            ? BanHandoff<RT>
                .Recorded(command.Pending, sin)
                .Bind(_ => Telemetry<RT>.Event(ModerationTelemetry.BanClaimedEvent, Tags.Empty))
            : Effect.Done<RT>();
}

/// <summary>Who banned, as far as the bot can tell.</summary>
public closed record BanAttribution
{
    /// <summary>Through <c>/Ban</c>: the claim says who, why and when.</summary>
    public sealed record ByCommand(PendingBan Pending) : BanAttribution;

    /// <summary>From Discord's client, and the audit log names the moderator (or nobody: System).</summary>
    public sealed record FromAuditLog(
        ModerationActor Actor,
        LanguageExt.Option<ModerationReason> Reason
    ) : BanAttribution;

    /// <summary>The audit log couldn't say. The ban itself may still carry its reason.</summary>
    public sealed record Unattributed(Option<ModerationReason> Reason) : BanAttribution;
}

public static class BanAdded
{
    /// <summary>The ban's mod log post, from the event, however the ban was made.</summary>
    [Pure]
    public static DiscordEmbed Logged(
        UserId user,
        SinId sin,
        BanAttribution attribution,
        DateTimeOffset at
    ) =>
        (
            attribution switch
            {
                BanAttribution.ByCommand(var pending) => ModerationEmbeds.Action(
                    "Banned",
                    user,
                    sin,
                    new ModerationActor.Moderator(pending.Claim.Moderator),
                    pending.Claim.Reason,
                    pending.Claim.Dm,
                    GrimoireColor.Red,
                    pending.Claim.At
                ),
                BanAttribution.FromAuditLog(var actor, var reason) => ModerationEmbeds.Action(
                    "Banned",
                    user,
                    sin,
                    actor,
                    reason,
                    None,
                    GrimoireColor.Red,
                    at
                ),
                BanAttribution.Unattributed(var reason) => ModerationEmbeds.Action(
                    "Banned",
                    user,
                    sin,
                    None,
                    reason,
                    None,
                    GrimoireColor.Red,
                    at
                ),
            }
        ).Build();
}
