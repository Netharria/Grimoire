// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Values;
using static Grimoire.UnitTests.Features.Logging.MessageLogging.MessageLogFixture;
using static Grimoire.UnitTests.Features.Logging.MessageLogging.ReactionFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Logging.MessageLogging;

internal static class ReactionFixture
{
    public static readonly ReactionEmoji Skull = ReactionEmoji
        .Standard.Create("💀")
        .ShouldSucceed();
    public static readonly ReactionEmoji ThumbsUp = ReactionEmoji
        .Standard.Create("👍")
        .ShouldSucceed();

    public static readonly ReactionEmoji Party = ReactionEmoji
        .Custom.Create(new EmojiId(301), EmojiName.Create("party").ShouldSucceed(), false)
        .ShouldSucceed();

    public static StoredReaction Reacted(
        ulong user,
        ReactionEmoji emoji,
        int seconds,
        int? removedAfter = null,
        string? username = null,
        MessageId? message = null
    ) =>
        new(
            message ?? TheMessage,
            new UserId(user),
            emoji,
            Created.AddSeconds(seconds),
            ReactionState.Of(
                removedAfter is { } after ? Created.AddSeconds(seconds + after) : null
            ),
            Optional(username).Map(name => Username.FromDiscord(name))
        );

    public static MessageLogSql.StoredReactionRow Row(StoredReaction reaction) =>
        new(
            reaction.Message,
            reaction.User,
            reaction.Emoji,
            reaction.ReactedAt,
            reaction.State is ReactionState.Removed(var at) ? Some(at) : None,
            reaction.Username
        );

    public static ReactionKey Key(ulong user = 40, ReactionEmoji? emoji = null) =>
        new(Guild, Channel, TheMessage, new UserId(user), emoji ?? ThumbsUp);
}

public sealed class ReactionDecisionTests
{
    private static readonly QuickRemovalWindow _window = QuickRemovalWindow.Default;

    [Theory]
    [InlineData(2)]
    [InlineData(30)]
    public void ARemovalWithinTheWindow_IsQuick(int seconds) =>
        QuickRemoval
            .Of(At, At.AddSeconds(seconds), _window)
            .ShouldBe(new QuickRemoval.Quick(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void ARemovalPastTheWindow_IsKept() =>
        QuickRemoval
            .Of(At, At.AddSeconds(30).AddTicks(10), _window)
            .ShouldBeOfType<QuickRemoval.Kept>();

    [Fact]
    public void ARemovalStampedBeforeItsAdd_IsQuick_AfterNoTime() =>
        QuickRemoval
            .Of(At, At.AddSeconds(-1), _window)
            .ShouldBe(new QuickRemoval.Quick(TimeSpan.Zero));

    [Fact]
    public void PresentReactions_AreByEmoji_InTheOrderEachWasFirstAdded_MembersInTheOrderTheyReacted()
    {
        var lines = ReactionLines.Of([
            Reacted(3, ThumbsUp, 5),
            Reacted(2, Skull, 2),
            Reacted(1, Skull, 1),
            Reacted(4, Skull, 9),
        ]);

        lines
            .Present.Map(line => (line.Emoji, line.Members.Map(member => member.Id.Value)))
            .ShouldBe([(Skull, [1UL, 2UL, 4UL]), (ThumbsUp, [3UL])]);
        lines.Removed.ShouldBeEmpty();
    }

    [Fact]
    public void RemovedReactions_AreOldestRemovalFirst_WithHowLongEachWasUp()
    {
        var lines = ReactionLines.Of([
            Reacted(1, Skull, 0, 600),
            Reacted(2, ThumbsUp, 10, 2),
            Reacted(3, Skull, 1),
        ]);

        lines
            .Removed.Map(line => (line.Member.Id.Value, line.Emoji, line.Up))
            .ShouldBe([
                (2UL, ThumbsUp, TimeSpan.FromSeconds(2)),
                (1UL, Skull, TimeSpan.FromMinutes(10)),
            ]);
        lines
            .Present.ShouldHaveSingleItem()
            .Members.ShouldHaveSingleItem()
            .Id.ShouldBe(new UserId(3));
    }

    [Fact]
    public void NoReactions_AreEmpty() => ReactionLines.Of([]).IsEmpty.ShouldBeTrue();

    [Theory]
    [InlineData(ReactionOutcome.Recorded, "recorded")]
    [InlineData(ReactionOutcome.Skipped, "skipped")]
    [InlineData(ReactionOutcome.Quick, "quick")]
    [InlineData(ReactionOutcome.Kept, "kept")]
    [InlineData(ReactionOutcome.NotFound, "not_found")]
    [InlineData(ReactionOutcome.BotRemoved, "bot_removed")]
    public void ReactionOutcomes_AreTaggedInSnakeCase(ReactionOutcome outcome, string tag) =>
        MessageLogTelemetry<GrimoireRuntime>.TagOf(outcome).ShouldBe(tag);
}
