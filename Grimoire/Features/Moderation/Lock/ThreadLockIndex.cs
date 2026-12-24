// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>"Is this thread locked?" for the enforcement, and the writers' updates.</summary>
public static class ThreadLocks<RT>
    where RT : Has<Eff<RT>, IThreadLockIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>
    ///     Answers from memory; the guild's first ask since startup loads its locks once. A failed load is
    ///     <c>Unavailable</c>, and the next message tries again.
    /// </summary>
    public static Eff<RT, bool> Enforces(GuildId guild, ChannelId thread, DateTimeOffset now) =>
        from known in Trait.Bind(index => index.Enforces(guild, thread, now).As())
        from answer in known.Match(Eff<RT, bool>.Pure, () =>
            from rows in Db<RT>.Query<LockSql.LockedThreadRecord>(
                LockSql.ThreadsInForce(guild, now)
            )
            from _ in Trait.Bind(index =>
                index.Load(guild, rows.Map(row => (row.ChannelId, row.EndTime))).As()
            )
            from loaded in Trait.Bind(index => index.Enforces(guild, thread, now).As())
            select loaded.IfNone(false)
        )
        select answer;

    private static Eff<RT, IThreadLockIO> Trait => Has<Eff<RT>, RT, IThreadLockIO>.ask.As();

    public static Eff<RT, Unit> Add(GuildId guild, ChannelId thread, DateTimeOffset end) =>
        Trait.Bind(index => index.Add(guild, thread, end).As());

    public static Eff<RT, Unit> Remove(GuildId guild, ChannelId thread) =>
        Trait.Bind(index => index.Remove(guild, thread).As());
}

/// <summary>
///     The locked threads of each guild and when each lock ends. In memory; the database is the record. Every writer
///     (<c>/Lock</c>, <c>/Unlock</c>, the processor) updates it.
/// </summary>
public interface IThreadLockIO
{
    /// <summary>Whether the thread's lock is in force at <paramref name="now" />; None until the guild is loaded.</summary>
    IO<Option<bool>> Enforces(GuildId guild, ChannelId thread, DateTimeOffset now);

    /// <summary>The guild's locks from the database. Changes made while it loaded are applied on top.</summary>
    IO<Unit> Load(GuildId guild, Seq<(ChannelId Thread, DateTimeOffset End)> locks);

    IO<Unit> Add(GuildId guild, ChannelId thread, DateTimeOffset end);

    IO<Unit> Remove(GuildId guild, ChannelId thread);
}

/// <summary>The live index: one <see cref="AtomHashMap{K,V}" /> of guilds.</summary>
public sealed class LiveThreadLockIO : IThreadLockIO
{
    private readonly AtomHashMap<GuildId, GuildThreadLocks> _guilds = AtomHashMap<
        GuildId,
        GuildThreadLocks
    >();

    public IO<Option<bool>> Enforces(GuildId guild, ChannelId thread, DateTimeOffset now) =>
        IO.lift(() => GuildThreadLocks.Enforces(this._guilds.Find(guild), thread, now));

    public IO<Unit> Load(GuildId guild, Seq<(ChannelId Thread, DateTimeOffset End)> locks) =>
        this.Change(guild, entry => GuildThreadLocks.Load(entry, locks));

    private IO<Unit> Change(
        GuildId guild,
        Func<Option<GuildThreadLocks>, GuildThreadLocks> change
    ) =>
        IO.lift(() =>
        {
            this._guilds.AddOrUpdate(guild, existing => change(Some(existing)), () => change(None));
            return unit;
        });

    public IO<Unit> Add(GuildId guild, ChannelId thread, DateTimeOffset end) =>
        this.Change(guild, entry => GuildThreadLocks.Add(entry, thread, end));

    public IO<Unit> Remove(GuildId guild, ChannelId thread) =>
        this.Change(guild, entry => GuildThreadLocks.Remove(entry, thread));
}

/// <summary>
///     One guild's entry in the index. Pure. A guild is <see cref="Loading" /> until its first load, and keeps the
///     changes made meanwhile, so a lock recorded while the load's query ran isn't lost when the load lands.
/// </summary>
public closed record GuildThreadLocks
{
    /// <summary>A lock stops being enforced at its end, without waiting for the processor's tick.</summary>
    [Pure]
    public static Option<bool> Enforces(
        Option<GuildThreadLocks> entry,
        ChannelId thread,
        DateTimeOffset now
    ) =>
        entry.Bind(locks =>
            locks is Loaded loaded ? Some(loaded.Locks.Find(thread).Exists(end => end > now)) : None
        );

    [Pure]
    public static GuildThreadLocks Load(
        Option<GuildThreadLocks> entry,
        Seq<(ChannelId Thread, DateTimeOffset End)> rows
    ) =>
        entry.Match(
            existing =>
                existing switch
                {
                    Loaded => existing,
                    Loading loading => new Loaded(
                        loading
                            .Added.AsIterable()
                            .Aggregate(
                                rows.Fold(HashMap<ChannelId, DateTimeOffset>(), (map, row) =>
                                    loading.Removed.Contains(row.Thread)
                                        ? map
                                        : map.AddOrUpdate(row.Thread, row.End)
                                ),
                                (map, added) => map.AddOrUpdate(added.Key, added.Value)
                            )
                    ),
                },
            () => Load(Some<GuildThreadLocks>(Loading.Empty), rows)
        );

    [Pure]
    public static GuildThreadLocks Add(
        Option<GuildThreadLocks> entry,
        ChannelId thread,
        DateTimeOffset end
    ) =>
        entry.IfNone(Loading.Empty) switch
        {
            Loaded loaded => new Loaded(loaded.Locks.AddOrUpdate(thread, end)),
            Loading loading => new Loading(
                loading.Added.AddOrUpdate(thread, end),
                loading.Removed.Remove(thread)
            ),
        };

    [Pure]
    public static GuildThreadLocks Remove(Option<GuildThreadLocks> entry, ChannelId thread) =>
        entry.IfNone(Loading.Empty) switch
        {
            Loaded loaded => new Loaded(loaded.Locks.Remove(thread)),
            Loading loading => new Loading(
                loading.Added.Remove(thread),
                loading.Removed.AddOrUpdate(thread)
            ),
        };

    public sealed record Loaded(HashMap<ChannelId, DateTimeOffset> Locks) : GuildThreadLocks;

    public sealed record Loading(
        HashMap<ChannelId, DateTimeOffset> Added,
        LanguageExt.HashSet<ChannelId> Removed
    ) : GuildThreadLocks
    {
        public static Loading Empty { get; } =
            new(HashMap<ChannelId, DateTimeOffset>(), LanguageExt.HashSet<ChannelId>.Empty);
    }

    /// <summary>This case as a <see cref="GuildThreadLocks" />.</summary>
    public GuildThreadLocks As() => this;
}
