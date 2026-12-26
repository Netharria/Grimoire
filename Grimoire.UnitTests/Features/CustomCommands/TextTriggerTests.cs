// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.CustomCommands.Use;
using Grimoire.Features.Shared.Messages;
using static Grimoire.UnitTests.Features.CustomCommands.CustomCommandFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

public sealed class TextTriggerTests
{
    private static readonly UserId _user = new(40UL);
    private static readonly RoleId _role = new(50UL);
    private static readonly MessageMentions _mentions = new([_user], [_role]);

    private static bool BuiltIn(string name) =>
        name.Equals("leaderboard", StringComparison.OrdinalIgnoreCase);

    [Theory]
    [InlineData("hello")]
    [InlineData("!")]
    [InlineData("!!!")]
    [InlineData("! hello")]
    [InlineData("!Leaderboard")]
    [InlineData("!this-name-is-far-too-long-to-be-one")]
    public void Parse_NotACommand_IsNone(string content) =>
        TextTrigger.Parse(content, BuiltIn).IsNone.ShouldBeTrue();

    [Fact]
    public void Parse_LowercasesTheName_AndKeepsTheRest() =>
        TextTrigger
            .Parse("!Hug   hello  there", BuiltIn)
            .ShouldBe(Some(new TextUse(Name("hug"), "hello  there")));

    [Fact]
    public void Parse_TheNameAlone_HasAnEmptyRest() =>
        TextTrigger.Parse("!hug", BuiltIn).ShouldBe(Some(new TextUse(Name("hug"), "")));

    [Fact]
    public void Parse_ANewlineEndsTheName() =>
        TextTrigger.Parse("!hug\nline", BuiltIn).ShouldBe(Some(new TextUse(Name("hug"), "line")));

    [Theory]
    [InlineData("<@40> hi")]
    [InlineData("<@!40> hi")]
    public void Arguments_AUserMention_BothForms(string rest) =>
        TextTrigger
            .Arguments(Plain("hug", "%Mention %Message"), rest, _mentions)
            .ShouldBe(
                new CommandArguments(Some<MentionTarget>(new MentionTarget.User(_user)), "hi")
            );

    [Fact]
    public void Arguments_ARoleMention() =>
        TextTrigger
            .Arguments(Plain("hug", "%Mention"), "<@&50>", _mentions)
            .ShouldBe(new CommandArguments(Some<MentionTarget>(new MentionTarget.Role(_role)), ""));

    [Fact]
    public void Arguments_AMentionTheMessageDidNotResolve_IsPartOfTheMessage() =>
        TextTrigger
            .Arguments(Plain("hug", "%Mention %Message"), "<@99> hi", _mentions)
            .ShouldBe(new CommandArguments(None, "<@99> hi"));

    [Fact]
    public void Arguments_WithoutTheMentionPlaceholder_TheWholeRestIsTheMessage() =>
        TextTrigger
            .Arguments(Plain("say", "%Message"), "<@40>  hi", _mentions)
            .ShouldBe(new CommandArguments(None, "<@40>  hi"));
}
