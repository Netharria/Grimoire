// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.UnitTests.Domain;

public sealed class LevelTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void BelowOne_IsRefused(int value) =>
        Level
            .Create(value)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("Level must be at least 1.");

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(int.MaxValue)]
    public void OneOrMore_IsALevel(int value) =>
        Level.Create(value).ShouldSucceed().Value.ShouldBe(value);

    [Fact]
    public void Levels_CompareByValue()
    {
        var two = Level.FromDatabase(2);
        var three = Level.FromDatabase(3);

        (two < three).ShouldBeTrue();
        (three > two).ShouldBeTrue();
        (two <= Level.FromDatabase(2)).ShouldBeTrue();
        (three >= two).ShouldBeTrue();
        (two > three).ShouldBeFalse();
        (two < Level.FromDatabase(2)).ShouldBeFalse();
        (two >= three).ShouldBeFalse();
        (two >= Level.FromDatabase(2)).ShouldBeTrue();
        two.CompareTo(three).ShouldBeLessThan(0);
        Level.One.Value.ShouldBe(1);
        three.ToString().ShouldBe("3");
    }
}

public sealed class XpAmountTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(long.MaxValue)]
    public void APositiveAmount_IsAboveZero(long value) =>
        PositiveXpAmount.Create(value).ShouldSucceed().Value.ShouldBe(value);

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void APositiveAmount_OfZeroOrLess_IsRefused(long value) =>
        PositiveXpAmount
            .Create(value)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("XP amount must be greater than zero.");

    [Theory]
    [InlineData(-1)]
    [InlineData(long.MinValue)]
    public void ANegativeAmount_IsBelowZero(long value) =>
        NegativeXpAmount.Create(value).ShouldSucceed().Value.ShouldBe(value);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ANegativeAmount_OfZeroOrMore_IsRefused(long value) =>
        NegativeXpAmount
            .Create(value)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("XP amount must be less than zero.");
}

public sealed class XpTotalTests
{
    [Fact]
    public void ANegativeSum_IsZero() => XpTotal.FromSum(-40).ShouldBe(XpTotal.Zero);

    [Fact]
    public void APositiveSum_IsKept() => XpTotal.FromSum(40).Value.ShouldBe(40);

    [Fact]
    public void AGain_IsAdded() =>
        (XpTotal.FromSum(40) + PositiveXpAmount.FromDatabase(5)).Value.ShouldBe(45);

    [Fact]
    public void AGainPastTheTop_Saturates() =>
        (XpTotal.FromSum(long.MaxValue - 1) + PositiveXpAmount.FromDatabase(5)).Value.ShouldBe(
            long.MaxValue
        );

    [Fact]
    public void AGainExactlyToTheTop_IsTheTop() =>
        (XpTotal.FromSum(long.MaxValue - 5) + PositiveXpAmount.FromDatabase(5)).Value.ShouldBe(
            long.MaxValue
        );
}

/// <summary>Each ledger entry is one row: its type, its signed XP and who gave it.</summary>
public sealed class XpEntryTests
{
    private static readonly GuildId _guild = new(1);
    private static readonly UserId _user = new(2);
    private static readonly DateTimeOffset _at = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AnEntry_KeepsItsMemberAndTime()
    {
        XpEntry entry = new XpEntry.Earned(_guild, _user, _at, PositiveXpAmount.FromDatabase(5));

        (entry.Guild, entry.User, entry.At).ShouldBe((_guild, _user, _at));
    }
}
