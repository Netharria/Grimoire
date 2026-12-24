// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.UnitTests.Domain;

public sealed class ReactionEmojiTests
{
    [Fact]
    public void Of_IdZero_IsTheStandardEmoji() =>
        ReactionEmoji
            .Of(0, "👍", false)
            .ShouldSucceed()
            .ShouldBeOfType<ReactionEmoji.Standard>()
            .ToString()
            .ShouldBe("👍");

    [Theory]
    [InlineData(false, "<:pepe:555>")]
    [InlineData(true, "<a:pepe:555>")]
    public void Of_AnId_IsACustomEmoji_WithItsName(bool isAnimated, string expected) =>
        ReactionEmoji
            .Of(555, "pepe", isAnimated)
            .ShouldSucceed()
            .ShouldBeOfType<ReactionEmoji.Custom>()
            .ToString()
            .ShouldBe(expected);

    [Fact]
    public void Of_AnIdWithoutName_IsADeletedCustomEmoji() =>
        ReactionEmoji.Of(555, null, false).ShouldSucceed().ToString().ShouldBe("<::555>");

    [Fact]
    public void Of_AnIdWithABadName_IsInvalid() =>
        ReactionEmoji.Of(555, "a", false).ShouldFail().ShouldBeOfType<Invalid>();

    [Fact]
    public void Of_IdZeroWithoutName_IsInvalid() =>
        ReactionEmoji.Of(0, null, false).ShouldFail().ShouldBeOfType<Invalid>();

    [Theory]
    [InlineData(false, "<:pepe:555>")]
    [InlineData(true, "<a:pepe:555>")]
    public void Custom_FormatsAsDiscordMarkup(bool isAnimated, string expected) =>
        ReactionEmoji
            .Custom.Create(new EmojiId(555), Name("pepe"), isAnimated)
            .ShouldSucceed()
            .ToString()
            .ShouldBe(expected);

    [Fact]
    public void Custom_WithoutName_IsValidBecauseDiscordDropsNamesOfDeletedEmoji() =>
        ReactionEmoji
            .Custom.Create(new EmojiId(555), None, false)
            .ShouldSucceed()
            .ToString()
            .ShouldBe("<::555>");

    [Fact]
    public void Custom_WithoutId_IsInvalid() =>
        ReactionEmoji
            .Custom.Create(new EmojiId(0), Name("pepe"), false)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("A custom emoji must have an id.");

    [Theory]
    [InlineData("a")]
    [InlineData("has space")]
    [InlineData("colon:name")]
    [InlineData("abcdefghijklmnopqrstuvwxyz1234567")]
    public void AnEmojiName_DiscordWouldReject_IsInvalid(string name) =>
        EmojiName
            .Create(name)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe(
                "A custom emoji name must be 2 to 32 letters, digits or underscores."
            );

    [Theory]
    [InlineData("👍")]
    [InlineData("👩‍👩‍👧‍👦")]
    [InlineData("1️⃣")]
    public void Standard_IsStoredAsTheEmojiItself(string emoji) =>
        ReactionEmoji.Standard.Create(emoji).ShouldSucceed().ToString().ShouldBe(emoji);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Standard_Empty_IsInvalid(string? emoji) =>
        ReactionEmoji
            .Standard.Create(emoji)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("A standard emoji cannot be empty.");

    [Fact]
    public void Standard_LongerThanTheColumn_IsInvalid() =>
        ReactionEmoji
            .Standard.Create(new string('x', 65))
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe(
                $"A standard emoji cannot be longer than {ReactionEmoji.Standard.MaxLength} characters."
            );

    [Theory]
    [InlineData("<:pepe:555>")]
    [InlineData("👍 👍")]
    public void Standard_ThatCouldBeMistakenForCustomMarkup_IsInvalid(string emoji) =>
        ReactionEmoji
            .Standard.Create(emoji)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("A standard emoji cannot contain markup or spaces.");

    [Fact]
    public void SameEmoji_AreEqual_SoTheyMatchAsPartOfTheReactionKey() =>
        ReactionEmoji
            .Custom.Create(new EmojiId(555), Name("pepe"), false)
            .ShouldSucceed()
            .ShouldBe(
                ReactionEmoji.Custom.Create(new EmojiId(555), Name("pepe"), false).ShouldSucceed()
            );

    [Fact]
    public void Custom_KeepsItsNameAsAnEmojiName() =>
        ReactionEmoji
            .Custom.Create(new EmojiId(555), Name("pepe"), false)
            .ShouldSucceed()
            .Name.Map(name => name.Value)
            .ShouldBe(Some("pepe"));

    [Theory]
    [InlineData("ab")]
    [InlineData("abcdefghijklmnopqrstuvwxyz123456")]
    public void EmojiName_WithinDiscordsRules_IsValid(string name) =>
        EmojiName.Create(name).ShouldSucceed().ToString().ShouldBe(name);

    [Theory]
    [InlineData("👍", "👍")]
    [InlineData("<:pepe:555>", "<:pepe:555>")]
    [InlineData("<a:pepe:555>", "<a:pepe:555>")]
    [InlineData("<::555>", "deleted emoji (555)")]
    public void Display_IsWhatAnEmbedShows(string stored, string expected) =>
        ReactionEmoji.ParseFromDatabase(stored).Display.ShouldBe(expected);

    [Theory]
    [InlineData("<:pepe:555>")]
    [InlineData("<a:pepe:555>")]
    [InlineData("<::555>")]
    [InlineData("👍")]
    public void TheStoredForm_RoundTrips(string stored) =>
        ReactionEmoji.ParseFromDatabase(stored).ToString().ShouldBe(stored);

    [Fact]
    public void NoRemovalTime_IsPresent() =>
        ReactionState.Of(null).ShouldBeOfType<ReactionState.Present>();

    [Fact]
    public void ARemovalTime_IsRemovedAtIt()
    {
        var at = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        ReactionState.Of(at).ShouldBe(new ReactionState.Removed(at));
    }

    private static EmojiName Name(string name) => EmojiName.Create(name).ShouldSucceed();
}
