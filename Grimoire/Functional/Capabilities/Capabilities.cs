// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Data;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Data;
using Grimoire.Functional.Discord;
using Grimoire.Functional.PluralKit;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using Microsoft.Extensions.Logging;
using Unit = LanguageExt.Unit;

namespace Grimoire.Functional.Capabilities;

public interface ITimeIO
{
    IO<DateTimeOffset> UtcNow { get; }

    /// <summary>A monotonic timestamp, as <c>TimeProvider.GetTimestamp</c>. Durations use this, not <c>UtcNow</c>.</summary>
    IO<long> Timestamp { get; }

    IO<TimeSpan> ElapsedSince(long timestamp);
}

public interface ILogIO
{
    IO<Unit> Write(LogEntry entry);
}

/// <summary>A structured log line. <c>Template</c> is a message template, so Serilog keeps the properties.</summary>
public sealed record LogEntry(
    LogLevel Level,
    string Category,
    string Template,
    Seq<object?> Args,
    Option<Exception> Exception
);

/// <summary>Raises alerts: warnings are batched, urgent ones queued for the poster. Never fails or waits.</summary>
public interface IAlertIO
{
    IO<Unit> Send(Alert alert);
}

/// <summary>The guild log queue. Features post through <c>GuildLogs&lt;RT&gt;.Post</c>.</summary>
public interface IGuildLogIO
{
    /// <summary>
    ///     Whether a log of this type would be posted: its module is on and it has a channel. A cache hit. A failed
    ///     settings lookup counts as no.
    /// </summary>
    IO<bool> IsLogged(GuildId guild, GuildLogType type);

    IO<Unit> Enqueue(GuildLogMessage message);
}

/// <summary>Setup problems shown to the guild's moderators, once a day each (<c>ReportIssue&lt;RT&gt;</c>).</summary>
public interface IGuildIssueIO
{
    /// <summary>Starts the report and returns without waiting for it.</summary>
    IO<Unit> Report(GuildIssue issue);
}

/// <summary>
///     Discord through DSharpPlus. Takes ids and returns snapshots. Every exception becomes an error case in one place
///     (<c>DiscordErrors</c>): <c>NotFound</c> only when Discord says the thing doesn't exist. <c>Discord&lt;RT&gt;</c>
///     adds the retry for reads and idempotent calls; it is the API features use.
/// </summary>
public interface IDiscordIO
{
    /// <summary>The guilds in DSharpPlus's cache: none until the guild download. No request.</summary>
    IO<Seq<GuildId>> JoinedGuilds { get; }

    /// <summary>True once DSharpPlus has raised GuildDownloadCompleted in this process; never false again after.</summary>
    IO<bool> GuildsDownloaded { get; }

    /// <summary>The schedule <c>Discord&lt;RT&gt;</c> retries on. Live: <c>DiscordRetry.Reads</c>. Fake: no delay.</summary>
    Schedule ReadRetry { get; }

    IO<GuildSnapshot> GetGuild(GuildId guild);
    IO<ChannelSnapshot> GetChannel(ChannelId channel);
    IO<UserSnapshot> GetUser(UserId user);
    IO<MemberSnapshot> GetMember(GuildId guild, UserId user);

    /// <summary>The bot as a member of the guild, cache first. <c>NotFound</c> when the bot isn't in it.</summary>
    IO<MemberSnapshot> GetBotMember(GuildId guild);

    IO<RoleSnapshot> GetRole(GuildId guild, RoleId role);
    IO<MessageSnapshot> GetMessage(ChannelId channel, MessageId message);

    /// <summary>Creates a message. Never retried.</summary>
    IO<MessageId> SendMessage(ChannelId channel, DiscordMessageBuilder message);

    /// <summary>
    ///     Replaces a message's content and embeds. Idempotent, so it's retried. <c>NotFound</c> when the
    ///     message, or its channel, is gone.
    /// </summary>
    IO<Unit> EditMessage(ChannelId channel, MessageId message, DiscordMessageBuilder content);

    /// <summary>
    ///     Opens the user's DM channel and posts. Never retried. Closed DMs are <c>Forbidden</c> with no
    ///     <c>BotRefusal</c>.
    /// </summary>
    IO<Unit> SendDirectMessage(UserId user, DiscordMessageBuilder message);

    /// <summary>Idempotent, so it's retried. A message that's already gone counts as deleted.</summary>
    IO<Unit> DeleteMessage(ChannelId channel, MessageId message, string reason);

    /// <summary>
    ///     Up to <paramref name="limit" /> (1 to 100) of the channel's messages, newest first: those before
    ///     <paramref name="before" />, or the newest. One request.
    /// </summary>
    IO<Seq<MessageSnapshot>> GetMessages(ChannelId channel, Option<MessageId> before, int limit);

    /// <summary>
    ///     Deletes 2 to 100 messages of the channel in one request. Never retried. Discord refuses the whole request
    ///     when any of them is 14 days old or more.
    /// </summary>
    IO<Unit> BulkDelete(ChannelId channel, Seq<MessageId> messages, string reason);

    /// <summary>Gives a member a role. Idempotent: giving a role they hold changes nothing, so it's retried.</summary>
    IO<Unit> GrantRole(GuildId guild, UserId user, RoleId role, Option<string> reason);

    /// <summary>Takes a role off a member. Idempotent, so it's retried.</summary>
    IO<Unit> RevokeRole(GuildId guild, UserId user, RoleId role, Option<string> reason);

    /// <summary>
    ///     What <paramref name="user" /> may do in the channel, overwrites included. A thread answers for its parent,
    ///     as Discord does. The one place Grimoire asks for a channel's permissions.
    /// </summary>
    IO<DiscordPermissions> PermissionsIn(GuildId guild, ChannelId channel, UserId user);

    /// <summary>The channel's permission overwrites, as DSharpPlus holds them. None for a thread.</summary>
    IO<Seq<OverwriteSnapshot>> GetOverwrites(ChannelId channel);

    /// <summary>
    ///     Sets the target's overwrite on the channel to exactly <paramref name="overwrite" />. Idempotent: the value is
    ///     computed before the call, so a retry sends the same one. <c>NotFound</c> when the channel is gone;
    ///     <c>Forbidden</c> when Discord refuses it.
    /// </summary>
    IO<Unit> SetOverwrite(
        GuildId guild,
        ChannelId channel,
        OverwriteTarget target,
        Overwrite overwrite,
        string reason
    );

    /// <summary>Creates a role, as Discord answered it. Not idempotent: a second call makes a second role.</summary>
    IO<RoleSnapshot> CreateRole(
        GuildId guild,
        string name,
        DiscordPermissions permissions,
        string reason
    );

    /// <summary>Removes one user's reaction. Idempotent: an already removed reaction counts as removed.</summary>
    IO<Unit> DeleteReaction(
        ChannelId channel,
        MessageId message,
        ReactionEmoji emoji,
        UserId user,
        string reason
    );

    /// <summary>Adds the bot's reaction of a standard emoji. Idempotent: reacting twice leaves one reaction.</summary>
    IO<Unit> AddReaction(ChannelId channel, MessageId message, string emoji);

    /// <summary>
    ///     Every role and channel of the guild with their overwrites, and the bot as a member. DSharpPlus answers from
    ///     its cache, and asks Discord for what it doesn't hold. <c>NotFound</c> for a guild the bot isn't in.
    /// </summary>
    IO<GuildLayout> GetLayout(GuildId guild);

    /// <summary>
    ///     Whether the channel or role exists, through DSharpPlus's lookups (its cache, then Discord). Every answer
    ///     Discord gives about the target is a <see cref="TargetExistence" />; only an outage or a defect fails.
    /// </summary>
    IO<TargetExistence> Existence(GuildId guild, SettingTarget target);

    /// <summary>
    ///     Whether Discord says now that the bot is in the server, never answered from the cache: true on success, false
    ///     when Discord says the server is unknown or out of reach. Only an outage or a defect fails.
    /// </summary>
    IO<bool> ConfirmJoined(GuildId guild);

    /// <summary>
    ///     Bans the user, deleting none of their messages. Never retried. Works for a user who isn't a member.
    /// </summary>
    IO<Unit> Ban(GuildId guild, UserId user, Option<string> reason);

    /// <summary>Lifts a ban. <c>NotFound</c> when the user isn't banned. Never retried.</summary>
    IO<Unit> Unban(GuildId guild, UserId user);

    /// <summary>Removes the member from the server. Never retried.</summary>
    IO<Unit> Kick(GuildId guild, UserId user, Option<string> reason);

    /// <summary>The user's ban, with its reason. <c>NotFound</c> when they aren't banned.</summary>
    IO<BanSnapshot> GetBan(GuildId guild, UserId user);

    /// <summary>
    ///     The newest audit log entry of <paramref name="action" /> from the last 1.5 seconds, when it's about
    ///     <paramref name="target" />; None otherwise.
    /// </summary>
    IO<Option<AuditLogSnapshot>> FindAuditLogEntry(
        GuildId guild,
        AuditLogAction action,
        UserId target
    );

    /// <summary>The newest ten delete entries of <paramref name="kind" />, newest first.</summary>
    IO<Seq<DeleteAuditEntry>> RecentDeletes(GuildId guild, DeleteAuditKind kind);

    /// <summary>
    ///     The guild's invites and whether it has a vanity URL. <c>Forbidden</c>, with no invite request, when the bot
    ///     lacks Manage Server; <c>NotFound</c> when the bot isn't in the guild.
    /// </summary>
    IO<InviteListing> GetInvites(GuildId guild);

    /// <summary>Sets the bot's "Watching …" activity on every shard. Idempotent.</summary>
    IO<Unit> ShowStatus(string watching);
}

/// <summary>
///     PluralKit's message lookup. Every answer becomes a value in one place (<c>PluralKitErrors</c>):
///     <c>None</c> for a message PluralKit doesn't know (404/20006), <c>Unavailable</c> for anything that went wrong.
///     <c>PluralKit&lt;RT&gt;</c> adds the 60-second window, the retry and the cap; it is the API features use.
/// </summary>
public interface IPluralKitIO
{
    /// <summary>False when PluralKit isn't configured. <see cref="GetMessage" /> is then never called.</summary>
    bool IsEnabled { get; }

    /// <summary>The schedule <c>PluralKit&lt;RT&gt;</c> retries on. Live: <c>PluralKitRetry.Reads</c>. Fake: no delay.</summary>
    Schedule ReadRetry { get; }

    /// <summary>The longest a whole lookup may take, queue and retries included. Live: <c>PluralKitRetry.Cap</c>.</summary>
    TimeSpan Cap { get; }

    /// <summary>
    ///     The message as PluralKit knows it, by the proxy's id or the original's. Waits for a token from the rate
    ///     limiter's bucket first, or fails at once when its queue is full.
    /// </summary>
    IO<Option<PluralKitMessage>> GetMessage(MessageId message);
}

/// <summary>
///     Spans, span events and counters; a span and its duration metric share the outcome. The live implementation is
///     the only code that touches <c>ActivitySource</c> and <c>Meter</c>. Features use it through
///     <c>Telemetry&lt;RT&gt;</c>, and get their spans from <c>Db</c>, <c>Discord</c> and <c>PluralKit</c> without
///     asking.
/// </summary>
public interface ITelemetryIO
{
    /// <summary>
    ///     The id a user quotes from the generic error reply: the current trace id (32 hex characters), or 10 random
    ///     hex characters when no span is recording.
    /// </summary>
    IO<string> ErrorId { get; }

    /// <summary>
    ///     Runs <paramref name="body" /> inside a span. The span is current for everything the body awaits, so
    ///     Npgsql's and HttpClient's spans nest under it. When it ends, the span gets the result's outcome, tags and
    ///     status, and the operation's metric is recorded. The result passes through unchanged.
    ///     <paramref name="ended" /> describes a success; a failure is described by <c>SpanResult.OfError</c>.
    /// </summary>
    IO<A> Span<A>(Operation operation, IO<A> body, Func<A, SpanEnd> ended);

    /// <summary>An event on the current span ("retry", "guild-issue"). Does nothing when no span is recording.</summary>
    IO<Unit> Event(string name, Tags tags);

    /// <summary>Tags on the current span, for what is known only at the end (a tick's item count).</summary>
    IO<Unit> Tag(Tags tags);

    IO<Unit> Count(Counter counter, Tags tags);

    /// <summary>Adds <paramref name="amount" /> to the counter at once, such as the rows one statement deleted.</summary>
    IO<Unit> Add(Counter counter, long amount, Tags tags);
}

/// <summary>
///     The reply side of one command invocation. Only <c>CommandRuntime</c> has one: an event handler or a worker
///     that tries to reply doesn't compile.
/// </summary>
public interface ICommandIO
{
    /// <summary>When progress was last shown, as an <c>ITimeIO.Timestamp</c>; None before the first.</summary>
    IO<Option<long>> LastProgress { get; }

    /// <summary>
    ///     Slash: defer, ephemeral for <see cref="Delivery.Ephemeral" />. Text, public: start the response. Text,
    ///     <see cref="Delivery.DirectMessage" />: open the invoker's DM channel, failing with <c>Forbidden</c> when
    ///     their DMs are closed. The delivery is kept for <see cref="Progress" />.
    /// </summary>
    IO<Unit> Defer(Delivery delivery);

    /// <summary>
    ///     Edits the deferred response (or posts in the DM), with <paramref name="file" /> if there is one, then sends
    ///     each follow-up the same way, without the file.
    /// </summary>
    IO<Unit> Reply(
        Delivery delivery,
        DiscordEmbed embed,
        Seq<DiscordEmbed> followUps,
        Option<ReplyFile> file
    );

    /// <summary>As <see cref="Reply" />, with a whole message of the command's own instead of an embed.</summary>
    IO<Unit> ReplyMessage(Delivery delivery, ReplyMessage message);

    /// <summary>
    ///     Replaces what the invoker sees with <paramref name="embed" /> while the command works: edits the deferred
    ///     slash response, or the text reply, sending it the first time. Nothing for a DM delivery or before the
    ///     defer. Never retried. <paramref name="at" />, a <c>ITimeIO.Timestamp</c>, becomes
    ///     <see cref="LastProgress" />, whether or not the edit goes through.
    /// </summary>
    IO<Unit> Progress(DiscordEmbed embed, long at);

    /// <summary>
    ///     A refusal or the generic error. Slash, not yet acknowledged: an ephemeral initial response. Slash, deferred:
    ///     deletes the deferred response and follows up ephemerally. Text: a public reply, or a DM for
    ///     <see cref="Delivery.DirectMessage" />.
    /// </summary>
    IO<Unit> Refuse(Delivery delivery, DiscordEmbed embed);

    /// <summary>Reacts to the invoking text message. Used for 🔒 when a private command is run as text.</summary>
    IO<Unit> React(string emoji);

    /// <summary>
    ///     A slash command's first response, with no defer: a modal, or an ephemeral message with components. Never
    ///     retried.
    /// </summary>
    IO<Unit> Open(Opening opening);
}

/// <summary>How a command's replies go out. Decided once per run, before validation.</summary>
public enum Delivery
{
    Public,
    Ephemeral,
    DirectMessage,
}

/// <summary>
///     The answer capability for one button, menu or modal submit. Nothing it sends is retried: each is the
///     interaction's first response or a follow-up.
/// </summary>
public interface IInteractionIO
{
    /// <summary>
    ///     The first response: a modal, or the message the component sits on, redrawn. A modal submitted from a slash
    ///     command has no message to redraw: its answer is a new ephemeral message instead.
    /// </summary>
    IO<Unit> Answer(Answer answer);

    /// <summary>A refusal or the generic error, ephemeral: the first response if none was sent, else a follow-up.</summary>
    IO<Unit> Refuse(DiscordEmbed embed);
}

/// <summary>
///     Postgres through Dapper. Each call opens a pooled connection and closes it when done. Exceptions
///     become <c>Unavailable</c>, <c>Errors.Cancelled</c> or a defect in one place (<c>DatabaseErrors</c>).
///     <c>Db&lt;RT&gt;</c> adds the read retry; it is the API features use.
/// </summary>
public interface IDatabaseIO
{
    /// <summary>The schedule <c>Db&lt;RT&gt;</c> retries reads on. Live: <c>DatabaseRetry.Reads</c>.</summary>
    Schedule ReadRetry { get; }

    IO<Seq<A>> Query<A>(Sql sql);

    /// <summary>The first row, or <c>None</c>; works for value types too. Give the statement a <c>LIMIT 1</c>.</summary>
    IO<Option<A>> QueryOptional<A>(Sql sql);

    /// <summary>
    ///     Exactly one row. Zero or several rows is a defect: use <see cref="QueryOptional{A}" /> when absence is
    ///     possible.
    /// </summary>
    IO<A> QuerySingle<A>(Sql sql);

    /// <summary>The number of rows affected.</summary>
    IO<int> Execute(Sql sql);

    /// <summary>
    ///     Runs the body in one transaction on one connection: commits when it succeeds, rolls back when it fails.
    ///     The body is <c>IO</c>: only SQL and pure code run inside. The session can't start another, so transactions
    ///     don't nest. Never retried.
    /// </summary>
    IO<A> Transaction<A>(
        Func<IDatabaseSession, IO<A>> body,
        IsolationLevel isolation = IsolationLevel.ReadCommitted
    )
        where A : notnull;

    /// <summary>
    ///     Streams the rows through a pure fold, holding the connection only while it runs. Never retried; a failure
    ///     part way drops the partial state. Work that calls Discord per row reads bounded pages with
    ///     <see cref="Query{A}" />: no reader stays open across a Discord call.
    /// </summary>
    IO<S> Fold<A, S>(Sql sql, S seed, Func<S, A, S> step);
}

/// <summary>The statements of one open transaction. No retries, no nesting.</summary>
public interface IDatabaseSession
{
    IO<Seq<A>> Query<A>(Sql sql);
    IO<Option<A>> QueryOptional<A>(Sql sql);
    IO<A> QuerySingle<A>(Sql sql);
    IO<int> Execute(Sql sql);
}

/// <summary>
///     Guild settings documents, cached. <c>Settings&lt;RT&gt;</c> is the API features use; the live implementation is
///     <c>LiveSettingsIO</c>.
/// </summary>
public interface ISettingsIO
{
    /// <summary>The latest version, or <c>T.Empty</c> when the guild has none. Cached for an hour.</summary>
    IO<T> Read<T>(GuildId guild)
        where T : class, ISettingsDocument<T>;

    /// <summary>
    ///     Applies <paramref name="change" /> to the latest version and stores the result as the next version, by
    ///     <paramref name="by" /> at <paramref name="at" />. Re-reads and re-applies after a lost race, up to three
    ///     times. Leaves the cache holding the latest version on every path that doesn't fail.
    /// </summary>
    IO<Write<R>> Update<T, R>(
        GuildId guild,
        ModeratorId by,
        DateTimeOffset at,
        Func<T, Fin<(T Document, R Result)>> change
    )
        where T : class, ISettingsDocument<T>;

    /// <summary>The newest <paramref name="limit" /> versions, newest first, and how many there are. Not cached.</summary>
    IO<SettingsHistory<T>> History<T>(GuildId guild, int limit)
        where T : class, ISettingsDocument<T>;
}
