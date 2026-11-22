// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Moderation;

/// <summary>The slash <c>duration</c> box's suggestions (owner, 2026-11-21).</summary>
public sealed class DurationSuggestionsTests
{
    private static Seq<string> Names(string? typed) => DurationSuggestions.For(typed).Map(choice => choice.Name);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void AnEmptyBox_OffersTheCommonLengths(string? typed) =>
        Names(typed).ShouldBe(["10 Minutes", "30 Minutes", "1 Hour", "6 Hours", "1 Day", "7 Days"]);

    [Theory]
    [InlineData("5")]
    [InlineData(" 5 ")]
    public void ANumber_IsOfferedInEachUnit(string typed) => Names(typed).ShouldBe(["5 Minutes", "5 Hours", "5 Days"]);

    [Theory]
    [InlineData("5m", "5 Minutes")]
    [InlineData("5 min", "5 Minutes")]
    [InlineData("5 minutes", "5 Minutes")]
    [InlineData("5h", "5 Hours")]
    [InlineData("5 HO", "5 Hours")]
    [InlineData("5hr", "5 Hours")]
    [InlineData("5 hrs", "5 Hours")]
    [InlineData("1d", "1 Day")]
    [InlineData("1 day", "1 Day")]
    public void TheStartOfAUnit_NarrowsIt(string typed, string name) => Names(typed).ShouldBe([name]);

    [Fact]
    public void EachValue_IsALengthTheParserAccepts()
    {
        foreach (var typed in new[] { "", "5", "5h", "36500d" })
            foreach (var (_, value) in DurationSuggestions.For(typed))
                ModerationDuration.Parse(value).ShouldSucceed();
        DurationSuggestions.For("5").Map(choice => choice.Value).ShouldBe(["5m", "5h", "5d"]);
    }

    [Theory]
    [InlineData("spam")]
    [InlineData("5 weeks")]
    [InlineData("5x")]
    [InlineData("-5")]
    [InlineData("5.5")]
    public void AnythingElse_SuggestsNothing(string typed) => Names(typed).ShouldBeEmpty();

    [Theory]
    [InlineData("0")]
    [InlineData("36501")]
    public void AnAmountOutOfBounds_SuggestsNothing(string typed) => Names(typed).ShouldBeEmpty();
}
