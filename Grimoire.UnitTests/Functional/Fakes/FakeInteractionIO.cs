// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using LanguageExt;
using Unit = LanguageExt.Unit;

namespace Grimoire.UnitTests.Functional.Fakes;

/// <summary>Records each answer and refusal, in the shared <see cref="Journal" /> too; either can be told to fail.</summary>
public sealed class FakeInteractionIO(Journal journal) : IInteractionIO
{
    private readonly Atom<Seq<Answer>> _answers = Atom(Seq<Answer>());
    private readonly Atom<Seq<DiscordEmbed>> _refusals = Atom(Seq<DiscordEmbed>());

    public Seq<Answer> Answers => this._answers.Value;
    public Seq<DiscordEmbed> Refusals => this._refusals.Value;

    public Option<Error> AnswerFails { get; set; }
    public Option<Error> RefuseFails { get; set; }

    public IO<Unit> Answer(Answer answer) =>
        IO.lift(() =>
            {
                journal.Add("answer");
                this._answers.Swap(answers => answers.Add(answer));
                return unit;
            })
            .Bind(_ => this.AnswerFails.Match(IO.fail<Unit>, () => IO.pure(unit)));

    public IO<Unit> Refuse(DiscordEmbed embed) =>
        IO.lift(() =>
            {
                journal.Add("refuse");
                this._refusals.Swap(refusals => refusals.Add(embed));
                return unit;
            })
            .Bind(_ => this.RefuseFails.Match(IO.fail<Unit>, () => IO.pure(unit)));
}
