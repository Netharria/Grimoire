// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Features.Moderation.SpamFilter;

/// <summary>The spam score. Pure.</summary>
public static class SpamScore
{
    /// <summary>Points lost per second since the member's last message.</summary>
    public const double DecayRate = 2.0;

    /// <summary>
    ///     The member's next state and the message's verdict. A repeated event for the last message is clean and
    ///     changes nothing. Over the threshold is spam, and the points reset, so one burst gets one verdict. A late
    ///     event for an earlier message doesn't move the state's time back.
    /// </summary>
    [Pure]
    public static (SpamState Next, SpamVerdict Verdict) Next(
        Option<SpamState> previous,
        MessageFacts facts
    ) =>
        previous
            .Filter(state => state.LastMessage == facts.Id)
            .Match(same => (same, _clean), () => Scored(previous, facts));

    /// <summary>The points this message adds on its own, before decay and the duplicate's.</summary>
    [Pure]
    public static double PointsOf(MessageFacts facts) =>
        BasePoints
        + (facts.HasAttachments ? AttachmentPoints : 0)
        + (facts.Embeds * EmbedPoints)
        + (facts.ContentLength * PointsPerCharacter)
        + (facts.LineBreaks * PointsPerLineBreak)
        + (facts.Mentions * PointsPerMention);

    public const double BasePoints = 10.0;

    /// <summary>Points for a message with attachments, however many it has.</summary>
    public const double AttachmentPoints = 4.15;

    private static readonly SpamVerdict _clean = new SpamVerdict.Clean();

    public const double EmbedPoints = 4.15;
    public const double Threshold = 60.0;

    public const double PointsPerCharacter = 0.00625;
    public const double PointsPerLineBreak = 0.714;
    public const double PointsPerMention = 2.5;
    public const double DuplicatePoints = 10.0;

    [Pure]
    private static (SpamState, SpamVerdict) Scored(Option<SpamState> previous, MessageFacts facts)
    {
        var decayed = previous
            .Map(state => Math.Max(0, state.Points - (Elapsed(state, facts) * DecayRate)))
            .IfNone(0);
        var repeated =
            facts.ContentLength > 0
            && previous.Exists(state => state.LastContentHash == facts.ContentHash);
        var total = decayed + PointsOf(facts) + (repeated ? DuplicatePoints : 0);
        var at = previous
            .Map(state => state.At > facts.SentAt ? state.At : facts.SentAt)
            .IfNone(facts.SentAt);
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

/// <summary>A message's verdict.</summary>
public closed record SpamVerdict
{
    public sealed record Clean : SpamVerdict;

    /// <summary>Over the threshold. <paramref name="Points" /> are the total before the reset, for the span tag.</summary>
    public sealed record Spam(double Points) : SpamVerdict;

    /// <summary>This case as a <see cref="SpamVerdict" />.</summary>
    public SpamVerdict As() => this;
}

/// <summary>One member's points in one guild. Immutable: <see cref="SpamScore.Next" /> makes the next one.</summary>
public sealed record SpamState(
    double Points,
    MessageId LastMessage,
    int LastContentHash,
    DateTimeOffset At
);

/// <summary>
///     What the score needs from a message, copied by the shell. No Discord types.
/// </summary>
/// <param name="ContentHash">
///     The content's hash, not the content: enough to spot a repeat. <c>string.GetHashCode</c> is randomised per
///     process, so the hash means nothing outside it.
/// </param>
public sealed record MessageFacts(
    MessageId Id,
    DateTimeOffset SentAt,
    int ContentLength,
    int ContentHash,
    int LineBreaks,
    bool HasAttachments,
    int Embeds,
    int Mentions
);
