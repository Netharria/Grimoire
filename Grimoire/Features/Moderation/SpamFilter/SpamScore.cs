// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Features.Moderation.SpamFilter;

/// <summary>
///     What the score needs from a message, copied by the shell (C5). No Discord types, so the scorer is unit-testable
///     (SIN-10, SET-8).
/// </summary>
/// <param name="ContentHash">
///     The content's hash, not the content (SET-8): enough to spot a repeat, and a few bytes instead of up to 4,000
///     characters. <c>string.GetHashCode</c> is randomised per process, which is fine for state that dies with it.
/// </param>
public sealed record MessageFacts(
    MessageId Id,
    DateTimeOffset SentAt,
    int ContentLength,
    int ContentHash,
    int LineBreaks,
    bool HasAttachments,
    int Embeds,
    int Mentions);

/// <summary>One member's points in one guild (Q20). Immutable: <see cref="SpamScore.Next" /> makes the next one.</summary>
public sealed record SpamState(double Points, MessageId LastMessage, int LastContentHash, DateTimeOffset At);

/// <summary>A message's verdict (SIN-10): a value, not a bool and a constant reason.</summary>
public abstract record SpamVerdict
{
    private SpamVerdict()
    {
    }

    public sealed record Clean : SpamVerdict;

    /// <summary>Over the threshold. <paramref name="Points" /> are the total before the reset, for the span tag.</summary>
    public sealed record Spam(double Points) : SpamVerdict;
}

/// <summary>The spam score (spec 3.7, section 2.2): today's arithmetic, pure. The constants are unchanged.</summary>
public static class SpamScore
{
    public const double BasePoints = 10.0;

    /// <summary>Discord groups several images into one gallery, so ten are hardly more disruptive than one.</summary>
    public const double AttachmentPoints = 4.15;

    public const double EmbedPoints = 4.15;
    public const double Threshold = 60.0;

    /// <summary>Points lost per second since the member's last message.</summary>
    public const double DecayRate = 2.0;

    public const double PointsPerCharacter = 0.00625;
    public const double PointsPerLineBreak = 0.714;
    public const double PointsPerMention = 2.5;
    public const double DuplicatePoints = 10.0;

    private static readonly SpamVerdict _clean = new SpamVerdict.Clean();

    /// <summary>
    ///     The member's next state and the message's verdict. A repeated event for the last message is clean and
    ///     changes nothing. Over the threshold is spam, and the points reset, so one burst gets one verdict (KI-53).
    /// </summary>
    [Pure]
    public static (SpamState Next, SpamVerdict Verdict) Next(Option<SpamState> previous, MessageFacts facts) =>
        previous.Filter(state => state.LastMessage == facts.Id).Match(
            Some: same => (same, _clean),
            None: () => Scored(previous, facts));

    /// <summary>The points this message adds on its own, before decay and the duplicate's.</summary>
    [Pure]
    public static double PointsOf(MessageFacts facts) =>
        BasePoints
        + (facts.HasAttachments ? AttachmentPoints : 0)
        + facts.Embeds * EmbedPoints
        + facts.ContentLength * PointsPerCharacter
        + facts.LineBreaks * PointsPerLineBreak
        + facts.Mentions * PointsPerMention;

    [Pure]
    private static (SpamState, SpamVerdict) Scored(Option<SpamState> previous, MessageFacts facts)
    {
        var decayed = previous.Map(state => Math.Max(0, state.Points - Elapsed(state, facts) * DecayRate)).IfNone(0);
        var repeated = facts.ContentLength > 0 && previous.Exists(state => state.LastContentHash == facts.ContentHash);
        var total = decayed + PointsOf(facts) + (repeated ? DuplicatePoints : 0);
        // A late event for an earlier message doesn't move the clock back.
        var at = previous.Map(state => state.At > facts.SentAt ? state.At : facts.SentAt).IfNone(facts.SentAt);
        var next = new SpamState(total, facts.Id, facts.ContentHash, at);

        return total > Threshold
            ? (next with { Points = 0 }, new SpamVerdict.Spam(total))
            : (next, _clean);
    }

    /// <summary>Seconds since the last message; never negative, so an event handled out of order adds nothing.</summary>
    [Pure]
    private static double Elapsed(SpamState state, MessageFacts facts) =>
        Math.Max(0, (facts.SentAt - state.At).TotalSeconds);
}
