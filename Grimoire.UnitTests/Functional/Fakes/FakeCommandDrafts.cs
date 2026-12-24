// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;
using Unit = LanguageExt.Unit;

namespace Grimoire.UnitTests.Functional.Fakes;

/// <summary>The live session store, with tokens handed out in order: <c>token001</c>, <c>token002</c>, …</summary>
public sealed class FakeCommandDrafts : ICommandDraftsIO
{
    private readonly LiveCommandDraftsIO _live = new();
    private int _issued;

    /// <summary>The token the next session gets.</summary>
    public DraftToken Next => Token(this._issued + 1);

    public IO<DraftToken> NewToken => IO.lift(() => Token(Interlocked.Increment(ref this._issued)));

    public IO<Option<EditorSession>> Get(
        GuildId guild,
        UserId editor,
        DraftToken token,
        DateTimeOffset now
    ) => this._live.Get(guild, editor, token, now);

    public IO<Unit> Put(EditorSession session, DateTimeOffset now) => this._live.Put(session, now);

    public IO<Unit> Drop(GuildId guild, UserId editor, DraftToken token) =>
        this._live.Drop(guild, editor, token);

    /// <summary>The session open now for the moderator, whatever its token.</summary>
    public Option<EditorSession> Of(
        GuildId guild,
        UserId editor,
        DraftToken token,
        DateTimeOffset now
    ) => this._live.Get(guild, editor, token, now).Run();

    public static DraftToken Token(int number) => new($"token{number:000}");
}
