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
using Microsoft.Extensions.Logging;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Logging.MessageLogging;

[UsedImplicitly]
internal sealed partial class ReactionAddEvents(
    EventRunner runner,
    ILogger<ReactionAddEvents> logger
) : IEventHandler<MessageReactionAddedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, MessageReactionAddedEventArgs args) =>
        AddedReaction
            .Of(
                args.Guild?.Id,
                args.User.IsBot,
                args.Channel.GetChannelId(),
                args.Message.GetMessageId(),
                args.User.GetUserId(),
                args.Emoji.ToReactionEmoji()
            )
            .Match(
                added =>
                    added.Match(
                        Succ: reaction =>
                            runner.Run(
                                RecordReaction<GrimoireRuntime>.Handler,
                                reaction.Key.Guild,
                                () => RecordReaction<GrimoireRuntime>.Run(reaction)
                            ),
                        Fail: errors => this.Unrecognized(args.Emoji, errors)
                    ),
                () => Task.CompletedTask
            );

    private Task Unrecognized(DiscordEmoji emoji, Error errors)
    {
        LogUnrecognizedEmoji(logger, emoji.Id, emoji.Name, errors.Message);
        return Task.CompletedTask;
    }

    [LoggerMessage(
        LogLevel.Warning,
        "Skipped a reaction with an emoji Grimoire cannot store: id {EmojiId}, name {EmojiName}. {Errors}"
    )]
    static partial void LogUnrecognizedEmoji(
        ILogger logger,
        ulong emojiId,
        string? emojiName,
        string errors
    );
}

/// <summary>A member's reaction, copied from the event. Bots' reactions aren't copied.</summary>
public sealed record AddedReaction(ReactionKey Key)
{
    /// <summary>
    ///     None outside a server or for a bot's reaction; otherwise the reaction, or why its emoji can't be stored.
    /// </summary>
    [Pure]
    public static Option<Validation<Error, AddedReaction>> Of(
        ulong? guild,
        bool userIsBot,
        ChannelId channel,
        MessageId message,
        UserId user,
        Validation<Error, ReactionEmoji> emoji
    ) =>
        guild is null || userIsBot
            ? None
            : Some(
                emoji.Map(found => new AddedReaction(
                    new ReactionKey(new GuildId(guild.Value), channel, message, user, found)
                ))
            );
}

public static class RecordReaction<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>
{
    public const string Handler = "MessageReactionAdded";

    public static Eff<RT, Unit> Run(AddedReaction added) =>
        Settings<RT>
            .IsEnabled(added.Key.Guild, Module.MessageLog)
            .Bind(enabled => enabled ? Record(added) : Effect.Done<RT>());

    private static Eff<RT, Unit> Record(AddedReaction added) =>
        from now in Clock<RT>.UtcNow
        from recorded in Db<RT>.Execute(MessageLogSql.AddReaction(added.Key, now))
        from _ in MessageLogTelemetry<RT>.Reaction(
            recorded > 0 ? ReactionOutcome.Recorded : ReactionOutcome.Skipped
        )
        select unit;
}
