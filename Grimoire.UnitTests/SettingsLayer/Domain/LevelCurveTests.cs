// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Values;

namespace Grimoire.UnitTests.SettingsLayer.Domain;

/// <summary>The XP each level starts at, and the level for a total.</summary>
public sealed class LevelCurveTests
{
    private static readonly LevelCurve _default = new(LevelScalingBase.Default, LevelScalingModifier.Default);

    private static readonly LevelCurve _steepest =
        new(LevelScalingBase.Create(500).ShouldSucceed(), LevelScalingModifier.Create(200).ShouldSucceed());

    private static readonly LevelCurve _flattest =
        new(LevelScalingBase.Create(1).ShouldSucceed(), LevelScalingModifier.Create(1).ShouldSucceed());

    private static Level L(int value) => Level.FromDatabase(value);

    private static XpTotal Xp(long value) => XpTotal.FromSum(value);

    /// <summary>The thresholds the leveling docs list for the default curve.</summary>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 15)]
    [InlineData(3, 23)]
    [InlineData(4, 45)]
    [InlineData(5, 81)]
    public void TheDefaultCurve_StartsEachLevelAtItsThreshold(int level, long threshold)
        => _default.Threshold(L(level)).Value.ShouldBe(threshold);

    [Fact]
    public void ThresholdAndLevelAt_Agree_AtEveryThreshold_AndOneBelow()
    {
        foreach (var curve in new[] { _default, _steepest })
            for (var level = 2; level <= 300; level++)
            {
                var threshold = curve.Threshold(L(level)).Value;
                curve.LevelAt(Xp(threshold)).Value.ShouldBe(level, $"{curve} at {threshold}");
                curve.LevelAt(Xp(threshold - 1)).Value.ShouldBe(level - 1, $"{curve} at {threshold - 1}");
            }
    }

    /// <summary>On a flat curve several levels share a threshold; reaching it reaches the highest of them.</summary>
    [Fact]
    public void LevelsSharingAThreshold_AreReachedTogether()
    {
        for (var level = 2; level <= 300; level++)
        {
            var threshold = _flattest.Threshold(L(level)).Value;
            _flattest.LevelAt(Xp(threshold)).Value.ShouldBeGreaterThanOrEqualTo(level);
            _flattest.LevelAt(Xp(threshold - 1)).Value.ShouldBeLessThan(level);
        }

        _flattest.LevelAt(Xp(1)).ShouldBe(L(52));
    }

    [Fact]
    public void NoXp_IsLevelOne() => _default.LevelAt(XpTotal.Zero).ShouldBe(Level.One);

    [Fact]
    public void TheExtremes_DoNotOverflow()
    {
        foreach (var curve in new[] { _default, _steepest, _flattest })
        {
            var top = curve.LevelAt(Xp(long.MaxValue));
            top.Value.ShouldBeGreaterThan(1);
            curve.Threshold(top).Value.ShouldBeGreaterThan(0);
            curve.Threshold(L(int.MaxValue)).Value.ShouldBeGreaterThan(0);
        }

        _default.Threshold(L(int.MaxValue)).Value.ShouldBe(long.MaxValue);
        _steepest.Threshold(L(int.MaxValue)).Value.ShouldBe(long.MaxValue);
        _flattest.LevelAt(Xp(long.MaxValue)).ShouldBe(Level.FromDatabase(int.MaxValue));
    }

    /// <summary>Counting up would take billions of steps for the flattest curve.</summary>
    [Fact]
    public void AHugeTotal_IsAnsweredWithoutCountingUp()
    {
        var level = _flattest.LevelAt(Xp(1_000_000_000_000));

        _flattest.Threshold(level).Value.ShouldBeLessThanOrEqualTo(1_000_000_000_000);
        _flattest.Threshold(L(level.Value + 1)).Value.ShouldBeGreaterThan(1_000_000_000_000);
    }

    [Fact]
    public void Reached_IsNone_OnTheSameLevel() => _default.Reached(Xp(15), Xp(22)).IsNone.ShouldBeTrue();

    [Fact]
    public void Reached_IsTheNewLevel_WhenOneIsCrossed() => _default.Reached(Xp(14), Xp(15)).ShouldBe(Some(L(2)));

    [Fact]
    public void Reached_IsTheTopLevel_WhenSeveralAreCrossed()
        => _default.Reached(Xp(0), Xp(81)).ShouldBe(Some(L(5)));

    [Fact]
    public void Reached_IsNone_WhenTheTotalFalls() => _default.Reached(Xp(81), Xp(15)).IsNone.ShouldBeTrue();

    [Fact]
    public void ToNext_IsTheLevel_HowFarIntoIt_AndItsSpan()
        => _default.ToNext(Xp(30)).ShouldBe(new LevelProgress(L(3), 7, 22));

    [Fact]
    public void ToNext_AtLevelOne_StartsAtZero()
        => _default.ToNext(XpTotal.Zero).ShouldBe(new LevelProgress(Level.One, 0, 15));
}
