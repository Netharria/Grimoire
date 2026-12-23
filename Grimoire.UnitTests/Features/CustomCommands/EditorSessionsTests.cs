// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.CustomCommands.EditorFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

/// <summary>The open editors and pickers: one per moderator per server, for 30 minutes after the last change.</summary>
public sealed class EditorSessionsTests
{
    private static readonly HashMap<(GuildId, UserId), EditorSession> _none = [];
    private static readonly DateTimeOffset _at = CallFixture.At;

    private static EditorSession Editing(int token, GuildId? guild = null) =>
        new EditorSession.Editing(
            Draft() with
            {
                Token = FakeCommandDrafts.Token(token),
                Guild = guild ?? CallFixture.Guild,
            }
        );

    private static EditorSession Browsing(int token)
    {
        var command = Command("hello", "Hi");
        return new EditorSession.Browsing(
            VersionPick.New(
                FakeCommandDrafts.Token(token),
                Call(),
                new CommandVersion(command, 1),
                new VersionPage([new VersionEntry(command.CreatedAt, None, 1)], 1)
            )
        );
    }

    private static Option<EditorSession> Find(
        HashMap<(GuildId, UserId), EditorSession> sessions,
        int token,
        DateTimeOffset at,
        GuildId? guild = null
    ) =>
        EditorSessions.Find(
            sessions,
            guild ?? CallFixture.Guild,
            CallFixture.Moderator,
            FakeCommandDrafts.Token(token),
            at
        );

    [Fact]
    public void ASessionPut_IsFoundByItsToken() =>
        Find(EditorSessions.Put(_none, Editing(1), _at), 1, _at).IsSome.ShouldBeTrue();

    [Fact]
    public void AnotherToken_FindsNothing() =>
        Find(EditorSessions.Put(_none, Editing(1), _at), 2, _at).IsNone.ShouldBeTrue();

    [Fact]
    public void ANewerSession_ReplacesTheOlder_WhoseTokenExpires()
    {
        var sessions = EditorSessions.Put(
            EditorSessions.Put(_none, Editing(1), _at),
            Browsing(2),
            _at
        );

        Find(sessions, 1, _at).IsNone.ShouldBeTrue();
        Find(sessions, 2, _at).Case.ShouldBeOfType<EditorSession.Browsing>();
        sessions.Count.ShouldBe(1);

        Find(EditorSessions.Put(sessions, Editing(3), _at), 3, _at)
            .Case.ShouldBeOfType<EditorSession.Editing>();
    }

    [Fact]
    public void EachServer_HasItsOwnSession()
    {
        var other = new GuildId(99);
        var sessions = EditorSessions.Put(
            EditorSessions.Put(_none, Editing(1), _at),
            Editing(2, other),
            _at
        );

        Find(sessions, 1, _at).IsSome.ShouldBeTrue();
        Find(sessions, 2, _at, other).IsSome.ShouldBeTrue();
    }

    [Fact]
    public void ASession_ExpiresThirtyMinutesAfterItsLastChange()
    {
        var sessions = EditorSessions.Put(_none, Editing(1), _at);

        Find(sessions, 1, _at.AddMinutes(29).AddSeconds(59)).IsSome.ShouldBeTrue();
        Find(sessions, 1, _at.AddMinutes(30)).IsNone.ShouldBeTrue();
    }

    [Fact]
    public void Put_DropsExpiredSessions() =>
        EditorSessions
            .Put(
                EditorSessions.Put(_none, Editing(1, new GuildId(99)), _at),
                Editing(2),
                _at.AddHours(1)
            )
            .Count.ShouldBe(1);

    [Fact]
    public void Drop_RemovesOnlyTheSessionItsTokenNames()
    {
        var sessions = EditorSessions.Put(_none, Editing(2), _at);

        EditorSessions
            .Drop(sessions, CallFixture.Guild, CallFixture.Moderator, FakeCommandDrafts.Token(1))
            .Count.ShouldBe(1);
        EditorSessions
            .Drop(sessions, CallFixture.Guild, CallFixture.Moderator, FakeCommandDrafts.Token(2))
            .IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void ANewToken_IsEightBase36Characters() =>
        DraftToken.New().Value.ShouldMatch("^[0-9a-z]{8}$");
}
