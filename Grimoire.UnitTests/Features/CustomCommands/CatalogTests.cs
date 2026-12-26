// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;
using static Grimoire.UnitTests.Features.CustomCommands.CustomCommandFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

public sealed class CatalogTests
{
    [Fact]
    public void Of_KeepsTheNewestVersionPerName()
    {
        var old = Plain("hi", "old");
        var newer = Plain("hi", "new") with { CreatedAt = Created.AddDays(1) };

        Catalog
            .Of([newer, old], 0)
            .Find(Name("hi"))
            .Map(command => command.Content.Value)
            .ShouldBe(Some("new"));
        Catalog
            .Of([old, newer], 0)
            .Find(Name("hi"))
            .Map(command => command.Content.Value)
            .ShouldBe(Some("new"));
    }

    [Fact]
    public void Find_AnUnknownName_IsNone() => Catalog.Empty.Find(Name("hi")).IsNone.ShouldBeTrue();

    [Fact]
    public void Rank_PrefixThenContainsThenDistance()
    {
        Seq<LearnedCommand> commands =
        [
            Plain("zzz", "a"),
            Plain("hugs", "a"),
            Plain("bighug", "a"),
            Plain("hug", "a"),
            Plain("hum", "a"),
        ];

        CommandNameChoices
            .Rank(commands, "hug")
            .Map(command => command.Name.Value)
            .ShouldBe(["hug", "hugs", "bighug", "hum", "zzz"]);
    }

    [Fact]
    public void Rank_TheRest_ByEditDistance()
    {
        Seq<LearnedCommand> commands =
        [
            Plain("sitting", "a"),
            Plain("kitchen", "a"),
            Plain("mitten", "a"),
        ];

        CommandNameChoices
            .Rank(commands, "kitten")
            .Map(command => command.Name.Value)
            .ShouldBe(["mitten", "kitchen", "sitting"]);
    }

    [Fact]
    public void Rank_EachEditCountsOne()
    {
        Seq<LearnedCommand> commands =
        [
            Plain("vwxyz", "a"),
            Plain("efgh", "a"),
            Plain("aefg", "a"),
            Plain("abef", "a"),
            Plain("abce", "a"),
        ];

        CommandNameChoices
            .Rank(commands, "ABCD and more")
            .Map(command => command.Name.Value)
            .ShouldBe(["abce", "abef", "aefg", "efgh", "vwxyz"]);
    }

    [Theory]
    [InlineData("Hi", "hello")]
    [InlineData("Hi %MENTION", "hello <Mention>")]
    [InlineData("Hi %message", "hello <Message>")]
    [InlineData("%Mention, %Message", "hello <Mention> <Message>")]
    public void Choice_NamesThePlaceholdersTheCommandTakes(string content, string shown)
    {
        var choice = CommandNameChoices.Choice(Plain("hello", content));

        choice.Name.ShouldBe(shown);
        choice.Value.ShouldBe("hello");
    }

    [Fact]
    public void Rank_ALongInput_StillRanksByDistance()
    {
        Seq<LearnedCommand> commands = [Plain("far", "a"), Plain("bb", "a")];

        CommandNameChoices
            .Rank(commands, new string('b', 200))
            .Map(command => command.Name.Value)
            .ShouldBe(["bb", "far"]);
    }

    [Fact]
    public void Rank_NoInput_IsByName_AtMostFive()
    {
        Seq<LearnedCommand> commands =
        [
            Plain("f", "a"),
            Plain("e", "a"),
            Plain("d", "a"),
            Plain("c", "a"),
            Plain("b", "a"),
            Plain("a", "a"),
        ];

        CommandNameChoices
            .Rank(commands, "")
            .Map(command => command.Name.Value)
            .ShouldBe(["a", "b", "c", "d", "e"]);
    }

    [Fact]
    public void Choice_ShowsThePlaceholdersItTakes() =>
        CommandNameChoices
            .Choice(Plain("hug", "%Mention says %message"))
            .Name.ShouldBe("hug <Mention> <Message>");

    [Fact]
    public void AViewer_SeesOnlyWhatTheyMayUse_UnlessTheyManageTheServer()
    {
        var restricted = Plain("secret", "a", new CommandAccess([new RoleId(9UL)], []));

        new CommandViewer([], false).Sees(restricted).ShouldBeFalse();
        new CommandViewer([new RoleId(9UL)], false).Sees(restricted).ShouldBeTrue();
        new CommandViewer([], true).Sees(restricted).ShouldBeTrue();
    }

    [Fact]
    public void Of_KeepsTheNewestVersionOfEachName()
    {
        var older = Plain("hello", "old");
        var newer = Plain("hello", "new") with { CreatedAt = Created.AddDays(1) };

        Catalog.Of([older, newer], 0).Find(Name("hello")).ShouldBe(Some(newer));
        Catalog.Of([newer, older], 0).Find(Name("hello")).ShouldBe(Some(newer));
    }

    [Fact]
    public void Of_TwoVersionsAtOneTime_KeepsTheFirstRead() =>
        Catalog
            .Of([Plain("hello", "first"), Plain("hello", "second")], 0)
            .Find(Name("hello"))
            .ShouldBeSome()
            .Content.Value.ShouldBe("first");
}
