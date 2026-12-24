// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Logging.MessageLogging;

[UsedImplicitly]
internal sealed class ReactionClearEvents(EventRunner runner)
    : IEventHandler<MessageReactionRemovedEmojiEventArgs>,
        IEventHandler<MessageReactionsClearedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, MessageReactionRemovedEmojiEventArgs args) =>
        this.Run(ClearReactions<GrimoireRuntime>.EmojiHandler, ClearedReactions.From(args));

    private Task Run(string handler, Option<ClearedReactions> cleared) =>
        cleared.Match(
            found =>
                runner.Run(handler, found.Guild, () => ClearReactions<GrimoireRuntime>.Run(found)),
            () => Task.CompletedTask
        );

    public Task HandleEventAsync(DiscordClient sender, MessageReactionsClearedEventArgs args) =>
        this.Run(ClearReactions<GrimoireRuntime>.AllHandler, ClearedReactions.From(args));
}

public static class ClearReactions<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>
{
    public const string EmojiHandler = "MessageReactionRemovedEmoji";
    public const string AllHandler = "MessageReactionsCleared";

    /// <summary>Marks the reactions removed. Never posted: it's a moderator's action on the whole message.</summary>
    public static Eff<RT, Unit> Run(ClearedReactions cleared) =>
        Settings<RT>
            .IsEnabled(cleared.Guild, Module.MessageLog)
            .Bind(enabled => enabled ? Record(cleared) : Effect.Done<RT>());

    private static Eff<RT, Unit> Record(ClearedReactions cleared) =>
        from now in Clock<RT>.UtcNow
        from count in Db<RT>.Execute(
            MessageLogSql.ClearReactions(cleared.Message, cleared.Emoji, now)
        )
        from _ in MessageLogTelemetry<RT>.Cleared(count)
        select unit;
}

/// <summary>A moderator's "remove this emoji" or "remove all", copied from the event.</summary>
/// <param name="Emoji">None: every reaction on the message.</param>
public sealed record ClearedReactions(GuildId Guild, MessageId Message, Option<ReactionEmoji> Emoji)
{
    /// <summary>The emoji removal an event reports, through <see cref="OneEmoji" />.</summary>
    public static Option<ClearedReactions> From(MessageReactionRemovedEmojiEventArgs args) =>
        OneEmoji(args.Guild?.Id, args.Message.GetMessageId(), args.Emoji.ToReactionEmoji());

    /// <summary>The clear an event reports, through <see cref="All" />. The guild is the event's, not the cached channel's.</summary>
    public static Option<ClearedReactions> From(MessageReactionsClearedEventArgs args) =>
        All(args.Guild?.Id, args.Message.GetMessageId());

    /// <summary>One emoji removed from a message; None outside a server, or for an emoji Grimoire can't store.</summary>
    [Pure]
    public static Option<ClearedReactions> OneEmoji(
        ulong? guild,
        MessageId message,
        Validation<Error, ReactionEmoji> emoji
    ) =>
        guild is null
            ? None
            : emoji
                .ToOption()
                .Map(found => new ClearedReactions(new GuildId(guild.Value), message, found));

    /// <summary>Every reaction removed from a message; None outside a server.</summary>
    [Pure]
    public static Option<ClearedReactions> All(ulong? guild, MessageId message) =>
        guild is null ? None : new ClearedReactions(new GuildId(guild.Value), message, None);
}
