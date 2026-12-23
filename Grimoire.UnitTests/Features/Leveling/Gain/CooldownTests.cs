// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Leveling;
using Grimoire.Features.Leveling.Gain;

namespace Grimoire.UnitTests.Features.Leveling.Gain;

/// <summary>The in-memory XP cooldown.</summary>
public sealed class CooldownTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly XpMember _member = new(new GuildId(1), new UserId(2));
    private static readonly XpMember _other = new(new GuildId(1), new UserId(3));
    private static readonly TimeSpan _period = TimeSpan.FromMinutes(3);

    private static CoolingMembers Cooling(
        params (XpMember Member, DateTimeOffset Until)[] members
    ) => new(toHashMap(members), _now);

    [Fact]
    public void AMemberWithNoCooldown_Claims()
    {
        var (next, claimed) = Cooldown.Claim(CoolingMembers.Empty, _member, _now, _now + _period);

        claimed.ShouldBeTrue();
        next.Until.Find(_member).ShouldBe(Some(_now + _period));
    }

    [Fact]
    public void AMemberWhoseCooldownHasEnded_Claims() =>
        Cooldown
            .Claim(Cooling((_member, _now)), _member, _now, _now + _period)
            .Claimed.ShouldBeTrue();

    [Fact]
    public void AMemberStillCooling_DoesNotClaim_AndNothingChanges()
    {
        var cooling = Cooling((_member, _now.AddSeconds(1)));

        var (next, claimed) = Cooldown.Claim(cooling, _member, _now, _now + _period);

        claimed.ShouldBeFalse();
        next.ShouldBe(cooling);
    }

    [Fact]
    public void OtherMembers_DoNotShareACooldown() =>
        Cooldown
            .Claim(Cooling((_other, _now.AddMinutes(1))), _member, _now, _now + _period)
            .Claimed.ShouldBeTrue();

    [Fact]
    public void OfTwoClaimsAtOnce_TheSecondLoses()
    {
        var (first, won) = Cooldown.Claim(CoolingMembers.Empty, _member, _now, _now + _period);
        var (_, second) = Cooldown.Claim(first, _member, _now, _now + _period);

        won.ShouldBeTrue();
        second.ShouldBeFalse();
    }

    [Fact]
    public void EndedCooldowns_ArePruned_OnceAMinuteHasPassed()
    {
        var cooling = new CoolingMembers(toHashMap([(_other, _now.AddSeconds(30))]), _now);
        var later = _now + Cooldown.PruneEvery;

        Cooldown
            .Pruned(cooling, later)
            .ShouldBe(new CoolingMembers(HashMap<XpMember, DateTimeOffset>(), later));
    }

    [Fact]
    public void ACooldownEndingAtThePrune_IsPruned()
    {
        var later = _now + Cooldown.PruneEvery;
        var cooling = new CoolingMembers(toHashMap([(_other, later)]), _now);

        Cooldown.Pruned(cooling, later).Until.IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void RunningCooldowns_AreKept_WhenPruning()
    {
        var later = _now + Cooldown.PruneEvery;
        var cooling = new CoolingMembers(toHashMap([(_other, later.AddSeconds(1))]), _now);

        Cooldown.Pruned(cooling, later).Until.Find(_other).ShouldBe(Some(later.AddSeconds(1)));
    }

    [Fact]
    public void WithinAMinuteOfTheLastPrune_NothingIsPruned()
    {
        var cooling = new CoolingMembers(toHashMap([(_other, _now.AddSeconds(-30))]), _now);

        Cooldown.Pruned(cooling, _now.AddSeconds(59)).ShouldBe(cooling);
    }

    [Fact]
    public async Task TheLiveMap_ClaimsOnce_AndCountsWhoIsCooling()
    {
        var live = new LiveXpCooldownIO();

        (
            await live.Claim(_member, _now, _now + _period)
                .RunAsync(TestContext.Current.CancellationToken)
        ).ShouldBeTrue();
        (
            await live.Claim(_member, _now.AddMinutes(1), _now + _period)
                .RunAsync(TestContext.Current.CancellationToken)
        ).ShouldBeFalse();
        (
            await live.Claim(_member, _now + _period, _now + (_period * 2))
                .RunAsync(TestContext.Current.CancellationToken)
        ).ShouldBeTrue();
        live.Cooling.ShouldBe(1);
    }
}
