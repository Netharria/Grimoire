// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared;

/// <summary>Why the bot deleted a message (Q15). The delete log names it.</summary>
public enum BotDeletionReason
{
    /// <summary>Posted in a locked thread (spec 3.5).</summary>
    ThreadLocked,

    /// <summary>Caught by the spam filter (spec 3.7).</summary>
    Spam
}

/// <summary>
///     The bot's own deletes, handed to the delete log (Q15, HOT-4 part 2; spec 3.5, section 2.6), as
///     <c>BanHandoff</c> hands a ban to its event. The deleting code expects the message before the delete, so the
///     gateway event can't arrive first; the delete log takes it, and then skips PluralKit and the audit log and
///     records the bot as the deleter. In memory: one instance holds every event of a guild.
/// </summary>
public interface IBotDeletionIO
{
    IO<Unit> Expect(MessageId message, BotDeletionReason reason);

    /// <summary>The reason, removed; None when there's none, or it's over a minute old (its delete failed).</summary>
    IO<Option<BotDeletionReason>> Take(MessageId message);
}

/// <summary>The live handoff: an <see cref="AtomHashMap{K,V}" /> of message ids to why and when (C6).</summary>
public sealed class LiveBotDeletionIO(TimeProvider time) : IBotDeletionIO
{
    /// <summary>A delete's event comes within seconds; an entry older than this belongs to a delete that failed.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(1);

    private readonly AtomHashMap<MessageId, (BotDeletionReason Reason, DateTimeOffset At)> _expected =
        AtomHashMap<MessageId, (BotDeletionReason, DateTimeOffset)>();

    public IO<Unit> Expect(MessageId message, BotDeletionReason reason) =>
        IO.lift(() =>
        {
            var now = time.GetUtcNow();
            this._expected.Swap(expected => expected
                .Filter(entry => now - entry.At < MaxAge)
                .AddOrUpdate(message, (reason, now)));
            return unit;
        });

    public IO<Option<BotDeletionReason>> Take(MessageId message) =>
        IO.lift(() =>
        {
            var found = this._expected.Find(message);
            this._expected.Remove(message);
            var now = time.GetUtcNow();
            return found.Filter(entry => now - entry.At < MaxAge).Map(entry => entry.Reason);
        });
}

public static class BotDeletions<RT> where RT : Has<Eff<RT>, IBotDeletionIO>
{
    private static Eff<RT, IBotDeletionIO> Trait => Has<Eff<RT>, RT, IBotDeletionIO>.ask.As();

    public static Eff<RT, Unit> Expect(MessageId message, BotDeletionReason reason) =>
        Trait.Bind(handoff => handoff.Expect(message, reason).As());
}
