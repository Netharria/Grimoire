// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Logging.MessageLogging;

[UsedImplicitly]
internal sealed class ReactionRemoveEvents(EventRunner runner) : IEventHandler<MessageReactionRemovedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, MessageReactionRemovedEventArgs args) =>
        RemovedReaction.From(args, sender.CurrentUser.Id).Match(
            removed => runner.Run(RemoveReaction<GrimoireRuntime>.Handler, removed.Key.Guild,
                () => RemoveReaction<GrimoireRuntime>.Run(removed)),
            () => Task.CompletedTask);
}

/// <summary>One member's reaction taken off a message, copied from the event.</summary>
/// <param name="ChannelName">For the reaction removal log's title.</param>
public sealed record RemovedReaction(ReactionKey Key, string ChannelName)
{
    /// <summary>None outside a server, for the bot's own reaction, or for an emoji Grimoire can't store.</summary>
    public static Option<RemovedReaction> From(MessageReactionRemovedEventArgs args, ulong botId) =>
        args.Guild is null || args.User.Id == botId
            ? None
            : args.Emoji.ToReactionEmoji().ToOption().Map(emoji => new RemovedReaction(
                new ReactionKey(args.Guild.GetGuildId(), args.Channel.GetChannelId(), args.Message.GetMessageId(),
                    args.User.GetUserId(), emoji),
                args.Channel.Name));
}

/// <summary>Whether a removal came soon enough after its add to be posted.</summary>
public abstract record QuickRemoval
{
    private QuickRemoval()
    {
    }

    /// <summary>Removed within the window, <paramref name="Up" /> after it was added.</summary>
    public sealed record Quick(TimeSpan Up) : QuickRemoval;

    public sealed record Kept : QuickRemoval;

    /// <summary>Quick when it was up no longer than the window. Pure.</summary>
    [Pure]
    public static QuickRemoval Of(DateTimeOffset reactedAt, DateTimeOffset removedAt, QuickRemovalWindow window) =>
        (removedAt - reactedAt) is var up && up <= window.Value
            ? new Quick(up < TimeSpan.Zero ? TimeSpan.Zero : up)
            : new Kept();
}

public static class RemoveReaction<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>,
    Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, IGuildLogIO>, Has<Eff<RT>, IBotDeletionIO>
{
    public const string Handler = "MessageReactionRemoved";

    /// <summary>
    ///     Marks the reaction removed, and posts it to the reaction removal log when it was up no longer than the
    ///     window and the bot didn't remove it.
    /// </summary>
    public static Eff<RT, Unit> Run(RemovedReaction removed) =>
        Settings<RT>.IsEnabled(removed.Key.Guild, Module.MessageLog)
            .Bind(enabled => enabled ? Record(removed) : Effect.Done<RT>());

    private static Eff<RT, Unit> Record(RemovedReaction removed) =>
        from byBot in BotDeletions<RT>.TakeReaction(removed.Key)
        from now in Clock<RT>.UtcNow
        from reactedAt in Db<RT>.WriteReturning<Option<DateTimeOffset>>(
            MessageLogSql.RemoveReaction(removed.Key, now))
        from _ in Decide(removed, byBot, reactedAt, now)
        select unit;

    private static Eff<RT, Unit> Decide(RemovedReaction removed, bool byBot, Option<DateTimeOffset> reactedAt,
        DateTimeOffset now) =>
        reactedAt.Match(
            at => byBot
                ? MessageLogTelemetry<RT>.Reaction(ReactionOutcome.BotRemoved)
                : Windowed(removed, at, now),
            () => MessageLogTelemetry<RT>.Reaction(ReactionOutcome.NotFound));

    private static Eff<RT, Unit> Windowed(RemovedReaction removed, DateTimeOffset reactedAt, DateTimeOffset now) =>
        Settings<RT>.Read<MessageLogConfig>(removed.Key.Guild).Bind(config =>
            QuickRemoval.Of(reactedAt, now, config.Window) is QuickRemoval.Quick(var up)
                ? Posted(removed, up, now)
                : MessageLogTelemetry<RT>.Reaction(ReactionOutcome.Kept));

    private static Eff<RT, Unit> Posted(RemovedReaction removed, TimeSpan up, DateTimeOffset now) =>
        from _ in MessageLogTelemetry<RT>.Reaction(ReactionOutcome.Quick)
        from __ in Telemetry<RT>.Count(Counter.QuickRemovals, Tags.Empty)
        from ___ in GuildLogs<RT>.Post(removed.Key.Guild, GuildLogType.ReactionRemoved, Build(removed, up, now))
        select unit;

    private static Eff<RT, GuildLogMessage> Build(RemovedReaction removed, TimeSpan up, DateTimeOffset now) =>
        from stored in Db<RT>.QueryOptional<MessageLogSql.StoredRow>(
            MessageLogSql.ForEdit(removed.Key.Guild, removed.Key.Message))
        from reactor in Db<RT>.QuerySingle<StoredReactor>(MessageLogSql.Reactor(removed.Key.Guild, removed.Key.User))
        select GuildLogMessage.Embed(removed.Key.Guild, GuildLogType.ReactionRemoved, now,
            MessageLogEmbeds.QuickRemoval(removed, up, stored.Map(row => row.ToStored()), reactor, now).Build());
}
