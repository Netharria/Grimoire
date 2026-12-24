// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Diagnostics.Contracts;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Grimoire.Settings.Enums;

namespace Grimoire.Settings.Domain;

/// <summary>One leveling setting set to a checked value. Only <see cref="Create" /> makes one from input.</summary>
public closed record LevelSettingChange
{
    /// <summary>The setting with this value, or the value type's <c>Invalid</c> when it's out of range.</summary>
    [Pure]
    public static Validation<Error, LevelSettingChange> Create(LevelSettings setting, int value) =>
        setting switch
        {
            LevelSettings.XpTimeoutPeriod => XpTimeoutPeriod
                .Create(value)
                .Map(x => new Cooldown(x).As()),
            LevelSettings.Base => LevelScalingBase.Create(value).Map(x => new Base(x).As()),
            LevelSettings.Modifier => LevelScalingModifier
                .Create(value)
                .Map(x => new Modifier(x).As()),
            LevelSettings.Amount => XpGainAmount.Create(value).Map(x => new Amount(x).As()),
            _ => throw new InvariantViolationException($"Unknown level setting {setting}."),
        };

    /// <summary>The document with this setting changed and every other one as it was.</summary>
    [Pure]
    public abstract LevelingConfig Apply(LevelingConfig config);

    /// <summary>The time between two messages that earn XP.</summary>
    public sealed record Cooldown(XpTimeoutPeriod Value) : LevelSettingChange
    {
        public override LevelingConfig Apply(LevelingConfig config) =>
            config with
            {
                XpTimeout = this.Value,
            };
    }

    /// <summary>The level curve's linear part.</summary>
    public sealed record Base(LevelScalingBase Value) : LevelSettingChange
    {
        public override LevelingConfig Apply(LevelingConfig config) =>
            config with
            {
                LevelScalingBase = this.Value,
            };
    }

    /// <summary>The level curve's growing part.</summary>
    public sealed record Modifier(LevelScalingModifier Value) : LevelSettingChange
    {
        public override LevelingConfig Apply(LevelingConfig config) =>
            config with
            {
                LevelScalingModifier = this.Value,
            };
    }

    /// <summary>The XP a message earns.</summary>
    public sealed record Amount(XpGainAmount Value) : LevelSettingChange
    {
        public override LevelingConfig Apply(LevelingConfig config) =>
            config with
            {
                XpGainAmount = this.Value,
            };
    }

    /// <summary>This case as a <see cref="LevelSettingChange" />.</summary>
    public LevelSettingChange As() => this;
}
