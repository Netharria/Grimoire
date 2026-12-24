// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Values;

namespace Grimoire.Settings.Domain;

public sealed record LevelingSettingEntry(
    XpTimeoutPeriod XpTimeoutPeriod,
    LevelScalingModifier Modifier,
    LevelScalingBase Base,
    XpGainAmount Amount
)
{
    /// <summary>The guild's level curve.</summary>
    public LevelCurve Curve => new(this.Base, this.Modifier);

    /// <summary>The XP a message earns. A stored amount under 1 can't be earned and fails.</summary>
    public Fin<PositiveXpAmount> Gain => PositiveXpAmount.Create(this.Amount.Value).ToFin();
}
