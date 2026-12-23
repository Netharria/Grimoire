// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.SpamFilter;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Moderation.SpamFilter;

/// <summary>
///     The pure score.
/// </summary>
public sealed class SpamScoreTests
{
    private static readonly DateTimeOffset _start = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    private static MessageFacts Message(
        long id,
        double secondsIn = 0,
        string content = "hi",
        bool attachments = false,
        int embeds = 0,
        int mentions = 0
    ) =>
        new(
            new MessageId((ulong)id),
            _start.AddSeconds(secondsIn),
            content.Length,
            content.GetHashCode(StringComparison.Ordinal),
            content.Count(character => character == '\n'),
            attachments,
            embeds,
            mentions
        );

    /// <summary>Scores the messages in order from no state, returning each verdict.</summary>
    private static Seq<SpamVerdict> Score(params MessageFacts[] messages)
    {
        Option<SpamState> state = None;
        var verdicts = Seq<SpamVerdict>();
        foreach (var message in messages)
        {
            var (next, verdict) = SpamScore.Next(state, message);
            state = next;
            verdicts = verdicts.Add(verdict);
        }

        return verdicts;
    }

    [Fact]
    public void AFirstMessage_IsTenPointsAndItsCharacters()
    {
        var (state, verdict) = SpamScore.Next(None, Message(1, content: "hello"));

        verdict.ShouldBeOfType<SpamVerdict.Clean>();
        state.Points.ShouldBe(10 + (5 * SpamScore.PointsPerCharacter), 1e-9);
    }

    [Fact]
    public void Points_DecayByTwoASecond_NeverBelowZero()
    {
        var (first, _) = SpamScore.Next(None, Message(1, content: ""));
        var (afterTwo, _) = SpamScore.Next(first, Message(2, 2, ""));
        var (afterAMinute, _) = SpamScore.Next(afterTwo, Message(3, 62, ""));

        afterTwo.Points.ShouldBe(10 - 4 + 10, 1e-9);
        afterAMinute.Points.ShouldBe(
            10,
            1e-9,
            "the 16 points decayed to 0, not below, before this message's 10"
        );
    }

    [Fact]
    public void AnEventHandledOutOfOrder_AddsNoPoints_AndDoesntMoveTheClockBack()
    {
        var (first, _) = SpamScore.Next(None, Message(1, 10, ""));
        var (late, _) = SpamScore.Next(first, Message(2, 5, ""));

        late.Points.ShouldBe(20, 1e-9);
        late.At.ShouldBe(_start.AddSeconds(10));
    }

    [Fact]
    public void ALaterMessage_MovesTheClockOn()
    {
        var (first, _) = SpamScore.Next(None, Message(1, 10, ""));
        var (later, _) = SpamScore.Next(first, Message(2, 15, ""));

        later.At.ShouldBe(_start.AddSeconds(15));
    }

    /// <summary>Attachments count once, however many, since Discord shows them as one gallery.</summary>
    [Fact]
    public void Attachments_CountOnce() =>
        SpamScore
            .PointsOf(Message(1, content: "", attachments: true))
            .ShouldBe(10 + SpamScore.AttachmentPoints);

    [Fact]
    public void Embeds_LineBreaks_AndMentions_EachAdd() =>
        SpamScore
            .PointsOf(Message(1, content: "a\nb", embeds: 2, mentions: 3))
            .ShouldBe(
                10
                    + (2 * SpamScore.EmbedPoints)
                    + (3 * SpamScore.PointsPerCharacter)
                    + SpamScore.PointsPerLineBreak
                    + (3 * SpamScore.PointsPerMention),
                1e-9
            );

    [Fact]
    public void TheSameContent_Again_AddsTheDuplicatesTen()
    {
        var (first, _) = SpamScore.Next(None, Message(1, content: "buy now"));
        var (second, _) = SpamScore.Next(first, Message(2, content: "buy now"));
        var (other, _) = SpamScore.Next(first, Message(3, content: "something else"));

        (second.Points - first.Points).ShouldBe(
            SpamScore.PointsOf(Message(2, content: "buy now")) + 10,
            1e-9
        );
        (other.Points - first.Points).ShouldBe(
            SpamScore.PointsOf(Message(3, content: "something else")),
            1e-9
        );
    }

    [Fact]
    public void EmptyContent_IsNeverADuplicate()
    {
        var (first, _) = SpamScore.Next(None, Message(1, content: ""));
        var (second, _) = SpamScore.Next(first, Message(2, content: ""));

        second.Points.ShouldBe(20, 1e-9);
    }

    /// <summary>Two ordinary messages are nowhere near.</summary>
    [Fact]
    public void OrdinaryMessages_AreClean() =>
        Score(Message(1, content: "hello"), Message(2, 5, "how is everyone"))
            .ShouldAllBe(verdict => verdict is SpamVerdict.Clean);

    /// <summary>6 × 10 = 60 isn't over the threshold; the seventh is.</summary>
    [Fact]
    public void SevenQuickEmptyMessages_AreSpamOnTheSeventh()
    {
        var verdicts = Score([.. Enumerable.Range(1, 7).Select(id => Message(id, content: ""))]);

        verdicts.Take(6).ShouldAllBe(verdict => verdict is SpamVerdict.Clean);
        verdicts.Last.ShouldBeSome().ShouldBeOfType<SpamVerdict.Spam>().Points.ShouldBe(70, 1e-9);
    }

    /// <summary>Three messages that each mention six members are about 25 points each.</summary>
    [Fact]
    public void MessagesFullOfMentions_AreSpamOnTheThird() =>
        Score(
                Message(1, content: "a", mentions: 6),
                Message(2, content: "b", mentions: 6),
                Message(3, content: "c", mentions: 6)
            )
            .Map(verdict => verdict is SpamVerdict.Spam)
            .ShouldBe([false, false, true]);

    /// <summary>A 40-line message repeated at once trips on the second copy.</summary>
    [Fact]
    public void ALongMessageRepeated_IsSpamOnTheSecondCopy()
    {
        var long40 = string.Join('\n', Enumerable.Repeat("line of text", 40));

        Score(Message(1, content: long40), Message(2, content: long40))
            .Map(verdict => verdict is SpamVerdict.Spam)
            .ShouldBe([false, true]);
    }

    /// <summary>A verdict resets the points, so the rest of the burst isn't spam again at once.</summary>
    [Fact]
    public void AVerdict_ResetsThePoints()
    {
        var verdicts = Score([.. Enumerable.Range(1, 9).Select(id => Message(id, content: ""))]);

        verdicts
            .Map(verdict => verdict is SpamVerdict.Spam)
            .ShouldBe([false, false, false, false, false, false, true, false, false]);
    }

    [Fact]
    public void ExactlySixty_IsClean()
    {
        var (state, verdict) = SpamScore.Next(
            Some(new SpamState(50, new MessageId(1), 0, _start)),
            Message(2, content: "")
        );

        (state.Points, verdict).ShouldBe((60.0, (SpamVerdict)new SpamVerdict.Clean()));
    }

    [Fact]
    public void TheSameMessageAgain_IsClean_AndChangesNothing()
    {
        var before = new SpamState(55, new MessageId(1), 0, _start);

        var (after, verdict) = SpamScore.Next(before, Message(1, 1, "a very long message indeed"));

        after.ShouldBeSameAs(before);
        verdict.ShouldBeOfType<SpamVerdict.Clean>();
    }
}
