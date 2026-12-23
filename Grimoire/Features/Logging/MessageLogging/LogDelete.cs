// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.PluralKit;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Logging.MessageLogging;

[UsedImplicitly]
internal sealed class MessageDeleteEvents(EventRunner runner)
    : IEventHandler<MessageDeletedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, MessageDeletedEventArgs args) =>
        DeletedMessage
            .From(args, sender.CurrentUser.Id)
            .Match(
                deleted =>
                    runner.Run(LogDelete<GrimoireRuntime>.Handler, deleted.Guild, () =>
                        LogDelete<GrimoireRuntime>.Run(deleted)
                    ),
                () => Task.CompletedTask
            );
}

/// <summary>A delete, copied from the event.</summary>
/// <param name="CreatedAt">From the message's id.</param>
/// <param name="Bot">The bot's own id.</param>
public sealed record DeletedMessage(
    GuildId Guild,
    ChannelId Channel,
    string ChannelName,
    MessageId Message,
    DateTimeOffset CreatedAt,
    Option<CachedAuthor> CachedAuthor,
    UserId Bot
)
{
    /// <summary>None for a DM, or the bot's own message when the cache knows its author.</summary>
    public static Option<DeletedMessage> From(MessageDeletedEventArgs args, ulong botId) =>
        args.Guild is null || args.Message.Author?.Id == botId
            ? None
            : new DeletedMessage(
                args.Guild.GetGuildId(),
                args.Channel.GetChannelId(),
                args.Channel.Name,
                args.Message.GetMessageId(),
                args.Message.CreationTimestamp,
                Cached(args.Message),
                new UserId(botId)
            );

    private static Option<CachedAuthor> Cached(DiscordMessage message) =>
        message.WebhookId is not null ? new CachedAuthor.Webhook()
        : message.Author is { IsBot: true } bot ? new CachedAuthor.Bot(new UserId(bot.Id))
        : message.Author is { } person ? new CachedAuthor.Person(new UserId(person.Id))
        : None;
}

/// <summary>What DSharpPlus's cache knew of a deleted message's author.</summary>
public closed record CachedAuthor
{
    public sealed record Person(UserId Id) : CachedAuthor;

    public sealed record Bot(UserId Id) : CachedAuthor;

    /// <summary>A webhook's message: a PluralKit proxy, or an integration's.</summary>
    public sealed record Webhook : CachedAuthor;

    /// <summary>This case as a <see cref="CachedAuthor" />.</summary>
    public CachedAuthor As() => this;
}

public static class LogDelete<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildIssueIO>,
        Has<Eff<RT>, IDeleteClaimIO>,
        Has<Eff<RT>, IBotDeletionIO>,
        Has<Eff<RT>, IPluralKitIO>,
        Has<Eff<RT>, IAlertIO>,
        Has<Eff<RT>, IAttachmentIO>
{
    public const string Handler = "MessageDeleted";

    public static Eff<RT, Unit> Run(DeletedMessage deleted) =>
        Settings<RT>
            .IsEnabled(deleted.Guild, Module.MessageLog)
            .Bind(enabled => enabled ? Read(deleted) : Effect.Done<RT>());

    /// <summary>Reads the stored message, unless the cache knew another bot wrote it.</summary>
    private static Eff<RT, Unit> Read(DeletedMessage deleted) =>
        deleted.CachedAuthor.Exists(author => author is CachedAuthor.Bot)
            ? Unsaved(deleted)
            : Db<RT>
                .QueryOptional<MessageLogSql.StoredRow>(
                    MessageLogSql.ForDelete(deleted.Guild, deleted.Message)
                )
                .Bind(row =>
                    row.Match(found => Decide(deleted, found.ToStored()), () => Unsaved(deleted))
                );

    private static Eff<RT, Unit> Decide(DeletedMessage deleted, StoredMessage stored) =>
        DeleteDecision.ShouldLog(stored, deleted.Bot)
            ? BotDeletions<RT>
                .Take(deleted.Message)
                .Bind(reason =>
                    reason.Match(
                        why => Record(deleted, stored, new Deleter.Bot(why)),
                        () => Lookup(deleted, stored)
                    )
                )
            : MessageLogTelemetry<RT>.Logged(MessageLogged.AlreadyDeleted);

    private static Eff<RT, Unit> Record(
        DeletedMessage deleted,
        StoredMessage stored,
        Deleter deleter
    ) =>
        from now in Clock<RT>.UtcNow
        from recorded in Db<RT>.Execute(
            MessageLogSql.RecordDelete(deleted.Message, ModeratorOf(deleter, deleted.Bot), now)
        )
        from _ in MessageLogTelemetry<RT>.Logged(
            recorded > 0 ? MessageLogged.Recorded : MessageLogged.AlreadyDeleted
        )
        from __ in MessageLogTelemetry<RT>.Deleter(deleter)
        from ___ in Effect.When(
            recorded > 0,
            GuildLogs<RT>.Post(
                deleted.Guild,
                GuildLogType.MessageDeleted,
                Build(deleted, stored, deleter, now)
            )
        )
        select unit;

    private static Eff<RT, GuildLogMessage> Build(
        DeletedMessage deleted,
        StoredMessage stored,
        Deleter deleter,
        DateTimeOffset at
    ) =>
        from files in Attachments<RT>.Download(stored.Attachments)
        from rows in Db<RT>.Query<MessageLogSql.StoredReactionRow>(
            MessageLogSql.ReactionsOf([deleted.Message])
        )
        let reactions = ReactionLines.Of(rows.Map(row => row.ToStored()))
        from _ in MessageLogTelemetry<RT>.Reactions(rows.Count)
        select GuildLogMessage.Of(
            deleted.Guild,
            GuildLogType.MessageDeleted,
            at,
            AttachmentEmbeds.Build(
                MessageLogEmbeds.Deleted(
                    stored,
                    deleted,
                    deleter,
                    deleted.Bot,
                    at,
                    reactions,
                    LogDelete.ListedLength(files)
                ),
                stored.Author,
                files
            )
        );

    private static Eff<RT, Unit> Lookup(DeletedMessage deleted, StoredMessage stored) =>
        Asked(deleted, stored)
            .Bind(lookup =>
                lookup switch
                {
                    ProxyLookup.ReplacedByProxy(var link) => Db<RT>
                        .Execute(MessageLogSql.LinkProxy(link))
                        .Bind(_ => MessageLogTelemetry<RT>.Logged(MessageLogged.LinkedProxy)),
                    ProxyLookup.ReplacedByProxyOfDeletedMember => MessageLogTelemetry<RT>.Logged(
                        MessageLogged.LinkedProxy
                    ),
                    ProxyLookup.NotAsked or ProxyLookup.NotProxied or ProxyLookup.IsTheProxy =>
                        DeleteAttribution<RT>
                            .Claim(deleted.Guild, deleted.Channel, stored.Author)
                            .Bind(deleter => Record(deleted, stored, deleter)),
                }
            );

    private static Eff<RT, ProxyLookup> Asked(DeletedMessage deleted, StoredMessage stored) =>
        ProxyCheck.ShouldAsk(stored, deleted)
            ? DeletedMessageLookup<RT>.Run(deleted.Message, deleted.CreatedAt)
            : Eff<RT, ProxyLookup>.Pure(new ProxyLookup.NotAsked());

    /// <summary>The bot's deletes are recorded with the bot as the moderator.</summary>
    private static Option<ModeratorId> ModeratorOf(Deleter deleter, UserId bot) =>
        deleter switch
        {
            Deleter.Bot => new ModeratorId(bot.Value),
            Deleter.Moderator(var id, _) => new ModeratorId(id.Value),
            Deleter.Unknown => None,
        };

    /// <summary>A delete of a message never saved uses up its audit unit, unless the cache knew a bot wrote it.</summary>
    private static Eff<RT, Unit> Unsaved(DeletedMessage deleted) =>
        from _ in MessageLogTelemetry<RT>.Logged(MessageLogged.Unsaved)
        from __ in Effect.Unless(
            deleted.CachedAuthor.Exists(author => author is CachedAuthor.Bot),
            DeleteAttribution<RT>.AbsorbUnsaved(
                deleted.Guild,
                deleted.Channel,
                deleted.CachedAuthor.Bind(author =>
                    author is CachedAuthor.Person(var id) ? Some(id) : None
                )
            )
        )
        select unit;
}

/// <summary>Whether a stored delete is logged. Pure.</summary>
public static class DeleteDecision
{
    /// <summary>Not when it's deleted already (a replay), nor when the bot wrote it.</summary>
    [Pure]
    public static bool ShouldLog(StoredMessage stored, UserId bot) =>
        stored.State is MessageState.Live && stored.Author != bot;
}

public static class LogDelete
{
    /// <summary>At most how many characters <see cref="AttachmentEmbeds.Build" /> adds to the lead embed for these files.</summary>
    [Pure]
    public static int ListedLength(Seq<AttachmentDownload> files) =>
        files.IsEmpty ? 0 : 80 + files.Sum(file => file.Name.Length + 5);
}

/// <summary>Whether PluralKit is asked about a delete. Pure.</summary>
public static class ProxyCheck
{
    /// <summary>
    ///     Only a message that could be an original: not a stored proxy (it has a link), nor one the cache knew as a
    ///     bot's or a webhook's.
    /// </summary>
    [Pure]
    public static bool ShouldAsk(StoredMessage stored, DeletedMessage deleted) =>
        stored.Proxy.IsNone && deleted.CachedAuthor.ForAll(author => author is CachedAuthor.Person);
}
