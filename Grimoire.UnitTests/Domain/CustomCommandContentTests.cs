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
        var result = CustomCommandContent.Create(null, ContentLimit.Plain);
        result
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("Command content cannot be empty.");
    }

    [Fact]
    public void Create_Empty_IsInvalid() =>
        CustomCommandContent
            .Create(string.Empty, ContentLimit.Plain)
            .ShouldFail()
            .ShouldBeOfType<Invalid>();

    [Fact]
    public void Create_WhitespaceOnly_IsInvalid() =>
        CustomCommandContent
            .Create("   ", ContentLimit.Plain)
            .ShouldFail()
            .ShouldBeOfType<Invalid>();

    [Fact]
    public void Create_ExactlyMaxLength_IsValid() =>
        CustomCommandContent
            .Create(new string('a', 2000), ContentLimit.Plain)
            .ShouldBeOfType<Validation<Error, CustomCommandContent>.Success>();

    [Fact]
    public void Create_OneOverMaxLength_IsInvalidWithCorrectMessage()
    {
        var result = CustomCommandContent.Create(new string('a', 2001), ContentLimit.Plain);
        result
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe(
                "A plain message command cannot exceed 2000 characters. An embed may have up to 4000."
            );
    }

    [Fact]
    public void Create_AnEmbed_MayHave4000Characters() =>
        CustomCommandContent
            .Create(new string('a', 4000), ContentLimit.Embed)
            .ShouldSucceed()
            .Value.Length.ShouldBe(4000);

    [Fact]
    public void Create_AnEmbedOver4000_IsInvalidWithCorrectMessage() =>
        CustomCommandContent
            .Create(new string('a', 4001), ContentLimit.Embed)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("An embed command cannot exceed 4000 characters.");

    [Fact]
    public void Create_ValidContent_NoEscapes_ValuePreservedAsIs()
    {
        const string input = "  hello world  ";
        var content = CustomCommandContent.Create(input, ContentLimit.Plain).ShouldSucceed();
        content.Value.ShouldBe(input);
    }

    [Fact]
    public void Create_ValidContent_ToStringMatchesValue()
    {
        const string text = "Hello, Discord!";
        var content = CustomCommandContent.Create(text, ContentLimit.Plain).ShouldSucceed();
        content.ToString().ShouldBe(text);
    }

    [Fact]
    public void Create_SingleCharacter_IsValid() =>
        CustomCommandContent
            .Create("x", ContentLimit.Plain)
            .ShouldBeOfType<Validation<Error, CustomCommandContent>.Success>();

    [Fact]
    public void Create_BackslashN_IsKeptAsTyped() =>
        CustomCommandContent
            .Create(@"line1\nline2", ContentLimit.Plain)
            .ShouldSucceed()
            .Value.ShouldBe(@"line1\nline2");

    [Fact]
    public void Create_ARealLineBreak_IsKept() =>
        CustomCommandContent
            .Create("line1\nline2", ContentLimit.Plain)
            .ShouldSucceed()
            .Value.ShouldBe("line1\nline2");

    [Fact]
    public void Create_OnlyLineBreaks_IsInvalid() =>
        CustomCommandContent
            .Create("\n\n", ContentLimit.Plain)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("Command content cannot be empty.");

    [Fact]
    public void Create_AWindowsPath_IsKeptAsTyped() =>
        CustomCommandContent
            .Create(@"C:\new\temp", ContentLimit.Plain)
            .ShouldSucceed()
            .Value.ShouldBe(@"C:\new\temp");
}
