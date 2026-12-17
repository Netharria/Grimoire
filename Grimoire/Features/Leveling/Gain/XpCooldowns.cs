// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Leveling.Gain;

/// <summary>A member of a guild, as the XP cooldown knows them.</summary>
public readonly record struct XpMember(GuildId Guild, UserId User);

/// <summary>Each member's XP cooldown, in memory.</summary>
public interface IXpCooldownIO
{
    /// <summary>
    ///     Takes the member's next gain if their cooldown has passed, and starts one that ends at
    ///     <paramref name="until" />, atomically. False while the member is still cooling down.
    /// </summary>
    IO<bool> Claim(XpMember member, DateTimeOffset now, DateTimeOffset until);
}

/// <summary>The members cooling down, and when the map was last pruned.</summary>
public sealed record CoolingMembers(HashMap<XpMember, DateTimeOffset> Until, DateTimeOffset PrunedAt)
{
    public static readonly CoolingMembers Empty = new(HashMap<XpMember, DateTimeOffset>(), DateTimeOffset.MinValue);
}

/// <summary>The cooldown's decisions. Pure.</summary>
public static class Cooldown
{
    /// <summary>The least time between two prunes of the whole map.</summary>
    public static readonly TimeSpan PruneEvery = TimeSpan.FromMinutes(1);

    /// <summary>
    ///     Claimed when the member has no cooldown or theirs has ended by <paramref name="now" />; the member's
    ///     cooldown then ends at <paramref name="until" />. Otherwise nothing changes.
    /// </summary>
    [Pure]
    public static (CoolingMembers Next, bool Claimed) Claim(CoolingMembers cooling, XpMember member,
        DateTimeOffset now, DateTimeOffset until) =>
        cooling.Until.Find(member).Exists(ends => ends > now)
            ? (cooling, false)
            : (Pruned(cooling with { Until = cooling.Until.AddOrUpdate(member, until) }, now), true);

    /// <summary>Drops the ended cooldowns once <see cref="PruneEvery" /> has passed.</summary>
    [Pure]
    public static CoolingMembers Pruned(CoolingMembers cooling, DateTimeOffset now) =>
        now - cooling.PrunedAt < PruneEvery
            ? cooling
            : new CoolingMembers(cooling.Until.Filter(ends => ends > now), now);
}

/// <summary>
///     The live cooldowns: one <see cref="Atom{A}" /> over every member, updated by the pure
///     <see cref="Cooldown.Claim" />. Of two messages from one member handled at once, only one claims.
/// </summary>
public sealed class LiveXpCooldownIO : IXpCooldownIO
{
    private readonly Atom<CoolingMembers> _cooling = Atom(CoolingMembers.Empty);

    /// <summary>How many members are in the map, for the <c>grimoire.xp.cooling</c> gauge.</summary>
    public int Cooling => this._cooling.Value.Until.Count;

    /// <inheritdoc />
    /// <remarks><c>Swap</c> may run the function more than once; the answer of the run that's kept is returned.</remarks>
    public IO<bool> Claim(XpMember member, DateTimeOffset now, DateTimeOffset until) =>
        IO.lift(() =>
        {
            var claimed = false;
            this._cooling.Swap(cooling =>
            {
                var (next, won) = Cooldown.Claim(cooling, member, now, until);
                claimed = won;
                return next;
            });
            return claimed;
        });
}

public static class XpCooldowns<RT> where RT : Has<Eff<RT>, IXpCooldownIO>
{
    private static Eff<RT, IXpCooldownIO> Trait => Has<Eff<RT>, RT, IXpCooldownIO>.ask.As();

    public static Eff<RT, bool> Claim(XpMember member, DateTimeOffset now, DateTimeOffset until) =>
        Trait.Bind(cooldowns => cooldowns.Claim(member, now, until).As());
}
