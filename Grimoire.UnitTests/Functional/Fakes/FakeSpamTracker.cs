// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.SpamFilter;
using LanguageExt;

namespace Grimoire.UnitTests.Functional.Fakes;

/// <summary>
///     The spam tracker (spec 3.7): the live one, unless told a verdict with <see cref="Says" />. Journalled as
///     <c>spam Score</c>.
/// </summary>
public sealed class FakeSpamTracker(Journal journal) : ISpamTrackerIO
{
    private Option<SpamVerdict> _verdict;

    public LiveSpamTrackerIO Live { get; } = new();

    /// <summary>Every message from now on gets <paramref name="verdict" />.</summary>
    public FakeSpamTracker Says(SpamVerdict verdict)
    {
        this._verdict = verdict;
        return this;
    }

    public IO<SpamVerdict> Score(SpamKey key, MessageFacts facts) =>
        IO.lift(() => journal.Add("spam Score")).Bind(_ => this._verdict.Match(
            Some: IO.pure,
            None: () => this.Live.Score(key, facts)));
}
