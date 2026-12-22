// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Data;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Data;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;

namespace Grimoire.Functional.Telemetry;

public enum OperationKind
{
    Command,
    Interaction,
    Event,
    WorkerTick,
    WorkerItem,
    GuildLogPost,
    AlertPost,
    GuildIssue,
    Database,
    Discord,
    PluralKit,
    Settings
}

/// <summary>Tag names and values. Values are ids, numbers, enums or fixed labels: never free text.</summary>
public sealed record Tags(Seq<(string Name, object Value)> Items)
{
    public static readonly Tags Empty = new(Seq<(string, object)>());

    /// <summary>The tags whose value isn't null, in order.</summary>
    public static Tags Of(params (string Name, object? Value)[] tags) =>
        new(toSeq(tags.Where(tag => tag.Value is not null).Select(tag => (tag.Name, tag.Value!))));

    public Tags Add(Tags more) => new(Items + more.Items);

    public Tags Add(string name, object? value) => value is null ? this : new Tags(Items.Add((name, value)));

    /// <summary>The value of a tag, for tests and the sampler.</summary>
    public Option<object> Find(string name) =>
        Items.Find(tag => tag.Name == name).Map(tag => tag.Value);
}

/// <summary>
///     What one span is about, as data. Built by the factories, which fix its name, kind and first tags. Never holds
///     content, a person's name, SQL text or a user id.
/// </summary>
public sealed record Operation(OperationKind Kind, string Name, Tags Tags)
{
    /// <summary>
    ///     A span this one follows from without being its child: a guild log post links to the span that queued it.
    /// </summary>
    public Option<ActivityContext> LinkedTo { get; init; }

    /// <summary>"command warn", "db Warn.InsertSin". Bounded: never an id or free text.</summary>
    public string SpanName => Kind switch
    {
        OperationKind.Command => $"command {Name}",
        OperationKind.Interaction => $"interaction {Name}",
        OperationKind.Event => $"event {Name}",
        OperationKind.WorkerTick => $"worker {Name}",
        OperationKind.WorkerItem => "worker.item",
        OperationKind.GuildLogPost => "guildlog post",
        OperationKind.AlertPost => "alert post",
        OperationKind.GuildIssue => "guild issue",
        OperationKind.Database => $"db {Name}",
        OperationKind.Discord => $"discord {Name}",
        OperationKind.PluralKit => $"pluralkit {Name}",
        OperationKind.Settings => $"settings {Name}",
        _ => Name
    };

    /// <summary>A boundary's span: it starts a trace, and the sampler keeps it without a parent.</summary>
    public bool IsRoot => Kind is OperationKind.Command or OperationKind.Interaction or OperationKind.Event
        or OperationKind.WorkerTick or OperationKind.GuildLogPost or OperationKind.AlertPost
        or OperationKind.GuildIssue;

    public ActivityKind ActivityKind => Kind switch
    {
        OperationKind.Command or OperationKind.Interaction => ActivityKind.Server,
        OperationKind.Event or OperationKind.GuildLogPost or OperationKind.AlertPost or OperationKind.GuildIssue
            => ActivityKind.Consumer,
        OperationKind.WorkerTick or OperationKind.WorkerItem => ActivityKind.Internal,
        _ => ActivityKind.Client
    };

    /// <summary>The dependency a call goes to, for <c>grimoire.call.duration</c>. None for boundaries and items.</summary>
    public Option<string> Dependency => Kind switch
    {
        OperationKind.Database => "db",
        OperationKind.Discord => "discord",
        OperationKind.PluralKit => "pluralkit",
        OperationKind.Settings => "settings",
        _ => None
    };

    /// <summary>The tags the span starts with: the operation's own, plus <c>grimoire.root</c> on a boundary's.</summary>
    public Tags StartTags => IsRoot ? Tags.Add(TelemetryNames.Root, true) : Tags;

    public static Operation Command(Invocation invocation, TimeSpan queueDelay) =>
        new(OperationKind.Command, invocation.Command, Tags.Of(
                (TelemetryNames.Command, invocation.Command),
                (TelemetryNames.Invocation, invocation.Kind is InvocationKind.Slash ? "slash" : "text"),
                (TelemetryNames.GuildId, GuildOf(invocation.Guild)),
                (TelemetryNames.QueueDelayMs, (long)Math.Max(0, queueDelay.TotalMilliseconds)))
            .Add(CommandOptions.Tags(invocation.Options)));

    /// <summary>"interaction save": a button, menu or modal answered by its route, whose name is bounded.</summary>
    public static Operation Interaction(string route, Option<GuildId> guild, TimeSpan queueDelay) =>
        new(OperationKind.Interaction, route, Tags.Of(
            (TelemetryNames.InteractionRoute, route),
            (TelemetryNames.GuildId, GuildOf(guild)),
            (TelemetryNames.QueueDelayMs, (long)Math.Max(0, queueDelay.TotalMilliseconds))));

    public static Operation Event(string handler, Option<GuildId> guild) =>
        new(OperationKind.Event, handler, Tags.Of(
            (TelemetryNames.Handler, handler),
            (TelemetryNames.GuildId, GuildOf(guild))));

    public static Operation WorkerTick(string worker) =>
        new(OperationKind.WorkerTick, worker, Tags.Of((TelemetryNames.Worker, worker)));

    /// <summary>The key goes in a tag, not the name.</summary>
    public static Operation WorkerItem(string worker, string key) =>
        new(OperationKind.WorkerItem, worker, Tags.Of(
            (TelemetryNames.Worker, worker),
            (TelemetryNames.WorkerItem, key)));

    public static Operation GuildLogPost(GuildId guild, string logType) =>
        new(OperationKind.GuildLogPost, "post", Tags.Of(
            (TelemetryNames.GuildId, guild.Value.ToString()),
            (TelemetryNames.GuildLogType, logType)));

    /// <summary>"alert post": one urgent alert taken from the queue, tagged with its type.</summary>
    public static Operation AlertPost(string alertType) =>
        new(OperationKind.AlertPost, "post", Tags.Of((TelemetryNames.AlertType, alertType)));

    /// <summary>"guild issue": one guild issue reported, tagged with its bounded code.</summary>
    public static Operation GuildIssue(GuildId guild, string code) =>
        new(OperationKind.GuildIssue, "report", Tags.Of(
            (TelemetryNames.GuildId, guild.Value.ToString()),
            (TelemetryNames.IssueCode, code)));

    public static Operation Database(Sql sql) =>
        new(OperationKind.Database, sql.Name, Tags.Of(
            (TelemetryNames.DbSystem, "postgresql"),
            (TelemetryNames.SqlRead, sql.IsRead)));

    public static Operation DatabaseTransaction(IsolationLevel isolation) =>
        new(OperationKind.Database, "transaction", Tags.Of(
            (TelemetryNames.DbSystem, "postgresql"),
            (TelemetryNames.DbIsolation, isolation.ToString())));

    public static Operation Discord(string operation, Option<GuildId> guild = default) =>
        new(OperationKind.Discord, operation, Tags.Of((TelemetryNames.GuildId, GuildOf(guild))));

    public static Operation PluralKit() => new(OperationKind.PluralKit, "PluralKit.GetMessage", Tags.Empty);

    /// <summary>"settings Modules.Read". The kind and action are bounded; the guild is a tag.</summary>
    public static Operation Settings(SettingsDocument document, SettingsAction action, GuildId guild) =>
        new(OperationKind.Settings, $"{document}.{action}", Tags.Of(
            (TelemetryNames.GuildId, guild.Value.ToString()),
            (TelemetryNames.SettingsDocument, document.ToString())));

    /// <summary>Ids as text.</summary>
    private static string? GuildOf(Option<GuildId> guild) => guild.Map(id => id.Value.ToString()).OrNull();
}

/// <summary>What a settings span does to its document.</summary>
public enum SettingsAction
{
    Read,
    Write,
    History
}

/// <summary>
///     The counters <see cref="Capabilities.ITelemetryIO.Count" /> adds to. <c>grimoire.worker.items</c> and
///     <c>grimoire.guildlog.posts</c> aren't here: the item's and the post's span counts them when it ends.
/// </summary>
public enum Counter
{
    /// <summary><c>grimoire.call.retries</c>: a failed attempt that's about to be retried.</summary>
    Retries,

    /// <summary><c>grimoire.guildlog.skipped</c>: the gate said no one would see the log.</summary>
    GuildLogSkipped,

    /// <summary><c>grimoire.guild_issues</c>: a guild issue reported for a refusal.</summary>
    GuildIssues,

    /// <summary><c>grimoire.settings.stale</c>: a settings read answered from fail-safe.</summary>
    SettingsStale,

    /// <summary><c>grimoire.moderation.actions</c>: a moderation action taken, with its DM's outcome.</summary>
    ModerationActions,

    /// <summary>
    ///     <c>grimoire.moderation.bans.recorded</c>: a ban sin recorded, by where its attribution came from.
    /// </summary>
    BansRecorded,

    /// <summary><c>grimoire.moderation.mute.transitions</c>: a mute changing state, and what moved it.</summary>
    MuteTransitions,

    /// <summary>
    ///     <c>grimoire.moderation.mute.restored</c>: a role given back to a member who left during a mute.
    /// </summary>
    MutesRestored,

    /// <summary><c>grimoire.moderation.lock.transitions</c>: a channel or thread lock changing state.</summary>
    LockTransitions,

    /// <summary>
    ///     <c>grimoire.moderation.thread_lock.enforced</c>: a message or reaction removed from a locked thread.
    /// </summary>
    ThreadLockEnforced,

    /// <summary><c>grimoire.moderation.spam.caught</c>: spam caught, by what was done about it.</summary>
    SpamCaught,

    /// <summary>
    ///     <c>grimoire.diagnostics.findings</c>: a problem <c>/Diagnostics Check</c> found, by its module and kind.
    /// </summary>
    DiagnosticsFindings,

    /// <summary>
    ///     <c>grimoire.moderation.diagnostics.fix.writes</c>: an overwrite <c>/Diagnostics Fix</c> wrote or meant to,
    ///     by its kind and outcome.
    /// </summary>
    DiagnosticsFixWrites,

    /// <summary>
    ///     <c>grimoire.settings.cleanup</c>: a setting removed because the channel, thread or role it named was
    ///     deleted, by the setting and what was deleted.
    /// </summary>
    SettingsCleanup,

    /// <summary><c>grimoire.guild_issues.recorded</c>: a guild issue kept for its guild, or a record that failed.</summary>
    GuildIssuesRecorded,

    /// <summary>
    ///     <c>grimoire.guild_issues.rechecked</c>: a recorded guild issue <c>/Diagnostics Check</c> or <c>Fix</c> checked
    ///     again, by whether it still holds and how it was checked.
    /// </summary>
    GuildIssuesRechecked,

    /// <summary>
    ///     <c>grimoire.settings.scan.existence</c>: a channel or role the settings scan looked up, by Discord's answer
    ///     and the kind of target.
    /// </summary>
    SettingsScanExistence,

    /// <summary><c>grimoire.event.step.failures</c>: a step of an event handler that failed, by its case.</summary>
    StepFailures,

    /// <summary>
    ///     <c>grimoire.message_log.attribution.failures</c>: a delete's audit-log read that failed, by its case.
    /// </summary>
    AttributionFailures,

    /// <summary><c>grimoire.user_log.cache</c>: a member update's lookup in the last-known cache, by hit or miss.</summary>
    UserProfileCache,

    /// <summary><c>grimoire.retention.rows</c>: rows the retention worker deleted, by table.</summary>
    RetentionRows,

    /// <summary><c>grimoire.xp.gains</c>: a message the XP step looked at, by what came of it.</summary>
    XpGains,

    /// <summary><c>grimoire.xp.rewards.results</c>: a due reward, by what came of giving it.</summary>
    XpRewardResults,

    /// <summary><c>grimoire.xp.compacted</c>: ledger rows and members the compaction folded, by kind.</summary>
    XpCompacted,

    /// <summary><c>grimoire.xp.leaderboard.names</c>: a leaderboard line, by which stored names it showed.</summary>
    LeaderboardNames,

    /// <summary><c>grimoire.xp.adjusted</c>: an award or a reclaim, by kind and whether a level was reached.</summary>
    XpAdjusted,

    /// <summary><c>grimoire.user_log.username_backfill</c>: a user the backfill asked Discord for, by what came of it.</summary>
    UsernameBackfill,

    /// <summary><c>grimoire.custom_command.used</c>: a custom command named in a use, by trigger and what came of it.</summary>
    CustomCommandUses,

    /// <summary><c>grimoire.custom_command.saved</c>: a saved version, by how it was saved.</summary>
    CustomCommandSaves,

    /// <summary><c>grimoire.custom_command.usage.compacted</c>: usage rows and keys the compaction folded, by kind.</summary>
    CustomCommandUsageCompacted,

    /// <summary><c>grimoire.settings.rule_changes</c>: an editor's menu choice that changed a setting, by editor and action.</summary>
    SettingsRuleChanges,

    /// <summary><c>grimoire.alerts.posts</c>: an urgent alert the poster finished, by what came of it.</summary>
    AlertPosts,

    /// <summary><c>grimoire.guild_issues.posts</c>: a guild issue report, by what came of its mod log post.</summary>
    GuildIssuePosts,

    /// <summary><c>grimoire.gateway.gaps</c>: a gap in the gateway's frames that ended, by how it reconnected.</summary>
    GatewayGaps,

    /// <summary><c>grimoire.message_log.quick_removals</c>: a reaction removed within the window, posted or not.</summary>
    QuickRemovals
}

/// <summary>
///     Every span, tag and instrument name, in one place: the tags (OpenTelemetry's names where a convention exists),
///     then the span events, then the instruments.
/// </summary>
public static class TelemetryNames
{
    /// <summary>The <c>ActivitySource</c> and <c>Meter</c> name.</summary>
    public const string Source = "Grimoire";

    public const string Root = "grimoire.root";
    public const string Outcome = "grimoire.outcome";
    public const string ErrorType = "error.type";
    public const string Command = "grimoire.command";
    public const string Invocation = "grimoire.invocation";
    public const string GuildId = "grimoire.guild.id";
    public const string QueueDelayMs = "grimoire.command.queue_delay_ms";

    /// <summary>The prefix of a command option's tags: <c>grimoire.command.option.{name}</c>.</summary>
    public const string CommandOption = "grimoire.command.option";

    public const string InteractionRoute = "grimoire.interaction.route";
    public const string Handler = "grimoire.handler";
    public const string Worker = "grimoire.worker";
    public const string WorkerItem = "grimoire.worker.item";
    public const string WorkerItems = "grimoire.worker.items";
    public const string GuildLogType = "grimoire.guildlog.type";
    public const string DbSystem = "db.system.name";
    public const string SqlRead = "grimoire.sql.read";
    public const string DbIsolation = "grimoire.db.isolation";
    public const string DbStatus = "db.response.status_code";
    public const string DbTable = "db.collection.name";
    public const string DbConstraint = "grimoire.db.constraint";
    public const string HttpStatus = "http.response.status_code";
    public const string DiscordCode = "grimoire.discord.code";
    public const string PluralKitProblem = "grimoire.pluralkit.problem";
    public const string PluralKitQueueWaitMs = "grimoire.pluralkit.queue_wait_ms";
    public const string Transient = "grimoire.transient";
    public const string Permission = "grimoire.permission";
    public const string Dependency = "grimoire.dependency";
    public const string OperationName = "grimoire.operation";
    public const string Attempt = "attempt";
    public const string IssueCode = "grimoire.issue.code";
    public const string AlertSeverity = "grimoire.alert.severity";
    public const string AlertType = "grimoire.alert.type";
    public const string AlertDropped = "grimoire.alert.dropped";
    public const string AlertPost = "grimoire.alert.post";
    public const string AlertFlushed = "grimoire.alert.flushed";
    public const string AlertReport = "grimoire.alert.report";
    public const string IssuePost = "grimoire.issue.post";
    public const string GatewayReconnection = "grimoire.gateway.reconnection";
    public const string SettingsDocument = "grimoire.settings.document";
    public const string SettingsCache = "grimoire.settings.cache";
    public const string SettingsWrite = "grimoire.settings.write";
    public const string SettingsAttempts = "grimoire.settings.attempts";
    public const string ModerationAction = "grimoire.moderation.action";
    public const string ModerationDm = "grimoire.moderation.dm";
    public const string BanSource = "grimoire.ban.source";
    public const string HandoffResult = "grimoire.handoff.result";
    public const string PardonFirst = "grimoire.pardon.first";
    public const string PublishPost = "grimoire.publish.post";
    public const string SinLogQuery = "grimoire.sinlog.query";
    public const string SinLogLines = "grimoire.sinlog.lines";
    public const string SinLogShow = "grimoire.sinlog.show";
    public const string MuteApplication = "grimoire.mute.application";
    public const string MuteTransition = "grimoire.mute.transition";
    public const string MuteVia = "grimoire.mute.via";
    public const string MutesChecked = "grimoire.mute.checked";
    public const string MutesRestoredCount = "grimoire.mute.restored";
    public const string LockApplication = "grimoire.lock.application";
    public const string LockKind = "grimoire.lock.kind";
    public const string LockTransition = "grimoire.lock.transition";
    public const string LockVia = "grimoire.lock.via";
    public const string ThreadLockWhat = "grimoire.thread_lock.what";
    public const string ThreadLockAuthor = "grimoire.thread_lock.author";
    public const string SpamVerdict = "grimoire.spam.verdict";
    public const string SpamOutcome = "grimoire.spam.outcome";
    public const string SpamPoints = "grimoire.spam.points";
    public const string Step = "grimoire.step";
    public const string MessageFate = "grimoire.message.fate";
    public const string MessageCommand = "grimoire.message.command";
    public const string CustomCommandTrigger = "grimoire.custom_command.trigger";
    public const string CustomCommandOutcome = "grimoire.custom_command.outcome";
    public const string CustomCommandSave = "grimoire.custom_command.save";
    public const string CustomCommandCompactedKind = "grimoire.custom_command.compacted.kind";
    public const string CustomCommandCompactionCheck = "grimoire.custom_command.compaction.check";
    public const string SettingsEditor = "grimoire.settings.editor";
    public const string InteractionPicked = "grimoire.interaction.picked";
    public const string SettingsEditorAction = "grimoire.settings.editor.action";
    public const string MessagePoster = "grimoire.message.poster";
    public const string MessageLogged = "grimoire.message.logged";
    public const string MessageDeleter = "grimoire.message.deleter";
    public const string MessageAttribution = "grimoire.message.attribution";
    public const string BulkCount = "grimoire.message.bulk.count";
    public const string BulkSaved = "grimoire.message.bulk.saved";
    public const string MessageReactions = "grimoire.message.reactions";
    public const string ReactionOutcome = "grimoire.reaction.outcome";
    public const string ReactionsCleared = "grimoire.reaction.cleared";
    public const string UserChanges = "grimoire.user.changes";
    public const string UserCache = "grimoire.user.cache";
    public const string RetentionTable = "grimoire.retention.table";
    public const string XpOutcome = "grimoire.xp.outcome";
    public const string XpRewards = "grimoire.xp.rewards";
    public const string XpRewardResult = "grimoire.xp.reward.result";
    public const string XpCompactedKind = "grimoire.xp.compacted.kind";
    public const string XpCompactionCheck = "grimoire.xp.compaction.check";
    public const string LeaderboardName = "grimoire.xp.leaderboard.name";
    public const string XpAdjustment = "grimoire.xp.adjustment";
    public const string XpLevelUp = "grimoire.xp.level_up";
    public const string BackfillOutcome = "grimoire.user.backfill.outcome";
    public const string UserSilent = "grimoire.user.silent";
    public const string SyncMembers = "grimoire.user.sync.members";
    public const string SyncUsernames = "grimoire.user.sync.usernames";
    public const string SyncDisplayNames = "grimoire.user.sync.display_names";
    public const string SyncAvatars = "grimoire.user.sync.avatars";
    public const string JoinInvite = "grimoire.join.invite";
    public const string InviteSync = "grimoire.invite.sync";
    public const string InviteDeleted = "grimoire.invite.deleted";
    public const string DiagnosticsSetup = "grimoire.diagnostics.setup";
    public const string DiagnosticsMuteChannels = "grimoire.diagnostics.mute_channels";
    public const string DiagnosticsLockChannels = "grimoire.diagnostics.lock_channels";
    public const string DiagnosticsAutomatic = "grimoire.diagnostics.automatic";
    public const string DiagnosticsByHand = "grimoire.diagnostics.by_hand";
    public const string DiagnosticsFixChannels = "grimoire.diagnostics.fix_channels";
    public const string DiagnosticsKind = "grimoire.diagnostics.kind";
    public const string DiagnosticsModule = "grimoire.diagnostics.module";
    public const string DiagnosticsLeftovers = "grimoire.diagnostics.leftovers";
    public const string DiagnosticsLookups = "grimoire.diagnostics.lookups";
    public const string DiagnosticsRecentIssues = "grimoire.diagnostics.recent_issues";
    public const string DiagnosticsIssuesCleared = "grimoire.diagnostics.issues_cleared";
    public const string GuildIssueStatus = "grimoire.guild_issues.status";
    public const string GuildIssueCheck = "grimoire.guild_issues.check";
    public const string DiagnosticsFixSteps = "grimoire.diagnostics.fix.steps";
    public const string DiagnosticsFixDone = "grimoire.diagnostics.fix.done";
    public const string DiagnosticsFixFailed = "grimoire.diagnostics.fix.failed";
    public const string DiagnosticsFixNotTried = "grimoire.diagnostics.fix.not_tried";
    public const string DiagnosticsFixBlocked = "grimoire.diagnostics.fix.blocked";
    public const string DiagnosticsFixStopped = "grimoire.diagnostics.fix.stopped";
    public const string DiagnosticsProblemsBefore = "grimoire.diagnostics.problems_before";
    public const string DiagnosticsProblemsAfter = "grimoire.diagnostics.problems_after";
    public const string DiagnosticsFixKind = "grimoire.diagnostics.fix.kind";
    public const string DiagnosticsFixOutcome = "grimoire.diagnostics.fix.outcome";
    public const string MutesCreateSaved = "grimoire.mutes.create.saved";
    public const string MutesViewListed = "grimoire.mutes.view.listed";
    public const string PurgeScanned = "grimoire.purge.scanned";
    public const string PurgeDeleted = "grimoire.purge.deleted";
    public const string PurgeStop = "grimoire.purge.stop";
    public const string ProgressStep = "grimoire.progress.step";
    public const string ProgressShown = "grimoire.progress.shown";
    public const string SettingsCleanupRemoved = "grimoire.settings.cleanup.removed";
    public const string SettingsCleanupSetting = "grimoire.settings.cleanup.setting";
    public const string SettingsCleanupTrigger = "grimoire.settings.cleanup.trigger";
    public const string SettingsScanOutcome = "grimoire.settings.scan.outcome";
    public const string StrandedExpired = "grimoire.moderation.stranded.expired";
    public const string SettingsScanMissing = "grimoire.settings.scan.missing";
    public const string SettingsScanLookups = "grimoire.settings.scan.lookups";
    public const string SettingsScanDeleted = "grimoire.settings.scan.deleted";
    public const string SettingsScanAnswer = "grimoire.settings.scan.answer";
    public const string SettingsScanTarget = "grimoire.settings.scan.target";
    public const string GuildIssueOutcome = "grimoire.guild_issues.outcome";
    public const string OutboxKind = "grimoire.outbox.kind";
    public const string OutboxPhase = "grimoire.outbox.phase";
    public const string OutboxFailure = "grimoire.outbox.failure";

    public const string RetryEvent = "retry";
    public const string GuildIssueEvent = "guild-issue";
    public const string ConflictEvent = "conflict";
    public const string FailSafeEvent = "fail-safe";
    public const string BanClaimedEvent = "grimoire.ban.claimed";
    public const string OutboxFailedEvent = "outbox.failed";
    public const string ProgressEvent = "progress";
    public const string StepFailedEvent = "step.failed";

    public const string CommandDuration = "grimoire.command.duration";
    public const string InteractionDuration = "grimoire.interaction.duration";
    public const string EventDuration = "grimoire.event.duration";
    public const string WorkerTickDuration = "grimoire.worker.tick.duration";
    public const string CallDuration = "grimoire.call.duration";
    public const string Retries = "grimoire.call.retries";
    public const string WorkerItemsCounter = "grimoire.worker.items";
    public const string GuildLogSkipped = "grimoire.guildlog.skipped";
    public const string GuildLogPosts = "grimoire.guildlog.posts";
    public const string GuildIssues = "grimoire.guild_issues";
    public const string GuildLogQueueDepth = "grimoire.guildlog.queue.depth";
    public const string PluralKitQueueDepth = "grimoire.pluralkit.queue.depth";
    public const string PluralKitQueueWait = "grimoire.pluralkit.queue.wait";
    public const string PluralKitQueueFull = "grimoire.pluralkit.queue.full";
    public const string Alerts = "grimoire.alerts";
    public const string GatewayDisconnected = "grimoire.gateway.disconnected";
    public const string SettingsStale = "grimoire.settings.stale";
    public const string ModerationActions = "grimoire.moderation.actions";
    public const string BansRecorded = "grimoire.moderation.bans.recorded";
    public const string MuteTransitions = "grimoire.moderation.mute.transitions";
    public const string MutesRestored = "grimoire.moderation.mute.restored";
    public const string LockTransitions = "grimoire.moderation.lock.transitions";
    public const string ThreadLockEnforced = "grimoire.moderation.thread_lock.enforced";
    public const string SpamCaught = "grimoire.moderation.spam.caught";
    public const string SpamTracked = "grimoire.spam.tracked";
    public const string DiagnosticsFindings = "grimoire.diagnostics.findings";
    public const string DiagnosticsFixWrites = "grimoire.moderation.diagnostics.fix.writes";
    public const string OutboxDue = "grimoire.outbox.due";
    public const string SettingsCleanup = "grimoire.settings.cleanup";
    public const string GuildIssuesRecorded = "grimoire.guild_issues.recorded";
    public const string GuildIssuesRechecked = "grimoire.guild_issues.rechecked";
    public const string SettingsScanExistence = "grimoire.settings.scan.existence";
    public const string StepFailures = "grimoire.event.step.failures";
    public const string AttributionFailures = "grimoire.message_log.attribution.failures";
    public const string UserProfileCache = "grimoire.user_log.cache";
    public const string RetentionRows = "grimoire.retention.rows";
    public const string XpGains = "grimoire.xp.gains";
    public const string XpRewardResults = "grimoire.xp.rewards.results";
    public const string XpCompacted = "grimoire.xp.compacted";
    public const string LeaderboardNames = "grimoire.xp.leaderboard.names";
    public const string XpAdjusted = "grimoire.xp.adjusted";
    public const string UsernameBackfill = "grimoire.user_log.username_backfill";
    public const string CustomCommandUses = "grimoire.custom_command.used";
    public const string CustomCommandSaves = "grimoire.custom_command.saved";
    public const string CustomCommandUsageCompacted = "grimoire.custom_command.usage.compacted";
    public const string SettingsRuleChanges = "grimoire.settings.rule_changes";
    public const string XpCooling = "grimoire.xp.cooling";
    public const string AlertPosts = "grimoire.alerts.posts";
    public const string GuildIssuePosts = "grimoire.guild_issues.posts";
    public const string GatewayGaps = "grimoire.gateway.gaps";
    public const string QuickRemovals = "grimoire.message_log.quick_removals";

    /// <summary>Duration buckets in seconds, 5 ms to 30 s.</summary>
    public static readonly double[] DurationBuckets = [0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2, 5, 10, 30];
}
