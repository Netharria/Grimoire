// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Values;

namespace Grimoire.Settings.Domain;

/// <summary>
///     A guild's level curve: the XP each level starts at. Level 1 starts at 0; level <c>n</c> (2 or more) at
///     <c>Base + round(Base * Modifier / 100 * s) * s</c> for <c>s = n - 2</c>. Pure.
/// </summary>
public sealed record LevelCurve(LevelScalingBase Base, LevelScalingModifier Modifier)
{
    /// <summary>The total XP needed to reach the level, at most <see cref="long.MaxValue" />.</summary>
    public XpTotal Threshold(Level level) =>
        level.Value <= Level.One.Value
            ? XpTotal.Zero
            : XpTotal.FromSum((long)Int128.Min(this.Step(level.Value - 2L), long.MaxValue));

    /// <summary>
    ///     The level for this much XP: one more than the number of thresholds it has reached, at most
    ///     <see cref="int.MaxValue" />. A binary search over the steps finds it in about 70 tries for any XP.
    /// </summary>
    public Level LevelAt(XpTotal xp)
    {
        long high = 1;
        while (this.Step(high) <= xp.Value)
        {
            if (high >= int.MaxValue)
                return Level.FromDatabase(int.MaxValue);
            high *= 2;
        }

        long low = 0;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (this.Step(middle) > xp.Value)
                high = middle;
            else
                low = middle + 1;
        }

        return Level.FromDatabase((int)Math.Min(low + 1, int.MaxValue));
    }

    /// <summary>The member's level, how far into it they are, and how much XP the level spans.</summary>
    public LevelProgress ToNext(XpTotal xp)
    {
        var level = this.LevelAt(xp);
        var start = this.Threshold(level).Value;
        var next =
            level.Value == int.MaxValue
                ? long.MaxValue
                : this.Threshold(Level.FromDatabase(level.Value + 1)).Value;
        return new LevelProgress(level, xp.Value - start, next - start);
    }

    /// <summary>The new level when <paramref name="after" /> is on a higher level than <paramref name="before" />.</summary>
    public Option<Level> Reached(XpTotal before, XpTotal after)
    {
        var to = this.LevelAt(after);
        return to > this.LevelAt(before) ? Some(to) : None;
    }

    /// <summary>The threshold of step <paramref name="step" /> (level <c>step + 2</c>), in 128 bits.</summary>
    private Int128 Step(long step) =>
        this.Base.Value
        + ((Int128)(long)Math.Round(this.Base.Value * (this.Modifier.Value / 100.0) * step) * step);
}

/// <summary>Where a member stands in their level: how far into it, and how much it spans.</summary>
/// <param name="Into">The XP past the level's threshold.</param>
/// <param name="Span">The XP between the level's threshold and the next one's.</param>
public sealed record LevelProgress(Level Level, long Into, long Span);
