// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;

namespace Grimoire.UnitTests.SettingsLayer.Domain;

/// <summary>A leveling setting's change: each value type's limits, and the one field it changes.</summary>
public sealed class LevelSettingChangeTests
{
    [Theory]
    [InlineData(LevelSettings.XpTimeoutPeriod, 1, 60)]
    [InlineData(LevelSettings.Base, 1, 500)]
    [InlineData(LevelSettings.Modifier, 1, 200)]
    [InlineData(LevelSettings.Amount, 1, 100)]
    public void EachLimit_IsAccepted_AndOnePastIt_Refused(
        LevelSettings setting,
        int minimum,
        int maximum
    )
    {
        LevelSettingChange.Create(setting, minimum).IsSuccess.ShouldBeTrue();
        LevelSettingChange.Create(setting, maximum).IsSuccess.ShouldBeTrue();
        LevelSettingChange.Create(setting, minimum - 1).ShouldFail().ShouldBeOfType<Invalid>();
        LevelSettingChange.Create(setting, maximum + 1).ShouldFail().ShouldBeOfType<Invalid>();
    }

    [Fact]
    public void A_setting_outside_the_enum_is_a_defect() =>
        Should
            .Throw<InvariantViolationException>(() =>
                LevelSettingChange.Create((LevelSettings)99, 1)
            )
            .Message.ShouldBe("Unknown level setting 99.");

    [Fact]
    public void TheRefusal_IsTheValueTypesMessage() =>
        LevelSettingChange
            .Create(LevelSettings.XpTimeoutPeriod, 61)
            .ShouldFail()
            .Message.ShouldBe("Xp timeout period must be a value between 1 and 60 in minutes.");

    [Fact]
    public void Apply_ChangesOnlyItsSetting()
    {
        var start = new LevelingConfig { XpGainAmount = XpGainAmount.Create(7).ShouldSucceed() };

        var changed = LevelSettingChange
            .Create(LevelSettings.Base, 30)
            .ShouldSucceed()
            .Apply(start);

        changed.LevelScalingBase.ShouldBe(LevelScalingBase.Create(30).ShouldSucceed());
        changed.XpGainAmount.ShouldBe(start.XpGainAmount);
        changed.LevelScalingModifier.ShouldBeNull();
        changed.XpTimeout.ShouldBeNull();
    }

    [Fact]
    public void TheCooldown_IsSetInMinutes() =>
        LevelSettingChange
            .Create(LevelSettings.XpTimeoutPeriod, 10)
            .ShouldSucceed()
            .Apply(LevelingConfig.Empty)
            .XpTimeout!.Value.Value.ShouldBe(TimeSpan.FromMinutes(10));
}
