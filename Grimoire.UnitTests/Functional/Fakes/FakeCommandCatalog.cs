// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;
using Unit = LanguageExt.Unit;

namespace Grimoire.UnitTests.Functional.Fakes;

/// <summary>
///     Each server's commands in memory, with every call in the shared <see cref="Journal" /> as <c>catalog Name</c>.
///     A read fails with <see cref="Fails" /> when it is set.
/// </summary>
public sealed class FakeCommandCatalog(Journal journal) : ICommandCatalogIO
{
    private readonly Atom<HashMap<GuildId, Seq<LearnedCommand>>> _commands = Atom(
        HashMap<GuildId, Seq<LearnedCommand>>()
    );

    private readonly Atom<Seq<GuildId>> _forgotten = Atom(Seq<GuildId>());

    public Option<Error> Fails { get; set; }

    /// <summary>The servers whose catalog a write dropped, in order.</summary>
    public Seq<GuildId> Forgotten => this._forgotten.Value;

    public IO<Catalog> Get(GuildId guild) =>
        IO.lift(() => journal.Add("catalog Get"))
            .Bind(_ =>
                this.Fails.Match(IO.fail<Catalog>, () =>
                    IO.pure(Catalog.Of(this._commands.Value.Find(guild).IfNone([]), 0))
                )
            );

    public IO<Unit> Forget(GuildId guild) =>
        IO.lift(() =>
        {
            journal.Add("catalog Forget");
            this._forgotten.Swap(forgotten => forgotten.Add(guild));
            return unit;
        });

    /// <summary>The server has these commands.</summary>
    public FakeCommandCatalog Has(GuildId guild, params LearnedCommand[] commands)
    {
        this._commands.Swap(known => known.AddOrUpdate(guild, toSeq(commands)));
        return this;
    }
}
