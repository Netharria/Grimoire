// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Ban;

/// <summary>The handoff as effects, for any runtime that has it.</summary>
public static class BanHandoff<RT>
    where RT : Has<Eff<RT>, IBanHandoffIO>
{
    public static Eff<RT, PendingBan> ExpectBan(GuildId guild, UserId user, BanClaim claim) =>
        Trait.Bind(handoff => handoff.ExpectBan(guild, user, claim));

    private static Eff<RT, IBanHandoffIO> Trait => Has<Eff<RT>, RT, IBanHandoffIO>.ask.As();

    public static Eff<RT, Option<PendingBan>> TakeBan(GuildId guild, UserId user) =>
        Trait.Bind(handoff => handoff.TakeBan(guild, user));

    public static Eff<RT, Unit> CancelBan(GuildId guild, UserId user) =>
        Trait.Bind(handoff => handoff.CancelBan(guild, user));

    public static Eff<RT, Unit> Recorded(PendingBan pending, SinId sin) =>
        Trait.Bind(handoff => handoff.Recorded(pending, sin));

    public static Eff<RT, Option<SinId>> AwaitRecorded(PendingBan pending, TimeSpan timeout) =>
        Trait.Bind(handoff => handoff.AwaitRecorded(pending, timeout));

    public static Eff<RT, Unit> ExpectUnban(GuildId guild, UserId user, ModeratorId moderator) =>
        Trait.Bind(handoff => handoff.ExpectUnban(guild, user, moderator));

    public static Eff<RT, Option<ModeratorId>> TakeUnban(GuildId guild, UserId user) =>
        Trait.Bind(handoff => handoff.TakeUnban(guild, user));

    public static Eff<RT, Unit> CancelUnban(GuildId guild, UserId user) =>
        Trait.Bind(handoff => handoff.CancelUnban(guild, user));
}

/// <summary>
///     Where <c>/Ban</c> and <c>/Unban</c> leave who asked, for the ban events to take. The events are the only writers
///     of ban sins. In memory, per instance.
/// </summary>
public interface IBanHandoffIO
{
    IO<PendingBan> ExpectBan(GuildId guild, UserId user, BanClaim claim);

    /// <summary>The claim, removed; None when there's none or it's over 2 minutes old.</summary>
    IO<Option<PendingBan>> TakeBan(GuildId guild, UserId user);

    IO<Unit> CancelBan(GuildId guild, UserId user);

    /// <summary>Wakes the command waiting on <paramref name="pending" />.</summary>
    IO<Unit> Recorded(PendingBan pending, SinId sin);

    /// <summary>The sin's id once the event records it, or None after <paramref name="timeout" />.</summary>
    IO<Option<SinId>> AwaitRecorded(PendingBan pending, TimeSpan timeout);

    IO<Unit> ExpectUnban(GuildId guild, UserId user, ModeratorId moderator);

    IO<Option<ModeratorId>> TakeUnban(GuildId guild, UserId user);

    IO<Unit> CancelUnban(GuildId guild, UserId user);
}

/// <summary>The live handoff: one table per direction, over <c>AtomHashMap</c>.</summary>
public sealed class LiveBanHandoffIO(TimeProvider time) : IBanHandoffIO
{
    private readonly HandoffTable<PendingBan> _bans = new(time);
    private readonly HandoffTable<ModeratorId> _unbans = new(time);

    public IO<PendingBan> ExpectBan(GuildId guild, UserId user, BanClaim claim) =>
        IO.lift(() =>
        {
            var pending = new PendingBan(claim);
            this._bans.Expect(guild, user, pending);
            return pending;
        });

    public IO<Option<PendingBan>> TakeBan(GuildId guild, UserId user) =>
        IO.lift(() => this._bans.Take(guild, user));

    public IO<Unit> CancelBan(GuildId guild, UserId user) =>
        IO.lift(() => this._bans.Cancel(guild, user));

    public IO<Unit> Recorded(PendingBan pending, SinId sin) =>
        IO.lift(() =>
        {
            pending.MarkRecorded(sin);
            return unit;
        });

    public IO<Option<SinId>> AwaitRecorded(PendingBan pending, TimeSpan timeout) =>
        IO.liftAsync(env => pending.WaitAsync(timeout, env.Token));

    public IO<Unit> ExpectUnban(GuildId guild, UserId user, ModeratorId moderator) =>
        IO.lift(() =>
        {
            this._unbans.Expect(guild, user, moderator);
            return unit;
        });

    public IO<Option<ModeratorId>> TakeUnban(GuildId guild, UserId user) =>
        IO.lift(() => this._unbans.Take(guild, user));

    public IO<Unit> CancelUnban(GuildId guild, UserId user) =>
        IO.lift(() => this._unbans.Cancel(guild, user));
}

/// <summary>A claim the command is waiting on. Only the handoff makes one.</summary>
public sealed class PendingBan
{
    private readonly TaskCompletionSource<SinId> _recorded = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    internal PendingBan(BanClaim claim)
    {
        this.Claim = claim;
    }

    public BanClaim Claim { get; }

    internal void MarkRecorded(SinId sin) => this._recorded.TrySetResult(sin);

    internal async Task<Option<SinId>> WaitAsync(TimeSpan timeout, CancellationToken token)
    {
        try
        {
            return await this._recorded.Task.WaitAsync(timeout, token);
        }
        catch (TimeoutException)
        {
            return None;
        }
    }
}

/// <summary>
///     What <c>/Ban</c> knew that Discord's ban event doesn't: who asked, why, when, and whether the DM arrived. The
///     event takes it and records the sin with it.
/// </summary>
public sealed record BanClaim(
    ModeratorId Moderator,
    Option<ModerationReason> Reason,
    DateTimeOffset At,
    DirectMessageOutcome Dm
);

/// <summary>Who asked, per guild and user, until the event takes it. An entry older than 2 minutes lost its event.</summary>
internal sealed class HandoffTable<T>(TimeProvider time)
{
    /// <summary>The age at which an entry counts as having lost its event: <see cref="Take" /> ignores it.</summary>
    private static readonly TimeSpan _maxAge = TimeSpan.FromMinutes(2);

    private readonly AtomHashMap<(GuildId, UserId), (T Value, DateTimeOffset At)> _entries =
        AtomHashMap<(GuildId, UserId), (T Value, DateTimeOffset At)>();

    /// <summary>How many entries the table holds, stale ones included.</summary>
    internal int Count => this._entries.Count;

    /// <summary>Adds the entry, and drops any entry old enough to have lost its event.</summary>
    public void Expect(GuildId guild, UserId user, T value)
    {
        var now = time.GetUtcNow();
        this._entries.Swap(entries =>
            entries
                .Filter(entry => now - entry.At < _maxAge)
                .AddOrUpdate((guild, user), (value, now))
        );
    }

    /// <summary>Removes and returns the entry in one atomic swap, so two events can't both take it.</summary>
    public Option<T> Take(GuildId guild, UserId user)
    {
        Option<(T Value, DateTimeOffset At)> taken = None;
        this._entries.SwapKey((guild, user), current =>
        {
            taken = current;
            return None;
        });
        return taken
            .Filter(entry => time.GetUtcNow() - entry.At < _maxAge)
            .Map(entry => entry.Value);
    }

    public Unit Cancel(GuildId guild, UserId user)
    {
        this._entries.Remove((guild, user));
        return unit;
    }
}
