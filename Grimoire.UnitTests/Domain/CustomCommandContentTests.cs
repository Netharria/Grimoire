// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.UnitTests.Domain;

public sealed class CustomCommandContentTests
{
    [Fact]
    public void Create_Null_IsInvalidWithCorrectMessage()
    {
        var result = CustomCommandContent.Create(null);
        result.ShouldFail()
            .ShouldBeOfType<Invalid>().Message.ShouldBe("Command content cannot be empty.");
    }

    [Fact]
    public void Create_Empty_IsInvalid()
        => CustomCommandContent.Create(string.Empty)
            .ShouldFail().ShouldBeOfType<Invalid>();

    [Fact]
    public void Create_WhitespaceOnly_IsInvalid()
        => CustomCommandContent.Create("   ")
            .ShouldFail().ShouldBeOfType<Invalid>();

    [Fact]
    public void Create_ExactlyMaxLength_IsValid()
        => CustomCommandContent.Create(new string('a', 2000))
            .ShouldBeOfType<Validation<Error, CustomCommandContent>.Success>();

    [Fact]
    public void Create_OneOverMaxLength_IsInvalidWithCorrectMessage()
    {
        var result = CustomCommandContent.Create(new string('a', 2001));
        result.ShouldFail()
            .ShouldBeOfType<Invalid>().Message.ShouldBe(
                "A plain message command cannot exceed 2000 characters. An embed may have up to 4000.");
    }

    [Fact]
    public void Create_AnEmbed_MayHave4000Characters()
        => CustomCommandContent.Create(new string('a', 4000), true).ShouldSucceed().Value.Length.ShouldBe(4000);

    [Fact]
    public void Create_AnEmbedOver4000_IsInvalidWithCorrectMessage()
        => CustomCommandContent.Create(new string('a', 4001), true)
            .ShouldFail().ShouldBeOfType<Invalid>().Message.ShouldBe("An embed command cannot exceed 4000 characters.");

    [Fact]
    public void Create_ValidContent_NoEscapes_ValuePreservedAsIs()
    {
        const string input = "  hello world  ";
        var content = CustomCommandContent.Create(input).ShouldSucceed();
        content.Value.ShouldBe(input);
    }

    [Fact]
    public void Create_ValidContent_ToStringMatchesValue()
    {
        const string text = "Hello, Discord!";
        var content = CustomCommandContent.Create(text).ShouldSucceed();
        content.ToString().ShouldBe(text);
    }

    [Fact]
    public void Create_SingleCharacter_IsValid()
        => CustomCommandContent.Create("x").ShouldBeOfType<Validation<Error, CustomCommandContent>.Success>();

    [Fact]
    public void Create_BackslashN_UnescapesToNewline()
    {
        var content = CustomCommandContent.Create(@"line1\nline2").ShouldSucceed();
        content.Value.ShouldBe("line1\nline2");
    }

    [Fact]
    public void Create_BackslashT_IsKeptAsTyped()
    {
        var content = CustomCommandContent.Create(@"col1\tcol2").ShouldSucceed();
        content.Value.ShouldBe(@"col1\tcol2");
    }

    [Fact]
    public void Create_MixedEscapes_OnlyNewlinesUnescaped()
    {
        var content = CustomCommandContent.Create(@"a\nb\tc").ShouldSucceed();
        content.Value.ShouldBe("a\nb\\tc");
    }

    [Fact]
    public void Create_MultipleEscapesWithText_OnlyNewlinesUnescaped()
    {
        var content = CustomCommandContent.Create(@"a\n\nb\tc").ShouldSucceed();
        content.Value.ShouldBe("a\n\nb\\tc");
    }

    [Fact]
    public void Create_OnlyNewlineEscape_IsInvalid()
        => CustomCommandContent.Create(@"\n")
            .ShouldFail()
            .ShouldBeOfType<Invalid>().Message.ShouldBe("Command content cannot be empty.");

    [Fact]
    public void Create_AWindowsPath_IsKeptAsTyped_ExceptForNewlineEscapes()
        => CustomCommandContent.Create(@"C:\temp").ShouldSucceed().Value.ShouldBe(@"C:\temp");

    [Fact]
    public void Create_LengthCheckedAfterUnescaping()
    {
        var input = new string('a', 1999) + @"\n";
        var content = CustomCommandContent.Create(input).ShouldSucceed();
        content.Value.Length.ShouldBe(2000);
    }
}
