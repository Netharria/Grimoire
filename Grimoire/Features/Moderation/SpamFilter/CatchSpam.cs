// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Mute;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.SpamFilter;

/// <summary>
///     The spam filter's shell (spec 3.7, section 2.1): it skips what isn't a member's own message, copies what the
///     core needs (C5) and hands the effect to the runner. It replaces the old handler of the same name and <c>SpamTrackerModule</c>.
/// </summary>
[JetBrains.Annotations.UsedImplicitly]
internal sealed class SpamEvents(EventRunner runner) : IEventHandler<MessageCreatedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, MessageCreatedEventArgs args) =>
        SpamMessage.From(args) is { } message
            ? runner.Run(CatchSpam<GrimoireRuntime>.Handler, message.Guild,
                () => CatchSpam<GrimoireRuntime>.Run(message))
            : Task.CompletedTask;
}

/// <summary>A message the spam filter looks at, as the shell copied it (spec 3.7, section 3.1).</summary>
/// <param name="Parents">The channel's tree, each channel to its parent, for the overrides' walk.</param>
/// <param name="Bot">The bot as a member, from DSharpPlus's cache, for the rank check without a REST call.</param>
public sealed record SpamMessage(
    GuildId Guild,
    string GuildName,
    ChannelId Channel,
    IReadOnlyDictionary<ChannelId, ChannelId?> Parents,
    MessageFacts Facts,
    MemberSnapshot Author,
    bool AuthorOwnsTheGuild,
    MemberSnapshot Bot)
{
    /// <summary>
    ///     None for anything but a member's own regular message or reply: no system messages (Q14b, defect 15), no bots,
    ///     no webhooks such as PluralKit's proxies (SPAM-31).
    /// </summary>
    public static SpamMessage? From(MessageCreatedEventArgs args)
    {
        // DSharpPlus hasn't finished its nullable notations.
        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (args.Guild is null
            || args.Message.MessageType is not DiscordMessageType.Default and not DiscordMessageType.Reply
            || args.Message.WebhookId is not null
            || args.Author is not DiscordMember { IsBot: false } member
            || args.Guild.CurrentMember is not { } bot)
            return null;

        var content = args.Message.Content ?? string.Empty;
        return new SpamMessage(
            args.Guild.GetGuildId(),
            args.Guild.Name,
            args.Channel.GetChannelId(),
            args.Channel.BuildChannelTree().ToDictionary(),
            new MessageFacts(
                args.Message.GetMessageId(),
                args.Message.Timestamp,
                content.Length,
                content.GetHashCode(StringComparison.Ordinal),
                content.Count(character => character == '\n'),
                args.Message.Attachments.Count > 0,
                args.Message.Embeds.Count,
                args.Message.MentionedRoles.Count + args.Message.MentionedUsers.Count),
            MemberSnapshot.From(member),
            member.IsOwner,
            MemberSnapshot.From(bot));
    }
}

/// <summary>Why caught spam was deleted without a mute (spec 3.7, section 3.3).</summary>
public enum NotMutedBecause
{
    /// <summary>The Moderation module is off (KI-107, OQ-3).</summary>
    ModerationOff,

    /// <summary>No mute role is set (OQ-3).</summary>
    NoMuteRole,

    /// <summary>The configured role no longer exists (SPAM-29): a guild issue.</summary>
    MuteRoleMissing,

    /// <summary>The bot lacks Manage Roles, or the role is at or above it (SPAM-27, 28): a guild issue.</summary>
    CannotGiveRole
}

/// <summary>What catching spam came to. Never a failure: setup problems are guild issues, not errors.</summary>
public abstract record SpamOutcome
{
    private SpamOutcome()
    {
    }

    /// <summary>Recorded and given (or queued, when Discord refused after the checks passed).</summary>
    public sealed record Muted(MuteNotice Notice, DirectMessageOutcome Dm, MuteApplication Application)
        : SpamOutcome;

    /// <summary>The member already has a mute in force, which stands (OQ-1). Nothing recorded.</summary>
    public sealed record AlreadyMuted(Settings.Domain.Mute InForce) : SpamOutcome;

    /// <summary>Deleted only.</summary>
    public sealed record NotMuted(NotMutedBecause Why) : SpamOutcome;
}

/// <summary>
///     The spam filter (spec 3.7, section 2.1): the cheap checks first (the cached module flag, the exemption, the
///     cached overrides, the in-memory score), then for a verdict the mute through <c>/Mute</c>'s steps (Q35,
///     SIN-12), the mod log, and the delete last (M-6), handed to the delete log first (Q15).
/// </summary>
public static class CatchSpam<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>,
    Has<Eff<RT>, IAlertIO>, Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, IGuildLogIO>,
    Has<Eff<RT>, IGuildIssueIO>, Has<Eff<RT>, IBotDeletionIO>, Has<Eff<RT>, ISpamTrackerIO>
{
    public const string Handler = "SpamFilter";
    public const string DeleteReason = "Spam detected.";

    /// <summary>The moderation action's name, as <c>/Mute</c>'s, for the DM's log line and the action counter.</summary>
    public const string Action = "mute";

    private const string Category = "Grimoire.Moderation.SpamFilter";

    /// <summary>Every spam mute's reason (SIN-10): one value, not a string turned back into a reason.</summary>
    public static readonly ModerationReason Reason = ModerationReason.Create("Auto mod: Spam detected.").Match(
        Succ: reason => reason,
        Fail: _ => throw new UnreachableException("The spam reason is a valid reason."));

    public static Eff<RT, Unit> Run(SpamMessage message) =>
        from enabled in Settings<RT>.IsEnabled(message.Guild, Module.AntiSpam)
        from _ in Effect.When(enabled && !SpamRules.Exempt(message.Author, message.AuthorOwnsTheGuild),
            Filtered(message))
        select unit;

    private static Eff<RT, Unit> Filtered(SpamMessage message) =>
        from overrides in Settings<RT>.Read<SpamFilterOverrides>(message.Guild)
        from _ in Effect.When(overrides.Filters(message.Channel, message.Parents), Scored(message))
        select unit;

    private static Eff<RT, Unit> Scored(SpamMessage message) =>
        from verdict in SpamTracker<RT>.Score(new SpamKey(message.Guild, message.Author.User.Id), message.Facts)
        from _ in SpamTelemetry<RT>.Scored(verdict)
        from __ in WhenSpam(message, verdict)
        select unit;

    /// <summary>Its own method, not a pattern test in the query, so the query's <c>SelectMany</c> is plain to Rider.</summary>
    private static Eff<RT, Unit> WhenSpam(SpamMessage message, SpamVerdict verdict) =>
        Effect.When(verdict is SpamVerdict.Spam, Caught(message));

    /// <summary>
    ///     A verdict: act, tell the mod log, then delete. Nothing after the record fails the handler before the delete:
    ///     the log is only queued, its enqueue is caught, and the DM and the grant never fail (section 2.1).
    /// </summary>
    private static Eff<RT, Unit> Caught(SpamMessage message) =>
        from at in Clock<RT>.UtcNow
        from outcome in Act(message, ItemState.Stored(at))
        from _ in Boundary<RT>.Quietly(GuildLogs<RT>.Post(LogOf(message, outcome, at)), Category,
            "Could not queue the spam filter's log in guild {GuildId}", message.Guild.Value)
        from __ in Delete(message)
        from ___ in SpamTelemetry<RT>.Caught(outcome)
        select unit;

    /// <summary>The checks that need no write first, so a setup problem records nothing (SPAM-27 to 29).</summary>
    private static Eff<RT, SpamOutcome> Act(SpamMessage message, DateTimeOffset at) =>
        from moderation in Settings<RT>.WhenEnabled<ModerationConfig>(message.Guild)
        from outcome in WithConfig(message, at, moderation)
        select outcome;

    private static Eff<RT, SpamOutcome> WithConfig(SpamMessage message, DateTimeOffset at,
        Option<ModerationConfig> moderation) =>
        moderation.Match(
            None: () => NotMuted(NotMutedBecause.ModerationOff),
            Some: config => Optional(config.MuteRole).Match(
                None: () => NotMuted(NotMutedBecause.NoMuteRole),
                Some: role => WithRole(message, at, config, role)));

    private static Eff<RT, SpamOutcome> WithRole(SpamMessage message, DateTimeOffset at, ModerationConfig config,
        RoleId role) =>
        from found in Effect.OrNone(Discord<RT>.GetRole(message.Guild, role))
        from outcome in found.Match(
            None: () => Refused(GuildIssueCatalog.SpamMuteRoleMissing(message.Guild), NotMutedBecause.MuteRoleMissing),
            Some: snapshot => SpamRules.CanMute(message.Bot, snapshot)
                ? Mute(message, at, config, role)
                : Refused(GuildIssueCatalog.CannotGiveSpamMuteRole(message.Guild, role),
                    NotMutedBecause.CannotGiveRole))
        select outcome;

    /// <summary>The escalation (OQ-2, DD-1), then the record, which never replaces a mute in force (OQ-1).</summary>
    private static Eff<RT, SpamOutcome> Mute(SpamMessage message, DateTimeOffset at, ModerationConfig config,
        RoleId role) =>
        from recent in Db<RT>.Query<SinSql.SinRow>(
            SinSql.MutesSince(message.Guild, message.Author.User.Id, at - SpamEscalation.Window))
        let duration = SpamEscalation.Length(
            SpamEscalation.Counted(recent.Map(row => row.ToRecord()), config.AutoPardon, at))
        from recording in MuteActions<RT>.RecordUnlessMuted(
            NewSin.Mute(new ModerationActor.System(), message.Author.User.Id, message.Guild, at, Some(Reason)),
            new MuteOrder(message.Guild, message.Author.User.Id, new ModerationActor.System(), at, duration, role))
        from outcome in Recorded(message, recording, role, duration)
        select outcome;

    private static Eff<RT, SpamOutcome> Recorded(SpamMessage message, MuteRecording recording, RoleId role,
        ModerationDuration duration) =>
        recording switch
        {
            MuteRecording.AlreadyMuted(var inForce) =>
                Eff<RT, SpamOutcome>.Pure(new SpamOutcome.AlreadyMuted(inForce)),
            MuteRecording.Recorded(var mute) => Muted(message, mute, role, duration),
            _ => throw new UnreachableException($"Unhandled mute recording {recording}.")
        };

    /// <summary><c>/Mute</c>'s order after the record (spec 3.4): the first try at the role, then the DM (Q3b).</summary>
    private static Eff<RT, SpamOutcome> Muted(SpamMessage message, Settings.Domain.Mute mute, RoleId role,
        ModerationDuration duration) =>
        from application in MuteActions<RT>.Give(mute, message.Author, role, Reason.Value)
        let notice = new MuteNotice(message.Guild, message.GuildName, message.Author.User.Id, mute.SinId,
            mute.SetBy, duration, Some(Reason), mute.SetAt)
        from dm in ModerationDirectMessages<RT>.Send(Action, message.Guild, message.Author.User,
            Some(message.Author), SpamEmbeds.DirectMessage(notice))
        from _ in ModerationTelemetry<RT>.Acted(Action, dm)
        from __ in MuteTelemetry<RT>.Applied(application, MuteTelemetry.ViaSpam)
        select (SpamOutcome)new SpamOutcome.Muted(notice, dm, application);

    /// <summary>A setup problem: the guild is told (once a day, by the reporter), and the spam only deleted.</summary>
    private static Eff<RT, SpamOutcome> Refused(GuildIssue issue, NotMutedBecause why) =>
        Boundary<RT>.Quietly(GuildIssues<RT>.Report(issue), Category, "Could not report guild issue {Code}",
                issue.Code)
            .Map(_ => (SpamOutcome)new SpamOutcome.NotMuted(why));

    private static Eff<RT, SpamOutcome> NotMuted(NotMutedBecause why) =>
        Eff<RT, SpamOutcome>.Pure(new SpamOutcome.NotMuted(why));

    /// <summary>The mod log post: <c>/Mute</c>'s embed for a mute (SIN-12, UX 1), a yellow line otherwise (UX 3, 4).</summary>
    [Pure]
    private static GuildLogMessage LogOf(SpamMessage message, SpamOutcome outcome, DateTimeOffset at) =>
        outcome switch
        {
            SpamOutcome.Muted(var notice, var dm, var application) => GuildLogMessage.Embed(message.Guild,
                GuildLogType.Moderation, at, MuteEmbeds.Muted(notice, dm, application, Some(message.Channel))),
            SpamOutcome.AlreadyMuted(var inForce) => GuildLogMessage.Text(message.Guild, GuildLogType.Moderation, at,
                SpamEmbeds.AlreadyMuted(message.Author.User.Id, message.Channel, inForce), GrimoireColor.Yellow),
            SpamOutcome.NotMuted(var why) => GuildLogMessage.Text(message.Guild, GuildLogType.Moderation, at,
                SpamEmbeds.NotMuted(message.Author.User.Id, message.Channel, why), GrimoireColor.Yellow),
            _ => throw new UnreachableException($"Unhandled spam outcome {outcome}.")
        };

    /// <summary>
    ///     Last, so a refusal can't cost the DM or the log (M-6), and told to the delete log first (Q15). A message
    ///     already gone is done (<c>Discord.DeleteMessage</c>); a refusal is the guild's setup (UX 5); anything else, an
    ///     outage, fails the handler, after everything else is done.
    /// </summary>
    private static Eff<RT, Unit> Delete(SpamMessage message) =>
        from _ in BotDeletions<RT>.Expect(message.Facts.Id, BotDeletionReason.Spam)
        from deleted in Boundary<RT>.Attempt(Discord<RT>.DeleteMessage(message.Channel, message.Facts.Id, DeleteReason))
        from __ in Deleted(message, deleted)
        select unit;

    /// <summary>What a delete came to: a refusal is reported and succeeds; any other failure fails.</summary>
    private static Eff<RT, Unit> Deleted(SpamMessage message, Fin<Unit> deleted) =>
        deleted.Match(
            Succ: Eff<RT, Unit>.Pure,
            Fail: error => error is Forbidden
                ? Boundary<RT>.Quietly(
                    GuildIssues<RT>.Report(GuildIssueCatalog.CannotDeleteSpam(message.Guild, message.Channel)),
                    Category, "Could not report guild issue {Code}", "spam.cannot-delete")
                : Eff<RT, Unit>.Fail(error));
}
