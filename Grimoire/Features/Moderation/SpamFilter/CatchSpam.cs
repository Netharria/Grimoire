// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Mute;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.Messages;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.SpamFilter;

/// <summary>
///     The spam filter: the cheap checks first (the cached module flag, the exemption, the cached overrides, the
///     in-memory score), then for a verdict the mute through <c>/Mute</c>'s steps, the mod log, and the delete last,
///     announced to the delete log first.
/// </summary>
public static class CatchSpam<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IAlertIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IGuildIssueIO>,
        Has<Eff<RT>, IBotDeletionIO>,
        Has<Eff<RT>, ISpamTrackerIO>
{
    /// <summary>
    ///     Scores the message, unless its author is exempt or its channel isn't filtered. Changes nothing but the
    ///     author's points: a verdict is acted on by <see cref="Catch" />.
    /// </summary>
    public static Eff<RT, SpamCheck> Score(SpamMessage message) =>
        SpamRules.Exempt(message.Author, message.AuthorOwnsTheGuild)
            ? Eff<RT, SpamCheck>.Pure(new SpamCheck.NotChecked())
            : Settings<RT>
                .Read<SpamFilterOverrides>(message.Guild)
                .Bind(overrides =>
                    overrides.Filters(message.Channel, message.Parents)
                        ? Scored(message)
                        : Eff<RT, SpamCheck>.Pure(new SpamCheck.NotChecked())
                );

    private static Eff<RT, SpamCheck> Scored(SpamMessage message) =>
        from verdict in SpamTracker<RT>.Score(
            new SpamKey(message.Guild, message.Author.User.Id),
            message.Facts
        )
        from _ in SpamTelemetry<RT>.Scored(verdict)
        select new SpamCheck.Scored(verdict).As();

    /// <summary>
    ///     Catches spam: act, tell the mod log, then delete. Nothing after the record fails the step before the delete:
    ///     the log is only queued, its enqueue is caught, and the DM and the grant never fail.
    /// </summary>
    public static Eff<RT, Unit> Catch(SpamMessage message) =>
        from at in Clock<RT>.UtcNow
        from outcome in Act(message, StoredTime.Of(at))
        from _ in Boundary<RT>.Quietly(
            GuildLogs<RT>.Post(LogOf(message, outcome, at)),
            Category,
            "Could not queue the spam filter's log in guild {GuildId}",
            message.Guild.Value
        )
        from __ in Delete(message)
        from ___ in SpamTelemetry<RT>.Caught(outcome)
        select unit;

    /// <summary>Every spam mute's reason.</summary>
    public static readonly ModerationReason Reason = ModerationReason
        .Create("Auto mod: Spam detected.")
        .Match(
            Succ: reason => reason,
            Fail: _ => throw new UnreachableException("The spam reason is a valid reason.")
        );

    /// <summary>The checks that need no write first: a setup problem records nothing.</summary>
    private static Eff<RT, SpamOutcome> Act(SpamMessage message, DateTimeOffset at) =>
        from moderation in Settings<RT>.WhenEnabled<ModerationConfig>(message.Guild)
        from outcome in WithConfig(message, at, moderation)
        select outcome;

    private static Eff<RT, SpamOutcome> WithConfig(
        SpamMessage message,
        DateTimeOffset at,
        Option<ModerationConfig> moderation
    ) =>
        moderation.Match(
            None: () => NotMuted(NotMutedBecause.ModerationOff),
            Some: config =>
                Optional(config.MuteRole)
                    .Match(
                        None: () => NotMuted(NotMutedBecause.NoMuteRole),
                        Some: role => WithRole(message, at, config, role)
                    )
        );

    private static Eff<RT, SpamOutcome> NotMuted(NotMutedBecause why) =>
        Eff<RT, SpamOutcome>.Pure(new SpamOutcome.NotMuted(why));

    private static Eff<RT, SpamOutcome> WithRole(
        SpamMessage message,
        DateTimeOffset at,
        ModerationConfig config,
        RoleId role
    ) =>
        from found in Effect.OrNone(Discord<RT>.GetRole(message.Guild, role))
        from outcome in WithFoundRole(message, at, config, role, found)
        select outcome;

    private static Eff<RT, SpamOutcome> WithFoundRole(
        SpamMessage message,
        DateTimeOffset at,
        ModerationConfig config,
        RoleId role,
        Option<RoleSnapshot> found
    ) =>
        found.Match(
            None: () =>
                Refused(
                    GuildIssueCatalog.SpamMuteRoleMissing(message.Guild),
                    NotMutedBecause.MuteRoleMissing
                ),
            Some: snapshot =>
                Discord<RT>
                    .GetBotMember(message.Guild)
                    .Bind(bot =>
                        SpamRules.CanMute(bot, snapshot)
                            ? Mute(message, at, config, role)
                            : Refused(
                                GuildIssueCatalog.CannotGiveSpamMuteRole(message.Guild, role),
                                NotMutedBecause.CannotGiveRole
                            )
                    )
        );

    /// <summary>A setup problem: the guild is told (once a day, by the reporter), and the spam only deleted.</summary>
    private static Eff<RT, SpamOutcome> Refused(GuildIssue issue, NotMutedBecause why) =>
        Boundary<RT>
            .Quietly(
                GuildIssues<RT>.Report(issue),
                Category,
                "Could not report guild issue {Code}",
                issue.Code
            )
            .Map(_ => new SpamOutcome.NotMuted(why).As());

    private const string Category = "Grimoire.Moderation.SpamFilter";

    /// <summary>The escalation, then the record, which never replaces a mute in force.</summary>
    private static Eff<RT, SpamOutcome> Mute(
        SpamMessage message,
        DateTimeOffset at,
        ModerationConfig config,
        RoleId role
    ) =>
        from recent in Db<RT>.Query<SinSql.SinRow>(
            SinSql.MutesSince(message.Guild, message.Author.User.Id, at - SpamEscalation.Window)
        )
        let duration = SpamEscalation.Length(
            SpamEscalation.Counted(recent.Map(row => row.ToSin()), config.AutoPardon, at)
        )
        from recording in MuteActions<RT>.RecordUnlessMuted(
            NewSin.Mute(
                new ModerationActor.System(),
                message.Author.User.Id,
                message.Guild,
                at,
                Some(Reason)
            ),
            new MuteOrder(
                message.Guild,
                message.Author.User.Id,
                new ModerationActor.System(),
                at,
                duration,
                role
            )
        )
        from outcome in Recorded(message, recording, role, duration)
        select outcome;

    private static Eff<RT, SpamOutcome> Recorded(
        SpamMessage message,
        MuteRecording recording,
        RoleId role,
        ModerationDuration duration
    ) =>
        recording switch
        {
            MuteRecording.AlreadyMuted(var inForce) => Eff<RT, SpamOutcome>.Pure(
                new SpamOutcome.AlreadyMuted(inForce)
            ),
            MuteRecording.Recorded(var mute) => Muted(message, mute, role, duration),
        };

    /// <summary><c>/Mute</c>'s order after the record: the first try at the role, then the DM.</summary>
    private static Eff<RT, SpamOutcome> Muted(
        SpamMessage message,
        Domain.Mute mute,
        RoleId role,
        ModerationDuration duration
    ) =>
        from application in MuteActions<RT>.Give(mute, message.Author, role, Reason.Value)
        let notice = new MuteNotice(
            message.Guild,
            message.GuildName,
            message.Author.User.Id,
            mute.Sin,
            mute.SetBy,
            duration,
            Some(Reason),
            mute.SetAt
        )
        from dm in ModerationDirectMessages<RT>.Send(
            Action,
            message.Guild,
            message.Author.User,
            Some(message.Author),
            CatchSpam.DirectMessage(notice)
        )
        from _ in ModerationTelemetry<RT>.Acted(Action, dm)
        from __ in MuteTelemetry<RT>.Applied(application, MuteTelemetry.ViaSpam)
        select new SpamOutcome.Muted(notice, dm, application).As();

    /// <summary>The moderation action's name, as <c>/Mute</c>'s, for the DM's log line and the action counter.</summary>
    public const string Action = "mute";

    /// <summary>The mod log post: <c>/Mute</c>'s embed for a mute, a yellow line otherwise.</summary>
    [Pure]
    private static GuildLogMessage LogOf(
        SpamMessage message,
        SpamOutcome outcome,
        DateTimeOffset at
    ) =>
        outcome switch
        {
            SpamOutcome.Muted(var notice, var dm, var application) => GuildLogMessage.Embed(
                message.Guild,
                GuildLogType.Moderation,
                at,
                MuteEmbeds.Muted(notice, dm, application, Some(message.Channel))
            ),
            SpamOutcome.AlreadyMuted(var inForce) => GuildLogMessage.Text(
                message.Guild,
                GuildLogType.Moderation,
                at,
                CatchSpam.AlreadyMuted(message.Author.User.Id, message.Channel, inForce),
                GrimoireColor.Yellow
            ),
            SpamOutcome.NotMuted(var why) => GuildLogMessage.Text(
                message.Guild,
                GuildLogType.Moderation,
                at,
                CatchSpam.NotMuted(message.Author.User.Id, message.Channel, why),
                GrimoireColor.Yellow
            ),
        };

    /// <summary>
    ///     Deletes the message, announced to the delete log first. A message already gone is done
    ///     (<c>Discord.DeleteMessage</c>); a refusal is reported as a guild issue; anything else, an outage, fails the
    ///     handler, after everything else is done.
    /// </summary>
    private static Eff<RT, Unit> Delete(SpamMessage message) =>
        from _ in BotDeletions<RT>.Expect(message.Facts.Id, new BotDeletion.Spam())
        from deleted in Boundary<RT>.Attempt(
            Discord<RT>.DeleteMessage(message.Channel, message.Facts.Id, DeleteReason)
        )
        from __ in Deleted(message, deleted)
        select unit;

    public const string Handler = "SpamFilter";
    public const string DeleteReason = "Spam detected.";

    /// <summary>What a delete came to: a refusal is reported and succeeds; any other failure fails.</summary>
    private static Eff<RT, Unit> Deleted(SpamMessage message, Fin<Unit> deleted) =>
        deleted.Match(Eff<RT, Unit>.Pure, error =>
            error is Forbidden
                ? Boundary<RT>.Quietly(
                    GuildIssues<RT>.Report(
                        GuildIssueCatalog.CannotDeleteSpam(message.Guild, message.Channel)
                    ),
                    Category,
                    "Could not report guild issue {Code}",
                    "spam.cannot-delete"
                )
                : Eff<RT, Unit>.Fail(error)
        );
}

/// <summary>What scoring a message came to.</summary>
public closed record SpamCheck
{
    /// <summary>Not scored: the author is exempt, or the channel isn't filtered.</summary>
    public sealed record NotChecked : SpamCheck;

    public sealed record Scored(SpamVerdict Verdict) : SpamCheck;

    /// <summary>This case as a <see cref="SpamCheck" />.</summary>
    public SpamCheck As() => this;
}

public enum NotMutedBecause
{
    /// <summary>The Moderation module is off.</summary>
    ModerationOff,

    /// <summary>No mute role is set.</summary>
    NoMuteRole,

    /// <summary>The configured role doesn't exist: a guild issue.</summary>
    MuteRoleMissing,

    /// <summary>The bot lacks Manage Roles, or the role is at or above it: a guild issue.</summary>
    CannotGiveRole,
}

/// <summary>What catching spam came to. Never a failure: setup problems are guild issues, not errors.</summary>
public closed record SpamOutcome
{
    /// <summary>Recorded and given (or queued, when Discord refused after the checks passed).</summary>
    public sealed record Muted(
        MuteNotice Notice,
        DirectMessageOutcome Dm,
        MuteApplication Application
    ) : SpamOutcome;

    /// <summary>The member already has a mute in force, which stands. Nothing recorded.</summary>
    public sealed record AlreadyMuted(Domain.Mute InForce) : SpamOutcome;

    /// <summary>Deleted only.</summary>
    public sealed record NotMuted(NotMutedBecause Why) : SpamOutcome;

    /// <summary>This case as a <see cref="SpamOutcome" />.</summary>
    public SpamOutcome As() => this;
}

public static class CatchSpam
{
    /// <summary>
    ///     Spam from a member who's already muted: one line for each state. Active: the role is on, but doesn't stop
    ///     them in that channel. Pending: the role isn't on yet.
    /// </summary>
    [Pure]
    public static string AlreadyMuted(UserId user, ChannelId channel, Domain.Mute inForce) =>
        inForce.State is ItemState.Pending
            ? $"{Deleted(user, channel)} Their mute until {Timestamp(inForce.EndTime)} isn't in force yet: I couldn't "
                + "give the mute role, and I'm still trying."
            : $"{Deleted(user, channel)} They're already muted until {Timestamp(inForce.EndTime)}, but the mute role "
                + "doesn't stop them posting there. Check the channel's permissions, or run `/Diagnostics Fix`.";

    [Pure]
    private static string Deleted(UserId user, ChannelId channel) =>
        $"Deleted spam from {MentionText.Of(user)} in {MentionText.Of(channel)}.";

    [Pure]
    private static string Timestamp(DateTimeOffset at) => $"<t:{at.ToUnixTimeSeconds()}:f>";

    /// <summary>What the muted member is sent: the server in bold, and why.</summary>
    [Pure]
    public static DiscordEmbed DirectMessage(MuteNotice notice) =>
        ModerationEmbeds.DirectMessage(
            "Muted",
            $"You have been muted in **{notice.GuildName}** for {notice.Duration} by the spam filter: you sent too "
                + "many messages too quickly.",
            GrimoireColor.Red
        );

    /// <summary>Spam deleted, but nobody muted, and why.</summary>
    [Pure]
    public static string NotMuted(UserId user, ChannelId channel, NotMutedBecause why) =>
        $"{Deleted(user, channel)} Nobody was muted: {Why(why)}";

    [Pure]
    private static string Why(NotMutedBecause why) =>
        why switch
        {
            NotMutedBecause.ModerationOff => "the Moderation module is off.",
            NotMutedBecause.NoMuteRole =>
                "no mute role is set. Use `/Mutes Create` or `/Mutes Set`.",
            NotMutedBecause.MuteRoleMissing => "the mute role no longer exists.",
            NotMutedBecause.CannotGiveRole => "I can't give the mute role.",
            _ => throw new UnreachableException($"Unhandled reason {why}."),
        };
}

/// <summary>
///     The spam filter's input: a member's own message, with what the core needs copied from it.
/// </summary>
public sealed record SpamMessage(
    GuildId Guild,
    string GuildName,
    ChannelId Channel,
    IReadOnlyDictionary<ChannelId, ChannelId?> Parents,
    MessageFacts Facts,
    MemberSnapshot Author,
    bool AuthorOwnsTheGuild
)
{
    /// <summary>The spam filter's view of a member's message; None for a webhook's.</summary>
    public static Option<SpamMessage> Of(MessageContext message) =>
        message.Poster is Poster.Member(var author, var ownsTheGuild)
            ? new SpamMessage(
                message.Guild,
                message.GuildName,
                message.Channel,
                message.Parents,
                message.Facts,
                author,
                ownsTheGuild
            )
            : None;
}
