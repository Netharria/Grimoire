// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Shared;
using LanguageExt;
using Unit = LanguageExt.Unit;

namespace Grimoire.UnitTests.Functional.Fakes;

/// <summary>
///     The thread lock index over the live one, with every call in the shared <see cref="Journal" /> as
///     <c>index Name</c>. <see cref="Has" /> loads a guild without a query.
/// </summary>
public sealed class FakeThreadLocks(Journal journal) : IThreadLockIO
{
    private readonly LiveThreadLockIO _index = new();

    public IO<Option<bool>> Enforces(GuildId guild, ChannelId thread, DateTimeOffset now) =>
        this.Logged("Enforces", this._index.Enforces(guild, thread, now));

    public IO<Unit> Load(GuildId guild, Seq<(ChannelId Thread, DateTimeOffset End)> locks) =>
        this.Logged("Load", this._index.Load(guild, locks));

    public IO<Unit> Add(GuildId guild, ChannelId thread, DateTimeOffset end) =>
        this.Logged("Add", this._index.Add(guild, thread, end));

    public IO<Unit> Remove(GuildId guild, ChannelId thread) =>
        this.Logged("Remove", this._index.Remove(guild, thread));

    /// <summary>The guild as loaded, with these locks; nothing journalled.</summary>
    public FakeThreadLocks Has(GuildId guild, params (ChannelId Thread, DateTimeOffset End)[] locks)
    {
        this._index.Load(guild, toSeq(locks)).Run();
        return this;
    }

    /// <summary>What the index says now, without journalling; None when the guild isn't loaded.</summary>
    public Option<bool> Says(GuildId guild, ChannelId thread, DateTimeOffset now) =>
        this._index.Enforces(guild, thread, now).Run();

    private IO<A> Logged<A>(string name, IO<A> call) =>
        IO.lift(() => journal.Add($"index {name}")).Bind(_ => call);
}

/// <summary>The bot deletion handoff over the live one, on the test's clock, journalled as <c>deletions Name</c>.</summary>
public sealed class FakeBotDeletions(Journal journal, FakeClock clock) : IBotDeletionIO
{
    private readonly LiveBotDeletionIO _handoff = new(new ClockTime(clock));

    public IO<Unit> Expect(Seq<MessageId> messages, BotDeletion reason) =>
        this.Logged("Expect", this._handoff.Expect(messages, reason));

    public IO<Option<BotDeletion>> Take(MessageId message) =>
        this.Logged("Take", this._handoff.Take(message));

    public IO<Option<BotDeletion>> TakeAny(Seq<MessageId> messages) =>
        this.Logged("TakeAny", this._handoff.TakeAny(messages));

    public IO<Unit> ExpectReaction(ReactionKey key) =>
        this.Logged("ExpectReaction", this._handoff.ExpectReaction(key));

    public IO<bool> TakeReaction(ReactionKey key) =>
        this.Logged("TakeReaction", this._handoff.TakeReaction(key));

    private IO<A> Logged<A>(string name, IO<A> call) =>
        IO.lift(() => journal.Add($"deletions {name}")).Bind(_ => call);

    private sealed class ClockTime(FakeClock clock) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => clock.Now;
    }
}
