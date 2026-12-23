// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using Array = System.Array;

namespace Grimoire.UnitTests.Domain;

public sealed class SinStandingTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly AutoPardonWindow _tenDays = AutoPardonWindow.FromDatabase(
        TimeSpan.FromDays(10)
    );
    private static readonly ModeratorId _moderator = new(30);

    internal static Sin Sin(
        DateTimeOffset at,
        Option<SinPardon> pardon = default,
        SinType type = SinType.Warn,
        long id = 1
    ) =>
        new(
            new SinId(id),
            type,
            new UserId(40),
            new GuildId(10),
            new ModerationActor.Moderator(_moderator),
            at,
            ModerationReason.Create("rude").ShouldSucceed(),
            pardon
        );

    private static SinPardon Pardon(DateTimeOffset at, string? reason = "sorry") =>
        new(
            _moderator,
            at,
            Optional(reason).Map(text => ModerationReason.Create(text).ShouldSucceed())
        );

    [Fact]
    public void InsideTheWindow_IsActive_AndCounts()
    {
        var standing = SinStanding.Of(Sin(_now.AddDays(-9)), _tenDays, _now);

        standing.ShouldBeOfType<SinStanding.Active>();
        standing.Counts.ShouldBeTrue();
    }

    /// <summary>A sin counts while SinOn &gt; now - window, so at exactly the window it has lapsed.</summary>
    [Fact]
    public void ExactlyTheWindowOld_HasLapsed_AtThatTime()
    {
        var at = _now.AddDays(-10);

        var standing = SinStanding.Of(Sin(at), _tenDays, _now);

        standing.ShouldBe(new SinStanding.Lapsed(_now));
        standing.Counts.ShouldBeFalse();
    }

    [Fact]
    public void OlderThanTheWindow_HasLapsed_WhenItsWindowEnded()
    {
        var at = _now.AddDays(-30);

        SinStanding.Of(Sin(at), _tenDays, _now).ShouldBe(new SinStanding.Lapsed(at.AddDays(10)));
    }

    [Fact]
    public void APardon_IsPardoned_WithItsModeratorTimeAndReason()
    {
        var pardonedAt = _now.AddDays(-1);

        var standing = SinStanding.Of(Sin(_now.AddDays(-2), Pardon(pardonedAt)), _tenDays, _now);

        var pardoned = standing.ShouldBeOfType<SinStanding.Pardoned>();
        (pardoned.By, pardoned.At, pardoned.Reason.Map(reason => reason.Value)).ShouldBe(
            (_moderator, pardonedAt, Some("sorry"))
        );
        standing.Counts.ShouldBeFalse();
    }

    /// <summary>A pardoned sin out of the window is pardoned, not lapsed.</summary>
    [Fact]
    public void PardonedAndOutOfTheWindow_IsPardoned()
    {
        SinStanding
            .Of(Sin(_now.AddYears(-5), Pardon(_now.AddYears(-4))), _tenDays, _now)
            .ShouldBeOfType<SinStanding.Pardoned>();
    }

    [Fact]
    public void ALegacyPardonWithNoReason_IsPardonedWithNone()
    {
        SinStanding
            .Of(Sin(_now, Pardon(_now, null)), _tenDays, _now)
            .ShouldBeOfType<SinStanding.Pardoned>()
            .Reason.IsNone.ShouldBeTrue();
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"AutoPardonAfterSeconds":null}""")]
    [InlineData("""{"AutoPardonAfterSeconds":0}""")]
    [InlineData("""{"AutoPardonAfterSeconds":-1}""")]
    public void NoSetting_OrZeroOrLess_IsTheThirtyYearDefault(string json)
    {
        var config = SettingsJson.Parse<ModerationConfig>(json);

        config.AutoPardonAfter.ShouldBeNull();
        config.AutoPardon.ShouldBe(AutoPardonWindow.Default);
        config.AutoPardon.Length.ShouldBe(TimeSpan.FromDays(10_950));
    }

    [Fact]
    public void AStoredWindow_ReadsAsItsSeconds() =>
        SettingsJson
            .Parse<ModerationConfig>("""{"AutoPardonAfterSeconds":86400}""")
            .AutoPardon.ShouldBe(AutoPardonWindow.FromDatabase(TimeSpan.FromDays(1)));

    [Fact]
    public void TheModerationDocument_GivesItsWindow_WithoutSerialisingIt()
    {
        var config = new ModerationConfig
        {
            AutoPardonAfter = AutoPardonWindow.FromDatabase(TimeSpan.FromDays(3)),
        };

        config.AutoPardon.ShouldBe(AutoPardonWindow.FromDatabase(TimeSpan.FromDays(3)));
        ModerationConfig.Empty.AutoPardon.ShouldBe(AutoPardonWindow.Default);
        JsonSerializer.Serialize(config, SettingsJson.Options).ShouldNotContain("AutoPardon\"");
    }

    [Fact]
    public void Counts_OnePerSin_ByType()
    {
        var counts = SinCounts.Of([SinType.Warn, SinType.Warn, SinType.Mute, SinType.Kick]);

        counts.ShouldBe(new SinCounts(2, 1, 0, 1));
        (counts[SinType.Warn], counts[SinType.Ban]).ShouldBe((2, 0));
        counts.IsEmpty.ShouldBeFalse();
    }

    [Fact]
    public void Counts_FromGroupedRows()
    {
        SinCounts.Of([(SinType.Ban, 3), (SinType.Mute, 7)]).ShouldBe(new SinCounts(0, 7, 3, 0));
        SinCounts.Of(Array.Empty<(SinType, int)>()).IsEmpty.ShouldBeTrue();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(36_500)]
    public void AWindow_FromADayToAHundredYears_IsCreated(int days) =>
        AutoPardonWindow
            .Create(TimeSpan.FromDays(days))
            .ShouldSucceed()
            .Length.ShouldBe(TimeSpan.FromDays(days));

    [Fact]
    public void AWindow_UnderADay_IsRefused() =>
        AutoPardonWindow
            .Create(TimeSpan.FromHours(23))
            .ShouldFail()
            .Message.ShouldBe("Auto pardon must be at least a day.");

    [Fact]
    public void AWindow_OverAHundredYears_IsRefused() =>
        AutoPardonWindow
            .Create(TimeSpan.FromDays(36_501))
            .ShouldFail()
            .Message.ShouldBe(AutoPardonWindow.TooLong);
}
