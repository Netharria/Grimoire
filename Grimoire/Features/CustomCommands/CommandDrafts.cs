// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Security.Cryptography;
using Grimoire.Functional.Boundary;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.CustomCommands;

public static class CommandDrafts<RT>
    where RT : Has<Eff<RT>, ICommandDraftsIO>
{
    public static Eff<RT, DraftToken> NewToken => Trait.Bind(drafts => drafts.NewToken);

    private static Eff<RT, ICommandDraftsIO> Trait => Has<Eff<RT>, RT, ICommandDraftsIO>.ask.As();

    public static Eff<RT, Option<EditorSession>> Get(
        GuildId guild,
        UserId editor,
        DraftToken token,
        DateTimeOffset now
    ) => Trait.Bind(drafts => drafts.Get(guild, editor, token, now));

    public static Eff<RT, Unit> Put(EditorSession session, DateTimeOffset now) =>
        Trait.Bind(drafts => drafts.Put(session, now));

    public static Eff<RT, Unit> Drop(EditorSession session) =>
        Trait.Bind(drafts => drafts.Drop(session.Guild, session.Editor, session.Token));
}

/// <summary>The editors and version pickers open now, in memory: a restart loses them.</summary>
public interface ICommandDraftsIO
{
    /// <summary>A new token for a session about to open.</summary>
    IO<DraftToken> NewToken { get; }

    IO<Option<EditorSession>> Get(
        GuildId guild,
        UserId editor,
        DraftToken token,
        DateTimeOffset now
    );

    IO<Unit> Put(EditorSession session, DateTimeOffset now);

    IO<Unit> Drop(GuildId guild, UserId editor, DraftToken token);
}

/// <summary>The live sessions: one <c>Atom</c> of a map, bounded by the moderators using the editor.</summary>
public sealed class LiveCommandDraftsIO : ICommandDraftsIO
{
    private readonly Atom<HashMap<(GuildId, UserId), EditorSession>> _sessions = Atom(
        HashMap<(GuildId, UserId), EditorSession>()
    );

    public IO<DraftToken> NewToken => IO.lift(DraftToken.New);

    public IO<Option<EditorSession>> Get(
        GuildId guild,
        UserId editor,
        DraftToken token,
        DateTimeOffset now
    ) => IO.lift(() => EditorSessions.Find(this._sessions.Value, guild, editor, token, now));

    public IO<Unit> Put(EditorSession session, DateTimeOffset now) =>
        IO.lift(() =>
        {
            this._sessions.Swap(sessions => EditorSessions.Put(sessions, session, now));
            return unit;
        });

    public IO<Unit> Drop(GuildId guild, UserId editor, DraftToken token) =>
        IO.lift(() =>
        {
            this._sessions.Swap(sessions => EditorSessions.Drop(sessions, guild, editor, token));
            return unit;
        });
}

/// <summary>Names one editor or version picker in its components' custom ids: eight base-36 characters.</summary>
public readonly record struct DraftToken(string Value)
{
    /// <summary>A new random token.</summary>
    public static DraftToken New() => new(RandomNumberGenerator.GetString(Characters, Length));

    public const int Length = 8;
    private const string Characters = "0123456789abcdefghijklmnopqrstuvwxyz";

    public override string ToString() => this.Value;
}

/// <summary>The open sessions, one per moderator per server. Pure.</summary>
public static class EditorSessions
{
    /// <summary>How long a session lasts after its last change.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    /// <summary>
    ///     The moderator's session, when it's the one <paramref name="token" /> names and it hasn't expired. The token
    ///     of a session replaced by a newer one finds nothing.
    /// </summary>
    [Pure]
    public static Option<EditorSession> Find(
        HashMap<(GuildId, UserId), EditorSession> sessions,
        GuildId guild,
        UserId editor,
        DraftToken token,
        DateTimeOffset now
    ) =>
        sessions
            .Find((guild, editor))
            .Filter(session => session.Token == token && !Expired(session, now));

    [Pure]
    public static bool Expired(EditorSession session, DateTimeOffset now) =>
        now - session.TouchedAt >= Lifetime;

    /// <summary>Keeps <paramref name="session" /> in place of the moderator's older one, and drops expired ones.</summary>
    [Pure]
    public static HashMap<(GuildId, UserId), EditorSession> Put(
        HashMap<(GuildId, UserId), EditorSession> sessions,
        EditorSession session,
        DateTimeOffset now
    ) =>
        sessions
            .Filter(open => !Expired(open, now))
            .AddOrUpdate((session.Guild, session.Editor), session);

    /// <summary>Removes the moderator's session if it's still the one <paramref name="token" /> names.</summary>
    [Pure]
    public static HashMap<(GuildId, UserId), EditorSession> Drop(
        HashMap<(GuildId, UserId), EditorSession> sessions,
        GuildId guild,
        UserId editor,
        DraftToken token
    ) =>
        sessions.Find((guild, editor)).Exists(session => session.Token == token)
            ? sessions.Remove((guild, editor))
            : sessions;
}

/// <summary>What a moderator has open for a server: an editor or a version picker, at most one of the two.</summary>
public closed record EditorSession
{
    public abstract DraftToken Token { get; }
    public abstract GuildId Guild { get; }
    public abstract UserId Editor { get; }

    /// <summary>When the moderator last changed it.</summary>
    public abstract DateTimeOffset TouchedAt { get; }

    public sealed record Editing(CommandDraft Draft) : EditorSession
    {
        public override DraftToken Token => this.Draft.Token;
        public override GuildId Guild => this.Draft.Guild;
        public override UserId Editor => this.Draft.Editor;
        public override DateTimeOffset TouchedAt => this.Draft.TouchedAt;
    }

    public sealed record Browsing(VersionPick Pick) : EditorSession
    {
        public override DraftToken Token => this.Pick.Token;
        public override GuildId Guild => this.Pick.Guild;
        public override UserId Editor => this.Pick.Editor;
        public override DateTimeOffset TouchedAt => this.Pick.TouchedAt;
    }

    /// <summary>This case as a <see cref="EditorSession" />.</summary>
    public EditorSession As() => this;
}

/// <summary>What the editor and the version picker answer alike: Cancel, and closing the message.</summary>
public static class SessionAnswers<RT>
    where RT : Has<Eff<RT>, ICommandDraftsIO>
{
    /// <summary>Cancel, on the editor or the version picker: the session dropped, the message closed.</summary>
    public static Eff<RT, Answer> Cancel(Interaction interaction, ModeratorCall call) =>
        CommandDrafts<RT>
            .Get(call.Guild, interaction.Invocation.User, TokenOf(interaction), call.At)
            .Bind(found =>
                found.Match(
                    session =>
                        CommandDrafts<RT>
                            .Drop(session)
                            .Map(_ =>
                                Close(
                                    session is EditorSession.Browsing
                                        ? "Nothing was restored."
                                        : "Nothing was saved."
                                )
                            ),
                    () => Eff<RT, Answer>.Pure(Close("Nothing was saved."))
                )
            );

    /// <summary>The session token in an interaction's custom id.</summary>
    public static DraftToken TokenOf(Interaction interaction) => new(interaction.Id.Token);

    /// <summary>The message closed with <paramref name="text" />.</summary>
    public static Answer Close(string text) => new Answer.Update(EditorView.Closed(text));

    /// <summary>Keeps <paramref name="draft" /> and redraws the editor with it.</summary>
    public static Eff<RT, Answer> Redraw(CommandDraft draft, ModeratorCall call) =>
        CommandDrafts<RT>
            .Put(new EditorSession.Editing(draft), call.At)
            .Map(_ => new Answer.Update(EditorView.Of(draft)).As());
}
