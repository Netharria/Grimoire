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
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Data;
using Grimoire.Functional.Discord;
using Grimoire.Functional.PluralKit;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Microsoft.Extensions.Logging;
using Unit = LanguageExt.Unit;

namespace Grimoire.Functional.Effects;

public static class Alerts<RT>
    where RT : Has<Eff<RT>, IAlertIO>
{
    public static Eff<RT, Unit> Send(Alert alert) =>
        Has<Eff<RT>, RT, IAlertIO>.ask.As().Bind(alerts => alerts.Send(alert));
}

public static class GuildLogs<RT>
    where RT : Has<Eff<RT>, IGuildLogIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>
    ///     Runs <paramref name="build" /> only when someone will see the log, then queues it. The only way ported code
    ///     posts a log. A failing build fails the post with its case; the caller decides what that means.
    /// </summary>
    public static Eff<RT, Unit> Post(
        GuildId guild,
        GuildLogType type,
        Eff<RT, GuildLogMessage> build
    ) => PostEach(guild, type, build.Map(message => Seq(message)));

    /// <summary>
    ///     <see cref="Post(GuildId, GuildLogType, Eff{RT, GuildLogMessage})" /> for a log of several messages, queued in
    ///     order; none when the build gives none.
    /// </summary>
    public static Eff<RT, Unit> PostEach(
        GuildId guild,
        GuildLogType type,
        Eff<RT, Seq<GuildLogMessage>> build
    ) =>
        from logged in Trait.Bind(log => log.IsLogged(guild, type))
        from _ in EnqueueOrSkip(logged, type, build)
        select unit;

    private static Eff<RT, IGuildLogIO> Trait => Has<Eff<RT>, RT, IGuildLogIO>.ask.As();

    /// <summary>The log, built and queued, when someone will see it; otherwise only the skip is counted.</summary>
    private static Eff<RT, Unit> EnqueueOrSkip(
        bool logged,
        GuildLogType type,
        Eff<RT, Seq<GuildLogMessage>> build
    ) =>
        logged
            ? build.Bind(Enqueue)
            : Telemetry<RT>.Count(
                Counter.GuildLogSkipped,
                Tags.Of((TelemetryNames.GuildLogType, type.ToString()))
            );

    private static Eff<RT, Unit> Enqueue(Seq<GuildLogMessage> messages) =>
        messages.Fold(Eff<RT, Unit>.Pure(unit), (queued, message) =>
            queued.Bind(_ => Trait.Bind(log => log.Enqueue(message)))
        );

    /// <summary>A message that's already built.</summary>
    public static Eff<RT, Unit> Post(GuildLogMessage message) =>
        Post(message.Guild, message.Type, Eff<RT, GuildLogMessage>.Pure(message));
}

/// <summary>
///     Spans and counters. A boundary opens its root span here; every database, Discord and PluralKit call already
///     has a span of its own.
/// </summary>
public static class Telemetry<RT>
    where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>The id the generic reply quotes: the current trace id.</summary>
    public static Eff<RT, string> ErrorId => Trait.Bind(telemetry => telemetry.ErrorId);

    private static Eff<RT, ITelemetryIO> Trait => Has<Eff<RT>, RT, ITelemetryIO>.ask.As();

    /// <summary>A boundary's root span. The boundary never fails: its outcome decides the span's status.</summary>
    public static Eff<RT, CommandOutcome> Root(
        Operation operation,
        Eff<RT, CommandOutcome> boundary
    ) => Span(operation, boundary, SpanResult.Of);

    /// <summary>
    ///     Runs the whole effect, with its runtime, inside a span, so every call it makes nests under the span.
    ///     <paramref name="outcomeOf" /> labels a success; by default, "Success".
    /// </summary>
    public static Eff<RT, A> Span<A>(
        Operation operation,
        Eff<RT, A> body,
        Func<A, string>? outcomeOf = null
    )
        where A : notnull =>
        Span(
            operation,
            body,
            outcomeOf is null
                ? _ => SpanResult.Succeeded()
                : value => SpanResult.Succeeded(outcomeOf(value))
        );

    /// <summary>A span whose success is described by the value: a worker tick that kept its own failure.</summary>
    public static Eff<RT, A> Span<A>(Operation operation, Eff<RT, A> body, Func<A, SpanEnd> ended)
        where A : notnull =>
        Trait.Bind(telemetry => body.MapIO(io => telemetry.Span(operation, io, ended)).As());

    public static Eff<RT, Unit> Event(string name, Tags tags) =>
        Trait.Bind(telemetry => telemetry.Event(name, tags));

    /// <summary>Tags on the current span, for what's known only at the end.</summary>
    public static Eff<RT, Unit> Tag(Tags tags) => Trait.Bind(telemetry => telemetry.Tag(tags));

    public static Eff<RT, Unit> Count(Counter counter, Tags tags) =>
        Trait.Bind(telemetry => telemetry.Count(counter, tags));

    /// <summary>Adds <paramref name="amount" /> to the counter at once.</summary>
    public static Eff<RT, Unit> Add(Counter counter, long amount, Tags tags) =>
        Trait.Bind(telemetry => telemetry.Add(counter, amount, tags));
}

public static class GuildIssues<RT>
    where RT : Has<Eff<RT>, IGuildIssueIO>
{
    public static Eff<RT, Unit> Report(GuildIssue issue) =>
        Has<Eff<RT>, RT, IGuildIssueIO>.ask.As().Bind(issues => issues.Report(issue));
}

/// <summary>
///     Discord calls. Lookups and idempotent calls are retried while the failure is transient; calls that create
///     something never are. The choice is made here, per call.
/// </summary>
public static class Discord<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>The guilds the bot is in, from the cache. No span: it makes no request.</summary>
    public static Eff<RT, Seq<GuildId>> JoinedGuilds =>
        Trait.Bind(discord => discord.JoinedGuilds.As());

    private static Eff<RT, IDiscordIO> Trait => Has<Eff<RT>, RT, IDiscordIO>.ask.As();
    private static Eff<RT, ITelemetryIO> TelemetryTrait => Has<Eff<RT>, RT, ITelemetryIO>.ask.As();

    /// <summary>Whether the startup guild download has finished. No span: it makes no request.</summary>
    public static Eff<RT, bool> GuildsDownloaded =>
        Trait.Bind(discord => discord.GuildsDownloaded.As());

    public static Eff<RT, GuildSnapshot> GetGuild(GuildId guild) =>
        Retried(Operation.Discord("Discord.GetGuild", guild), discord => discord.GetGuild(guild));

    private static Eff<RT, A> Retried<A>(Operation operation, Func<IDiscordIO, IO<A>> call) =>
        from discord in Trait
        from telemetry in TelemetryTrait
        from result in Observed.Retried(
            telemetry,
            operation,
            call(discord),
            discord.ReadRetry,
            DiscordErrors.IsTransient
        )
        select result;

    public static Eff<RT, ChannelSnapshot> GetChannel(ChannelId channel) =>
        Retried(Operation.Discord("Discord.GetChannel"), discord => discord.GetChannel(channel));

    public static Eff<RT, UserSnapshot> GetUser(UserId user) =>
        Retried(Operation.Discord("Discord.GetUser"), discord => discord.GetUser(user));

    /// <summary>The bot as a member of the guild, cache first.</summary>
    public static Eff<RT, MemberSnapshot> GetBotMember(GuildId guild) =>
        Retried(Operation.Discord("Discord.GetBotMember", guild), discord =>
            discord.GetBotMember(guild)
        );

    /// <summary>The member, or None when they aren't in the server: <see cref="GetMember" /> through <c>Effect.OrNone</c>.</summary>
    public static Eff<RT, Option<MemberSnapshot>> FindMember(GuildId guild, UserId user) =>
        Effect.OrNone(GetMember(guild, user));

    /// <summary><c>NotFound</c> when the member left: only that means "gone".</summary>
    public static Eff<RT, MemberSnapshot> GetMember(GuildId guild, UserId user) =>
        Retried(Operation.Discord("Discord.GetMember", guild), discord =>
            discord.GetMember(guild, user)
        );

    public static Eff<RT, RoleSnapshot> GetRole(GuildId guild, RoleId role) =>
        Retried(Operation.Discord("Discord.GetRole", guild), discord =>
            discord.GetRole(guild, role)
        );

    public static Eff<RT, MessageSnapshot> GetMessage(ChannelId channel, MessageId message) =>
        Retried(Operation.Discord("Discord.GetMessage"), discord =>
            discord.GetMessage(channel, message)
        );

    /// <summary>Never retried.</summary>
    public static Eff<RT, MessageId> SendMessage(
        ChannelId channel,
        DiscordMessageBuilder message
    ) =>
        Once(Operation.Discord("Discord.SendMessage"), discord =>
            discord.SendMessage(channel, message)
        );

    private static Eff<RT, A> Once<A>(Operation operation, Func<IDiscordIO, IO<A>> call) =>
        from discord in Trait
        from telemetry in TelemetryTrait
        from result in Observed.Call(telemetry, operation, call(discord))
        select result;

    /// <summary>Retried: an edit sets the whole content, so a retry sends the same and changes nothing.</summary>
    public static Eff<RT, Unit> EditMessage(
        ChannelId channel,
        MessageId message,
        DiscordMessageBuilder content
    ) =>
        Retried(Operation.Discord("Discord.EditMessage"), discord =>
            discord.EditMessage(channel, message, content)
        );

    /// <summary>Never retried.</summary>
    public static Eff<RT, Unit> SendDirectMessage(UserId user, DiscordMessageBuilder message) =>
        Once(Operation.Discord("Discord.SendDirectMessage"), discord =>
            discord.SendDirectMessage(user, message)
        );

    /// <summary>Retried: a retry after a delete that went through finds the message gone, which counts as done.</summary>
    public static Eff<RT, Unit> DeleteMessage(
        ChannelId channel,
        MessageId message,
        string reason
    ) =>
        Retried(Operation.Discord("Discord.DeleteMessage"), discord =>
            discord.DeleteMessage(channel, message, reason)
        );

    /// <summary>A page of the channel's messages, newest first. A read, so retried.</summary>
    public static Eff<RT, Seq<MessageSnapshot>> GetMessages(
        GuildId guild,
        ChannelId channel,
        Option<MessageId> before,
        int limit
    ) =>
        Retried(Operation.Discord("Discord.GetMessages", guild), discord =>
            discord.GetMessages(channel, before, limit)
        );

    /// <summary>Never retried.</summary>
    public static Eff<RT, Unit> BulkDelete(
        GuildId guild,
        ChannelId channel,
        Seq<MessageId> messages,
        string reason
    ) =>
        Once(Operation.Discord("Discord.BulkDelete", guild), discord =>
            discord.BulkDelete(channel, messages, reason)
        );

    /// <summary>Never retried, though Discord treats it as idempotent.</summary>
    public static Eff<RT, Unit> Ban(GuildId guild, UserId user, Option<string> reason) =>
        Once(Operation.Discord("Discord.Ban", guild), discord => discord.Ban(guild, user, reason));

    /// <summary>Never retried.</summary>
    public static Eff<RT, Unit> Unban(GuildId guild, UserId user) =>
        Once(Operation.Discord("Discord.Unban", guild), discord => discord.Unban(guild, user));

    /// <summary>Never retried.</summary>
    public static Eff<RT, Unit> Kick(GuildId guild, UserId user, Option<string> reason) =>
        Once(Operation.Discord("Discord.Kick", guild), discord =>
            discord.Kick(guild, user, reason)
        );

    /// <summary>Retried: giving a role twice is a no-op.</summary>
    public static Eff<RT, Unit> GrantRole(
        GuildId guild,
        UserId user,
        RoleId role,
        Option<string> reason
    ) =>
        Retried(Operation.Discord("Discord.GrantRole", guild), discord =>
            discord.GrantRole(guild, user, role, reason)
        );

    /// <summary>Retried, as <see cref="GrantRole" />.</summary>
    public static Eff<RT, Unit> RevokeRole(
        GuildId guild,
        UserId user,
        RoleId role,
        Option<string> reason
    ) =>
        Retried(Operation.Discord("Discord.RevokeRole", guild), discord =>
            discord.RevokeRole(guild, user, role, reason)
        );

    /// <summary>A read, so retried.</summary>
    public static Eff<RT, DiscordPermissions> PermissionsIn(
        GuildId guild,
        ChannelId channel,
        UserId user
    ) =>
        Retried(Operation.Discord("Discord.PermissionsIn", guild), discord =>
            discord.PermissionsIn(guild, channel, user)
        );

    public static Eff<RT, Seq<OverwriteSnapshot>> GetOverwrites(GuildId guild, ChannelId channel) =>
        Retried(Operation.Discord("Discord.GetOverwrites", guild), discord =>
            discord.GetOverwrites(channel)
        );

    /// <summary>@everyone's overwrite (the role whose id is the guild's), through <see cref="SetOverwrite" />.</summary>
    public static Eff<RT, Unit> SetEveryoneOverwrite(
        GuildId guild,
        ChannelId channel,
        Overwrite overwrite,
        string reason
    ) =>
        SetOverwrite(
            guild,
            channel,
            new OverwriteTarget.Role(new RoleId(guild.Value)),
            overwrite,
            reason
        );

    /// <summary>
    ///     Retried: the value is computed before the call, so a retry sends the same one and changes nothing.
    /// </summary>
    public static Eff<RT, Unit> SetOverwrite(
        GuildId guild,
        ChannelId channel,
        OverwriteTarget target,
        Overwrite overwrite,
        string reason
    ) =>
        Retried(Operation.Discord("Discord.SetOverwrite", guild), discord =>
            discord.SetOverwrite(guild, channel, target, overwrite, reason)
        );

    /// <summary>Never retried: a retry after a lost answer would make a second role.</summary>
    public static Eff<RT, RoleSnapshot> CreateRole(
        GuildId guild,
        string name,
        DiscordPermissions permissions,
        string reason
    ) =>
        Once(Operation.Discord("Discord.CreateRole", guild), discord =>
            discord.CreateRole(guild, name, permissions, reason)
        );

    /// <summary>Retried: reacting twice leaves one reaction.</summary>
    public static Eff<RT, Unit> AddReaction(
        GuildId guild,
        ChannelId channel,
        MessageId message,
        string emoji
    ) =>
        Retried(Operation.Discord("Discord.AddReaction", guild), discord =>
            discord.AddReaction(channel, message, emoji)
        );

    /// <summary>Retried: removing a reaction twice changes nothing.</summary>
    public static Eff<RT, Unit> DeleteReaction(
        GuildId guild,
        ChannelId channel,
        MessageId message,
        ReactionEmoji emoji,
        UserId user,
        string reason
    ) =>
        Retried(Operation.Discord("Discord.DeleteReaction", guild), discord =>
            discord.DeleteReaction(channel, message, emoji, user, reason)
        );

    /// <summary>
    ///     The guild's roles, channels and overwrites, and the bot: the one read of a whole guild. A read, so retried.
    /// </summary>
    public static Eff<RT, GuildLayout> GetLayout(GuildId guild) =>
        Retried(Operation.Discord("Discord.GetLayout", guild), discord => discord.GetLayout(guild));

    /// <summary>
    ///     Whether a channel or role a setting names still exists. A read, so retried; only Discord's Unknown Channel
    ///     or Unknown Role is <c>Deleted</c>.
    /// </summary>
    public static Eff<RT, TargetExistence> Existence(GuildId guild, SettingTarget target) =>
        Retried(Operation.Discord("Discord.Existence", guild), discord =>
            discord.Existence(guild, target)
        );

    /// <summary>Whether Discord says now, past the cache, that the bot is in the server. A read, so retried.</summary>
    public static Eff<RT, bool> ConfirmJoined(GuildId guild) =>
        Retried(Operation.Discord("Discord.ConfirmJoined", guild), discord =>
            discord.ConfirmJoined(guild)
        );

    public static Eff<RT, BanSnapshot> GetBan(GuildId guild, UserId user) =>
        Retried(Operation.Discord("Discord.GetBan", guild), discord => discord.GetBan(guild, user));

    public static Eff<RT, Option<AuditLogSnapshot>> FindAuditLogEntry(
        GuildId guild,
        AuditLogAction action,
        UserId target
    ) =>
        Retried(Operation.Discord("Discord.FindAuditLogEntry", guild), discord =>
            discord.FindAuditLogEntry(guild, action, target)
        );

    /// <summary>The newest ten delete entries of the kind. A retried read.</summary>
    public static Eff<RT, Seq<DeleteAuditEntry>> RecentDeletes(
        GuildId guild,
        DeleteAuditKind kind
    ) =>
        Retried(Operation.Discord("Discord.RecentDeletes", guild), discord =>
            discord.RecentDeletes(guild, kind)
        );

    /// <summary>The guild's invites and whether it has a vanity URL. A read, so retried.</summary>
    public static Eff<RT, InviteListing> GetInvites(GuildId guild) =>
        Retried(Operation.Discord("Discord.GetInvites", guild), discord =>
            discord.GetInvites(guild)
        );

    /// <summary>Retried: setting the same activity twice changes nothing.</summary>
    public static Eff<RT, Unit> ShowStatus(string watching) =>
        Retried(Operation.Discord("Discord.ShowStatus"), discord => discord.ShowStatus(watching));
}

/// <summary>Small combinators the language-ext prelude doesn't have in this shape.</summary>
public static class Effect
{
    /// <summary>
    ///     Runs <paramref name="effect" /> only when <paramref name="condition" /> holds. Use it for a query step in
    ///     place of <c>condition ? effect : Done()</c>. The effect is built either way; an <c>Eff</c> does no work
    ///     until it runs.
    /// </summary>
    public static Eff<RT, Unit> When<RT>(bool condition, Eff<RT, Unit> effect) =>
        condition ? effect : Done<RT>();

    /// <summary>An effect that does nothing, for the branch that has no work.</summary>
    public static Eff<RT, Unit> Done<RT>() => Eff<RT, Unit>.Pure(unit);

    /// <summary>
    ///     Runs <paramref name="effect" /> only when <paramref name="condition" /> doesn't hold. See
    ///     <see cref="When{RT}" />.
    /// </summary>
    public static Eff<RT, Unit> Unless<RT>(bool condition, Eff<RT, Unit> effect) =>
        condition ? Done<RT>() : effect;

    /// <summary>Runs <paramref name="effect" /> on the value if there is one; otherwise does nothing.</summary>
    public static Eff<RT, Unit> ForSome<RT, A>(Option<A> option, Func<A, Eff<RT, Unit>> effect) =>
        option.Match(effect, Done<RT>);

    /// <summary>Lifts a validation into an effect: valid continues, invalid fails with every collected error.</summary>
    public static Eff<RT, A> Validated<RT, A>(Validation<Error, A> validation) =>
        validation.Match(Succ: Eff<RT, A>.Pure, Fail: Eff<RT, A>.Fail);

    /// <summary>
    ///     A lookup whose <c>NotFound</c> means "isn't there": None instead of a failure. Every other failure, an outage
    ///     included, still fails.
    /// </summary>
    public static Eff<RT, Option<A>> OrNone<RT, A>(Eff<RT, A> lookup) =>
        lookup
            .Match(
                value => Fin.Succ(Some(value)),
                error => error is NotFound ? Fin.Succ(Option<A>.None) : Fin.Fail<Option<A>>(error)
            )
            .Bind(result => result.Match(Eff<RT, Option<A>>.Pure, Eff<RT, Option<A>>.Fail));

    /// <summary>
    ///     Runs <paramref name="effect" /> on each item, <paramref name="width" /> at a time, and returns the results in
    ///     the items' order. A failure fails the whole with the first failed item's error, after its group finishes.
    /// </summary>
    public static Eff<RT, Seq<B>> InGroups<RT, A, B>(
        Seq<A> items,
        int width,
        Func<A, Eff<RT, B>> effect
    )
        where RT : notnull =>
        toSeq(items.Chunk(width))
            .TraverseM(group => toSeq(group).Traverse(effect).As())
            .As()
            .Map(groups => groups.Bind(results => results));

    /// <summary>
    ///     Turns an absent value into an error case. Bind an <c>Option</c> through this, never directly in a
    ///     <c>from</c> clause, where language-ext fails with its own <c>Errors.None</c>, a defect.
    /// </summary>
    public static Eff<RT, A> Require<RT, A>(Option<A> option, Error whenNone) =>
        option.Match(Eff<RT, A>.Pure, () => Eff<RT, A>.Fail(whenNone));
}

/// <summary>
///     PluralKit's message lookup. Asks only when PluralKit is on and the message is under 60 s old; retries transient
///     failures, each attempt waiting its turn in the rate limiter; and gives up past the cap.
/// </summary>
public static class PluralKit<RT>
    where RT : Has<Eff<RT>, IPluralKitIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>What PluralKit says about a message that was just deleted. Fails with <c>Unavailable</c> or a defect.</summary>
    public static Eff<RT, ProxyLookup> Lookup(MessageId deleted, DateTimeOffset createdAt) =>
        from pluralKit in Trait
        from now in Clock<RT>.UtcNow
        from result in AskIfDue(pluralKit, deleted, createdAt, now)
        select result;

    private static Eff<RT, IPluralKitIO> Trait => Has<Eff<RT>, RT, IPluralKitIO>.ask.As();
    private static Eff<RT, ITelemetryIO> TelemetryTrait => Has<Eff<RT>, RT, ITelemetryIO>.ask.As();

    /// <summary>Asks only when PluralKit is on and the message is young enough to be a proxy's original.</summary>
    private static Eff<RT, ProxyLookup> AskIfDue(
        IPluralKitIO pluralKit,
        MessageId deleted,
        DateTimeOffset createdAt,
        DateTimeOffset now
    ) =>
        pluralKit.IsEnabled && PluralKitWindow.ShouldAsk(createdAt, now)
            ? Telemetry<RT>.Span(Operation.PluralKit(), Ask(pluralKit, deleted), lookup =>
                lookup.GetType().Name
            )
            : Eff<RT, ProxyLookup>.Pure(new ProxyLookup.NotAsked());

    /// <summary>
    ///     The retried lookup under the cap. Past the cap it fails as <c>TooSlow</c>; a cancellation by the run's own
    ///     token stays a cancellation.
    /// </summary>
    private static Eff<RT, ProxyLookup> Ask(IPluralKitIO pluralKit, MessageId deleted) =>
        TelemetryTrait.Bind(telemetry =>
            Eff<RT, Option<PluralKitMessage>>
                .LiftIO(
                    Observed
                        .Retrying(
                            telemetry,
                            Operation.PluralKit(),
                            pluralKit.GetMessage(deleted),
                            pluralKit.ReadRetry,
                            PluralKitErrors.IsTransient
                        )
                        .Timeout(pluralKit.Cap)
                        .Catch(
                            error => error.Is(Errors.TimedOut) || error.Is(Errors.Cancelled),
                            error =>
                                IO.lift(env => env.Token.IsCancellationRequested)
                                    .Bind(shuttingDown =>
                                        shuttingDown
                                            ? IO.fail<Option<PluralKitMessage>>(error)
                                            : IO.fail<Option<PluralKitMessage>>(
                                                PluralKitErrors.TooSlow(pluralKit.Cap)
                                            )
                                    )
                        )
                )
                .Bind(found =>
                    found.Match(
                        message =>
                            message
                                .Classify(deleted)
                                .Match(Eff<RT, ProxyLookup>.Pure, Eff<RT, ProxyLookup>.Fail),
                        () => Eff<RT, ProxyLookup>.Pure(new ProxyLookup.NotProxied())
                    )
                )
        );
}

public static class Clock<RT>
    where RT : Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, DateTimeOffset> UtcNow => Trait.Bind(time => time.UtcNow);
    public static Eff<RT, long> Timestamp => Trait.Bind(time => time.Timestamp);

    public static Eff<RT, TimeSpan> ElapsedSince(long timestamp) =>
        Trait.Bind(time => time.ElapsedSince(timestamp));

    private static Eff<RT, ITimeIO> Trait => Has<Eff<RT>, RT, ITimeIO>.ask.As();
}

public static class Command<RT>
    where RT : Has<Eff<RT>, ICommandIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, ITelemetryIO>
{
    public static Eff<RT, Unit> Defer(Delivery delivery) =>
        Trait.Bind(command => command.Defer(delivery));

    private static Eff<RT, ICommandIO> Trait => Has<Eff<RT>, RT, ICommandIO>.ask.As();

    public static Eff<RT, Unit> Reply(
        Delivery delivery,
        DiscordEmbed embed,
        Seq<DiscordEmbed> followUps,
        Option<ReplyFile> file
    ) => Trait.Bind(command => command.Reply(delivery, embed, followUps, file));

    public static Eff<RT, Unit> ReplyMessage(Delivery delivery, ReplyMessage message) =>
        Trait.Bind(command => command.ReplyMessage(delivery, message));

    public static Eff<RT, Unit> Refuse(Delivery delivery, DiscordEmbed embed) =>
        Trait.Bind(command => command.Refuse(delivery, embed));

    public static Eff<RT, Unit> React(string emoji) => Trait.Bind(command => command.React(emoji));

    public static Eff<RT, Unit> Open(Opening opening) =>
        Trait.Bind(command => command.Open(opening));

    /// <summary>
    ///     A milestone, shown at once in place of the reply. A failed edit is a debug line and a span event: the
    ///     command goes on.
    /// </summary>
    public static Eff<RT, Unit> Progress(string title, string step) =>
        Show(ProgressRules.Embed(title, step), ProgressRules.Milestone);

    private static Eff<RT, Unit> Show(DiscordEmbed embed, string kind) =>
        from at in Clock<RT>.Timestamp
        from shown in Trait
            .Bind(command => command.Progress(embed, at))
            .Match(Fin.Succ, Fin.Fail<Unit>)
        from _ in Shown(shown, kind)
        select unit;

    private static Eff<RT, Unit> Shown(Fin<Unit> shown, string kind) =>
        shown.Match(
            _ => Telemetry<RT>.Event(TelemetryNames.ProgressEvent, ProgressRules.Tags(kind, true)),
            error =>
                from _ in Log<RT>.Debug(
                    Category,
                    "Could not show a command's progress: {Reason}",
                    error.Message
                )
                from __ in Telemetry<RT>.Event(
                    TelemetryNames.ProgressEvent,
                    ProgressRules.Tags(kind, false)
                )
                select unit
        );

    private const string Category = "Grimoire.Commands";

    /// <summary>
    ///     A counted update ("Checked 200 of 512 channels…"), shown only when <see cref="ProgressRules.Gap" /> has
    ///     passed since the last progress.
    /// </summary>
    public static Eff<RT, Unit> Progress(string title, string step, int done, int total) =>
        from last in Trait.Bind(command => command.LastProgress)
        from since in SinceShown(last)
        from _ in Counted(
            ProgressRules.Due(since, ProgressRules.Gap),
            ProgressRules.Embed(title, step),
            done,
            total
        )
        select unit;

    private static Eff<RT, Option<TimeSpan>> SinceShown(Option<long> last) =>
        last.Match(
            shown => Clock<RT>.ElapsedSince(shown).Map(Some),
            () => Eff<RT, Option<TimeSpan>>.Pure(None)
        );

    private static Eff<RT, Unit> Counted(bool due, DiscordEmbed embed, int done, int total) =>
        due
            ? Show(embed, ProgressRules.Counted)
            : Telemetry<RT>.Event(
                TelemetryNames.ProgressEvent,
                ProgressRules.Tags(ProgressRules.Counted, false)
            );
}

public static class Log<RT>
    where RT : Has<Eff<RT>, ILogIO>
{
    public static Eff<RT, Unit> Debug(string category, string template, params object?[] args) =>
        Write(new LogEntry(LogLevel.Debug, category, template, toSeq(args), None));

    public static Eff<RT, Unit> Write(LogEntry entry) => Trait.Bind(log => log.Write(entry));

    private static Eff<RT, ILogIO> Trait => Has<Eff<RT>, RT, ILogIO>.ask.As();

    public static Eff<RT, Unit> Information(
        string category,
        string template,
        params object?[] args
    ) => Write(new LogEntry(LogLevel.Information, category, template, toSeq(args), None));

    public static Eff<RT, Unit> Warning(
        string category,
        Option<Exception> exception,
        string template,
        params object?[] args
    ) => Write(new LogEntry(LogLevel.Warning, category, template, toSeq(args), exception));

    public static Eff<RT, Unit> Error(
        string category,
        Option<Exception> exception,
        string template,
        params object?[] args
    ) => Write(new LogEntry(LogLevel.Error, category, template, toSeq(args), exception));
}

/// <summary>
///     The database, as features use it. Reads (<see cref="Sql.IsRead" />) are retried on the capability's schedule
///     while the failure is transient; writes, transactions and streams never are.
/// </summary>
public static class Db<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>
{
    public static Eff<RT, Seq<A>> Query<A>(Sql sql) => Retrying(sql, db => db.Query<A>(sql));

    private static Eff<RT, A> Retrying<A>(Sql sql, Func<IDatabaseIO, IO<A>> run) =>
        from db in Trait
        from telemetry in TelemetryTrait
        from result in DbCalls.Run(db, telemetry, sql, run)
        select result;

    private static Eff<RT, IDatabaseIO> Trait => Has<Eff<RT>, RT, IDatabaseIO>.ask.As();
    private static Eff<RT, ITelemetryIO> TelemetryTrait => Has<Eff<RT>, RT, ITelemetryIO>.ask.As();

    /// <summary>The first row, or None. Bind it through <c>Effect.Require</c> when absence is a <c>NotFound</c>.</summary>
    public static Eff<RT, Option<A>> QueryOptional<A>(Sql sql) =>
        Retrying(sql, db => db.QueryOptional<A>(sql));

    public static Eff<RT, A> QuerySingle<A>(Sql sql) => Retrying(sql, db => db.QuerySingle<A>(sql));

    public static Eff<RT, int> Execute(Sql sql) => Retrying(sql, db => db.Execute(sql));

    /// <summary>
    ///     A write that returns exactly one row, such as <c>INSERT … RETURNING</c>. Never retried. A read here is a
    ///     defect. Zero or several rows are a defect, as for <see cref="QuerySingle{A}" />.
    /// </summary>
    public static Eff<RT, A> WriteReturning<A>(Sql sql) =>
        sql.IsRead
            ? Eff<RT, A>.Fail(
                Error.New(
                    new InvariantViolationException(
                        $"{sql.Name} is a read; run it with Db.QuerySingle."
                    )
                )
            )
            : Retrying(sql, db => db.QuerySingle<A>(sql));

    /// <summary>See <see cref="IDatabaseIO.Transaction{A}" />: the body runs only SQL and pure code.</summary>
    public static Eff<RT, A> Transaction<A>(
        Func<IDatabaseSession, IO<A>> body,
        IsolationLevel isolation = IsolationLevel.ReadCommitted
    )
        where A : notnull =>
        from db in Trait
        from telemetry in TelemetryTrait
        from result in Observed.Call(
            telemetry,
            Operation.DatabaseTransaction(isolation),
            db.Transaction(body, isolation)
        )
        select result;

    /// <summary>See <see cref="IDatabaseIO.Fold{A, S}" />: a pure step over a streamed result.</summary>
    public static Eff<RT, S> Fold<A, S>(Sql sql, S seed, Func<S, A, S> step) =>
        from db in Trait
        from telemetry in TelemetryTrait
        from result in Observed.Call(telemetry, Operation.Database(sql), db.Fold(sql, seed, step))
        select result;
}

/// <summary>
///     One statement in its span, retried only when it reads. Shared by <see cref="Db{RT}" /> and the capabilities
///     that run their own statements (<c>LiveSettingsIO</c>).
/// </summary>
internal static class DbCalls
{
    public static IO<A> Run<A>(
        IDatabaseIO db,
        ITelemetryIO telemetry,
        Sql sql,
        Func<IDatabaseIO, IO<A>> run
    ) =>
        sql.IsRead
            ? Observed.Retried(
                telemetry,
                Operation.Database(sql),
                run(db),
                db.ReadRetry,
                DatabaseRetry.IsTransient
            )
            : Observed.Call(telemetry, Operation.Database(sql), run(db));
}

/// <summary>
///     Guild settings. Each call is a <c>settings {Kind}.{Action}</c> span; on a miss, its database read
///     nests under it. A module's own documents are read with <see cref="WhenEnabled{T}" /> in events and workers; a
///     command is gated by <c>[ModuleGate]</c> before it runs, so its body uses <see cref="Read{T}" />.
/// </summary>
public static class Settings<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    /// <summary>The module's document when its module is on; None, without reading it, when it is off.</summary>
    public static Eff<RT, Option<T>> WhenEnabled<T>(GuildId guild)
        where T : class, IModuleDocument<T> =>
        IsEnabled(guild, T.Module)
            .Bind(enabled =>
                enabled ? Read<T>(guild).Map(Optional) : Eff<RT, Option<T>>.Pure(None)
            );

    /// <summary>Module states are one document. General is on without a read.</summary>
    public static Eff<RT, bool> IsEnabled(GuildId guild, Module module) =>
        module is Module.General
            ? Eff<RT, bool>.Pure(true)
            : Read<ModuleStates>(guild).Map(modules => modules.IsEnabled(module));

    /// <summary>
    ///     The latest version, or <c>T.Empty</c> when the guild has none. Usually a cache hit, which opens no span; a
    ///     load from the database has a span of its own.
    /// </summary>
    public static Eff<RT, T> Read<T>(GuildId guild)
        where T : class, ISettingsDocument<T> => Trait.Bind(settings => settings.Read<T>(guild));

    private static Eff<RT, ISettingsIO> Trait => Has<Eff<RT>, RT, ISettingsIO>.ask.As();

    /// <summary>
    ///     Applies a pure change to the latest version and stores the result as the next one, by
    ///     <paramref name="by" /> now. <c>Unchanged</c> when the change leaves the document equal.
    /// </summary>
    public static Eff<RT, Write<R>> Update<T, R>(
        GuildId guild,
        ModeratorId by,
        Func<T, Fin<(T Document, R Result)>> change
    )
        where T : class, ISettingsDocument<T> =>
        Clock<RT>.UtcNow.Bind(now =>
            Telemetry<RT>.Span(
                Operation.Settings(T.Kind, SettingsAction.Write, guild),
                Trait.Bind(settings => settings.Update(guild, by, now, change))
            )
        );

    /// <summary>The common case: the change's result is the new document.</summary>
    public static Eff<RT, Write<T>> Update<T>(GuildId guild, ModeratorId by, Func<T, Fin<T>> change)
        where T : class, ISettingsDocument<T> =>
        Update<T, T>(guild, by, current => change(current).Map(updated => (updated, updated)));

    /// <summary>A moderator command's write: the call's guild, by the call's moderator.</summary>
    public static Eff<RT, Write<R>> Update<T, R>(
        ModeratorCall call,
        Func<T, Fin<(T Document, R Result)>> change
    )
        where T : class, ISettingsDocument<T> =>
        Update<T, R>(call.Guild, call.Acting.Moderator, change);

    /// <summary>A moderator command's write whose result is the new document.</summary>
    public static Eff<RT, Write<T>> Update<T>(ModeratorCall call, Func<T, Fin<T>> change)
        where T : class, ISettingsDocument<T> =>
        Update<T>(call.Guild, call.Acting.Moderator, change);

    /// <summary>The newest <paramref name="limit" /> versions, newest first, and the total. Not cached.</summary>
    public static Eff<RT, SettingsHistory<T>> History<T>(GuildId guild, int limit)
        where T : class, ISettingsDocument<T> =>
        Telemetry<RT>.Span(
            Operation.Settings(T.Kind, SettingsAction.History, guild),
            Trait.Bind(settings => settings.History<T>(guild, limit))
        );
}
