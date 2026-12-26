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

public static class BotDeletions<RT>
    where RT : Has<Eff<RT>, IBotDeletionIO>
{
    public static Eff<RT, Unit> Expect(MessageId message, BotDeletion reason) =>
        Expect([message], reason);

    public static Eff<RT, Unit> Expect(Seq<MessageId> messages, BotDeletion reason) =>
        Trait.Bind(handoff => handoff.Expect(messages, reason).As());

    private static Eff<RT, IBotDeletionIO> Trait => Has<Eff<RT>, RT, IBotDeletionIO>.ask.As();

    /// <summary>Why the bot deleted the message, removed; None when the bot didn't say it would.</summary>
    public static Eff<RT, Option<BotDeletion>> Take(MessageId message) =>
        Trait.Bind(handoff => handoff.Take(message).As());

    /// <summary>Why the bot deleted any of the messages, all of them removed; None when it announced none.</summary>
    public static Eff<RT, Option<BotDeletion>> TakeAny(Seq<MessageId> messages) =>
        Trait.Bind(handoff => handoff.TakeAny(messages).As());

    /// <summary>Announces a reaction the bot is about to remove, so its removal isn't logged as a member's.</summary>
    public static Eff<RT, Unit> ExpectReaction(ReactionKey key) =>
        Trait.Bind(handoff => handoff.ExpectReaction(key).As());

    /// <summary>Whether the bot announced removing this reaction; the announcement is removed.</summary>
    public static Eff<RT, bool> TakeReaction(ReactionKey key) =>
        Trait.Bind(handoff => handoff.TakeReaction(key).As());
}

/// <summary>
///     The bot's own deletes, handed to the delete log. The deleting code expects the message before the delete; the
///     delete log takes it, and then skips PluralKit and the audit log and records the bot as the deleter. In
///     memory: one instance holds every event of a guild.
/// </summary>
public interface IBotDeletionIO
{
    IO<Unit> Expect(Seq<MessageId> messages, BotDeletion reason);

    /// <summary>The reason, removed; None when there's none, or it's over a minute old (its delete failed).</summary>
    IO<Option<BotDeletion>> Take(MessageId message);

    /// <summary>
    ///     Every one of the messages removed, and the reason of the first that has one under a minute old; None when
    ///     none has.
    /// </summary>
    IO<Option<BotDeletion>> TakeAny(Seq<MessageId> messages);

    /// <summary>The bot is about to remove this reaction.</summary>
    IO<Unit> ExpectReaction(ReactionKey key);

    /// <summary>True, and removed, when the bot said it would remove this reaction under a minute ago.</summary>
    IO<bool> TakeReaction(ReactionKey key);
}

/// <summary>The live handoff: an <see cref="AtomHashMap{K,V}" /> of message ids to why and when.</summary>
public sealed class LiveBotDeletionIO(TimeProvider time) : IBotDeletionIO
{
    /// <summary>How long an expected delete is kept; an older entry is treated as a delete that failed.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(1);

    private readonly AtomHashMap<MessageId, (BotDeletion Reason, DateTimeOffset At)> _expected =
        AtomHashMap<MessageId, (BotDeletion, DateTimeOffset)>();

    private readonly AtomHashMap<ReactionKey, DateTimeOffset> _reactions = AtomHashMap<
        ReactionKey,
        DateTimeOffset
    >();

    public IO<Unit> Expect(Seq<MessageId> messages, BotDeletion reason) =>
        IO.lift(() =>
        {
            var now = time.GetUtcNow();
            this._expected.Swap(expected =>
                messages.Fold(expected.Filter(entry => now - entry.At < MaxAge), (kept, message) =>
                    kept.AddOrUpdate(message, (reason, now))
                )
            );
            return unit;
        });

    public IO<Option<BotDeletion>> Take(MessageId message) => this.TakeAny([message]);

    public IO<Option<BotDeletion>> TakeAny(Seq<MessageId> messages) =>
        IO.lift(() =>
        {
            Seq<(BotDeletion Reason, DateTimeOffset At)> found = [];
            this._expected.Swap(expected =>
            {
                found = messages.Choose(message => expected.Find(message)).Strict();
                return expected.RemoveRange(messages);
            });
            var now = time.GetUtcNow();
            return found.Filter(entry => now - entry.At < MaxAge).Map(entry => entry.Reason).Head;
        });

    public IO<Unit> ExpectReaction(ReactionKey key) =>
        IO.lift(() =>
        {
            var now = time.GetUtcNow();
            this._reactions.Swap(expected =>
                expected.Filter(at => now - at < MaxAge).AddOrUpdate(key, now)
            );
            return unit;
        });

    public IO<bool> TakeReaction(ReactionKey key) =>
        IO.lift(() =>
        {
            var found = this._reactions.Find(key);
            this._reactions.Remove(key);
            var now = time.GetUtcNow();
            return found.Exists(at => now - at < MaxAge);
        });
}

/// <summary>Why the bot deleted a message. The delete log names it.</summary>
public closed record BotDeletion
{
    /// <summary>Posted in a locked thread.</summary>
    public sealed record ThreadLocked : BotDeletion;

    /// <summary>Caught by the spam filter.</summary>
    public sealed record Spam : BotDeletion;

    /// <summary>Deleted by <c>/Purge</c>, run by <paramref name="By" />.</summary>
    public sealed record Purged(UserId By) : BotDeletion;

    /// <summary>This case as a <see cref="BotDeletion" />.</summary>
    public BotDeletion As() => this;
}
