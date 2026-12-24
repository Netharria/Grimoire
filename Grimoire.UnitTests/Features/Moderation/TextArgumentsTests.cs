// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;

namespace Grimoire.UnitTests.Features.Moderation;

/// <summary>Reading words from a text command's raw arguments.</summary>
public sealed class TextArgumentsTests
{
    [Theory]
    [InlineData("5 minutes spam", 1, "minutes")]
    [InlineData("5   hours", 1, "hours")]
    [InlineData("5\nhours", 1, "hours")]
    [InlineData("5 h\tspam", 1, "h")]
    [InlineData("5 days", 2, "days")]
    [InlineData("5 days", 0, "5")]
    public void NextWord_IsTheWordFromTheIndex_UpToWhitespace(string raw, int index, string word) =>
        TextArguments.NextWord(raw, index).ShouldBe(Some(word));

    [Theory]
    [InlineData("5", 1)]
    [InlineData("5", 2)]
    [InlineData("5   ", 1)]
    [InlineData("", 0)]
    public void NextWord_AtTheEnd_IsNone(string raw, int index) =>
        TextArguments.NextWord(raw, index).IsNone.ShouldBeTrue();

    [Theory]
    [InlineData("5", "minutes")]
    [InlineData("12", "h")]
    [InlineData("0", "days")]
    public void TakesUnit_ANumberFollowedByAUnit(string word, string next) =>
        TextArguments.TakesUnit(word, Some(next)).ShouldBeTrue();

    [Theory]
    [InlineData("5m", "minutes")]
    [InlineData("five", "minutes")]
    [InlineData("5a", "minutes")]
    [InlineData("", "minutes")]
    [InlineData("5", "spam")]
    public void TakesUnit_Not_WithoutABareNumberAndAUnit(string word, string next) =>
        TextArguments.TakesUnit(word, Some(next)).ShouldBeFalse();

    [Fact]
    public void TakesUnit_Not_AtTheEnd() => TextArguments.TakesUnit("5", None).ShouldBeFalse();

    [Theory]
    [InlineData("#general  spam here", 8, "spam here")]
    [InlineData("spam", 0, "spam")]
    [InlineData("spam", -1, "spam")]
    [InlineData("spam", 9, "")]
    public void RestFrom_IsTheTextFromTheIndex_WithoutLeadingSpaces(
        string raw,
        int index,
        string rest
    ) => TextArguments.RestFrom(raw, index).ShouldBe(rest);
}
