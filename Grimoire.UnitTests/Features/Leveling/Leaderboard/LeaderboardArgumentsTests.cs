// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Leveling;
using Grimoire.Features.Leveling.Awards;
using Grimoire.Features.Leveling.Leaderboard;
using Grimoire.Functional.Telemetry;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Leveling.Leaderboard;

/// <summary>
///     The arguments of <c>/Leaderboard</c> and <c>/Reclaim</c> as their converters see them, their slash choices, and the
///     span tags they give.
/// </summary>
public sealed class LeaderboardArgumentsTests
{
    private static readonly UserId _named = new(123_456_789_012_345_678);

    private static Seq<object> Tags(ISpanOption option) => option.SpanTags.Map(tag => tag.Value);

    [Theory]
    [InlineData(0L, LeaderboardOption.Top)]
    [InlineData(1L, LeaderboardOption.Me)]
    [InlineData(2L, LeaderboardOption.User)]
    [InlineData(2, LeaderboardOption.User)]
    public void ASlashChoice_IsThatOption(object argument, LeaderboardOption option) =>
        LeaderboardText.FromArgument(argument).ShouldBe(new LeaderboardLead(option, None, false));

    [Theory]
    [InlineData(3L)]
    [InlineData(-1L)]
    [InlineData(4_294_967_296L)]
    [InlineData(1.0)]
    [InlineData(true)]
    [InlineData(null)]
    public void ANumberThatIsNoChoice_OrAnythingElse_IsUnreadable(object? argument) =>
        LeaderboardText.FromArgument(argument).Unreadable.ShouldBeTrue();

    [Fact]
    public void TextIsReadAsAWord() =>
        LeaderboardText
            .FromArgument($"<@{_named}>")
            .ShouldBe(new LeaderboardLead(LeaderboardOption.User, Some(_named), false));

    [Theory]
    [InlineData("12345")]
    [InlineData("1234567890123456")]
    public void AnIdTooShortForDiscord_IsUnreadable(string word) =>
        LeaderboardText.Read(word).Unreadable.ShouldBeTrue();

    [Fact]
    public void TheTags_NameTheOption_AndOnlyThatAUserWasGiven()
    {
        Tags(LeaderboardLead.Top).ShouldBe(["Top"]);
        Tags(LeaderboardText.Read("me")).ShouldBe(["Me"]);
        Tags(LeaderboardText.Read(_named.ToString())).ShouldBe(["User", CommandOptions.Given]);
        Tags(LeaderboardText.Read("top")).ShouldBe(["unreadable"]);
    }

    [Fact]
    public async Task TheLeaderboardChoices_AreTheOptions_InOrder() =>
        (await new LeaderboardChoices().ProvideAsync(null!))
            .Select(choice => (choice.Name, choice.Value))
            .ShouldBe([("Top", (object)0), ("Me", 1), ("User", 2)]);

    [Theory]
    [InlineData(0L, XpOption.All)]
    [InlineData(1L, XpOption.Amount)]
    public void AReclaimSlashChoice_IsThatOption_WithNoAmount(object argument, XpOption option) =>
        ReclaimLead.FromArgument(argument).ShouldBe(new ReclaimLead(option, None, false));

    [Theory]
    [InlineData(2L)]
    [InlineData(null)]
    public void AReclaimArgumentThatIsNoChoice_IsUnreadable(object? argument) =>
        ReclaimLead.FromArgument(argument).Unreadable.ShouldBeTrue();

    [Fact]
    public void ReclaimText_IsReadAsAWord() =>
        ReclaimLead.FromArgument("40").ShouldBe(new ReclaimLead(XpOption.Amount, Some(40L), false));

    [Fact]
    public void TheReclaimTags_NameTheOption()
    {
        Tags(ReclaimLead.Read("all")).ShouldBe(["All"]);
        Tags(ReclaimLead.Read("40")).ShouldBe(["Amount"]);
        Tags(ReclaimLead.Read("some")).ShouldBe(["unreadable"]);
    }

    [Fact]
    public async Task TheReclaimChoices_KeepTheirWording() =>
        (await new ReclaimChoices().ProvideAsync(null!))
            .Select(choice => (choice.Name, choice.Value))
            .ShouldBe([("Take all their xp.", (object)0), ("Take a specific amount.", 1)]);
}

/// <summary>Reading a slash choice as a converter receives it.</summary>
public sealed class ChoiceArgumentTests
{
    public enum Pick
    {
        First,
        Second,
    }

    [Theory]
    [InlineData(0, Pick.First)]
    [InlineData(1L, Pick.Second)]
    public void AWholeNumberThatNamesAChoice_IsThatChoice(object argument, Pick pick) =>
        ChoiceArgument.Of<Pick>(argument).ShouldBe(pick);

    [Theory]
    [InlineData(2)]
    [InlineData(-1L)]
    [InlineData(2_147_483_648L)]
    [InlineData(-2_147_483_649L)]
    [InlineData("0")]
    [InlineData(0.0)]
    [InlineData(null)]
    public void AnythingElse_IsNoChoice(object? argument) =>
        ChoiceArgument.Of<Pick>(argument).ShouldBeNull();
}
