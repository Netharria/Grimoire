// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Logging.MessageLogging;

[UsedImplicitly]
internal sealed class BulkDeleteEvents(EventRunner runner) : IEventHandler<MessagesBulkDeletedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, MessagesBulkDeletedEventArgs args) =>
        BulkDeletedMessages.From(args, sender.CurrentUser.Id).Match(
            bulk => runner.Run(LogBulkDelete<GrimoireRuntime>.Handler, bulk.Guild,
                () => LogBulkDelete<GrimoireRuntime>.Run(bulk)),
            () => Task.CompletedTask);
}

/// <summary>A bulk delete, copied from the event: every id Discord sent.</summary>
/// <param name="Bot">The bot's own id.</param>
public sealed record BulkDeletedMessages(GuildId Guild, ChannelId Channel, Seq<MessageId> Messages, UserId Bot)
{
    /// <summary>None outside a server.</summary>
    public static Option<BulkDeletedMessages> From(MessagesBulkDeletedEventArgs args, ulong botId) =>
        args.Guild is null
            ? None
            : new BulkDeletedMessages(args.Guild.GetGuildId(), args.Channel.GetChannelId(),
                toSeq(args.Messages.Select(message => message.GetMessageId()).Distinct()), new UserId(botId));
}

public static class LogBulkDelete<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>,
    Has<Eff<RT>, IGuildLogIO>, Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ILogIO>, Has<Eff<RT>, ITimeIO>,
    Has<Eff<RT>, IGuildIssueIO>, Has<Eff<RT>, IDeleteClaimIO>, Has<Eff<RT>, IBotDeletionIO>
{
    public const string Handler = "MessagesBulkDeleted";

    public static Eff<RT, Unit> Run(BulkDeletedMessages bulk) =>
        Settings<RT>.IsEnabled(bulk.Guild, Module.MessageLog)
            .Bind(enabled => enabled ? Read(bulk) : Effect.Done<RT>());

    private static Eff<RT, Unit> Read(BulkDeletedMessages bulk) =>
        Db<RT>.Query<MessageLogSql.StoredRow>(MessageLogSql.ForBulk(bulk.Guild, bulk.Messages))
            .Map(rows => rows.Map(row => row.ToStored()).Filter(stored => stored.State is MessageState.Live))
            .Bind(live => Logged(bulk, live));

    private static Eff<RT, Unit> Logged(BulkDeletedMessages bulk, Seq<StoredMessage> live) =>
        from _ in MessageLogTelemetry<RT>.Bulk(bulk.Messages.Count, live.Count)
        from __ in Effect.Unless(live.IsEmpty, Record(bulk, live))
        select unit;

    private static Eff<RT, Unit> Record(BulkDeletedMessages bulk, Seq<StoredMessage> live) =>
        from now in Clock<RT>.UtcNow
        from _ in Db<RT>.Execute(MessageLogSql.RecordDeletes(live.Map(message => message.Id), now))
        from deleter in Attributed(bulk)
        from __ in MessageLogTelemetry<RT>.Deleter(deleter)
        from ___ in GuildLogs<RT>.Post(bulk.Guild, GuildLogType.BulkMessageDeleted,
            Db<RT>.Query<MessageLogSql.StoredReactionRow>(MessageLogSql.ReactionsOf(live.Map(message => message.Id)))
                .Map(rows => Build(bulk, live, deleter, now, rows.Map(row => row.ToStored()))))
        select unit;

    /// <summary>The bot when it said it would delete any of them; otherwise whoever the audit log names.</summary>
    private static Eff<RT, Deleter> Attributed(BulkDeletedMessages bulk) =>
        BotDeletions<RT>.TakeAny(bulk.Messages).Bind(reason => reason.Match(
            why => Eff<RT, Deleter>.Pure(new Deleter.Bot(why)),
            () => DeleteAttribution<RT>.ClaimBulk(bulk.Guild, bulk.Channel, bulk.Messages.Count)));

    private static GuildLogMessage Build(BulkDeletedMessages bulk, Seq<StoredMessage> live, Deleter deleter,
        DateTimeOffset at, Seq<StoredReaction> reactions) =>
        GuildLogMessage.Of(bulk.Guild, GuildLogType.BulkMessageDeleted, at, new DiscordMessageBuilder()
            .AddEmbed(MessageLogEmbeds.BulkDeleted(bulk, live.Count, deleter, bulk.Bot, at))
            .AddFile(MessageLogEmbeds.BulkFileName(at),
                new MemoryStream(Encoding.UTF8.GetBytes(BulkDump.Markdown(live, reactions: reactions)), false), AddFileOptions.ResetStream));
}
