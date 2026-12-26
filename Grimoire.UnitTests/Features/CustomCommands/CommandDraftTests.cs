// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.UnitTests.Functional.Fakes;
using static Grimoire.UnitTests.Features.CustomCommands.EditorFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

/// <summary>The draft: where it starts, each change, what Save may write, and whether it changed anything.</summary>
public sealed class CommandDraftTests
{
    private static readonly DateTimeOffset _later = CallFixture.At.AddMinutes(1);

    [Fact]
    public void ANewName_StartsAsABlankPlainMessage_ForEveryone_WithNothingOpened()
    {
        var draft = Draft();

        draft.Text.ShouldBeEmpty();
        draft.Format.ShouldBe(DraftFormat.Plain);
        draft.Access.ShouldBe(CommandAccess.Everyone);
        draft.OpenedAt.IsNone.ShouldBeTrue();
        draft.Editor.ShouldBe(CallFixture.Moderator);
        draft.Guild.ShouldBe(CallFixture.Guild);
        draft.Changed.ShouldBeTrue();
    }

    [Fact]
    public void AnExistingCommand_StartsAsACopy_OpenedAtItsTime_Unchanged()
    {
        var current = Command(
            "hello",
            "Hi %Mention",
            new CommandFormat.Embed(CustomCommandEmbedColor.Create("9b59b6").ToOption()),
            new CommandAccess([Members], [Muted])
        );

        var draft = Draft(Some(current));

        draft.Text.ShouldBe("Hi %Mention");
        draft.Format.ShouldBe(DraftFormat.Embed);
        draft.Colour.ShouldBe("9B59B6");
        draft.Access.ShouldBe(current.Access);
        draft.OpenedAt.ShouldBe(Some(current.CreatedAt));
        draft.Changed.ShouldBeFalse();
    }

    [Fact]
    public void ADeletedRole_IsDroppedFromTheDraft()
    {
        var current = Command("hello", "Hi", access: new CommandAccess([Members], [Muted]));

        var draft = CommandDraft.New(
            FakeCommandDrafts.Token(1),
            Call(),
            current.Name,
            current,
            role => role == Members
        );

        draft.Access.Allow.ShouldBe([Members]);
        draft.Access.Deny.IsEmpty.ShouldBeTrue();
        draft.Changed.ShouldBeTrue();
    }

    [Fact]
    public void TheTextChange_SetsTheTextAsTyped_AndTouchesTheDraft()
    {
        var draft = Draft().Apply(new DraftChange.Text("line\none"), _later);

        draft.Text.ShouldBe("line\none");
        draft.TouchedAt.ShouldBe(_later);
    }

    [Fact]
    public void TheColourChange_SetsTheColourTrimmed_KeepingTheText()
    {
        var draft = Draft("Hi").Apply(new DraftChange.Colour(" #12ab34 "), _later);

        draft.Colour.ShouldBe("#12ab34");
        draft.Text.ShouldBe("Hi");
    }

    [Fact]
    public void SwitchingToPlain_KeepsTheColour_ForSwitchingBack()
    {
        var draft = Draft("Hi", "9B59B6", DraftFormat.Embed)
            .Apply(new DraftChange.Format(DraftFormat.Plain), _later);

        draft.Colour.ShouldBe("9B59B6");
        draft.Shown.ShouldBe(CommandFormat.PlainText);
        draft.Problems.ShouldBeEmpty();
    }

    [Fact]
    public void TheRoleMenus_SetEachList_AsChosen()
    {
        var draft = Draft("Hi")
            .Apply(new DraftChange.Allow([Members]), _later)
            .Apply(new DraftChange.Deny([Muted]), _later);

        draft.Access.ShouldBe(new CommandAccess([Members], [Muted]));
        draft.Apply(new DraftChange.Allow([]), _later).Access.Allow.IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void AChange_ClearsARefusedSavesOffer() =>
        Draft("Hi")
            .WithConflict(new SaveConflict(None), _later)
            .Apply(new DraftChange.Format(DraftFormat.Embed), _later)
            .Conflict.IsNone.ShouldBeTrue();

    [Fact]
    public void Validate_MakesTheVersion_ByTheModerator_AtTheCallsTime()
    {
        var call = Call(TimeSpan.FromMinutes(5));

        var version = Draft("Hi %Message", "9b59b6", DraftFormat.Embed)
            .Apply(new DraftChange.Allow([Members]), _later)
            .Validate(call)
            .ShouldSucceed();

        version.Name.Value.ShouldBe("hello");
        version.Content.Value.ShouldBe("Hi %Message");
        version.Format.ShouldBe(
            new CommandFormat.Embed(CustomCommandEmbedColor.Create("9B59B6").ToOption())
        );
        version.Access.Allow.ShouldBe([Members]);
        version.Author.ShouldBe(call.Acting.Actor);
        version.CreatedAt.ShouldBe(call.At);
    }

    [Fact]
    public void AnEmbedWithNoColour_UsesTheDefault() =>
        Draft("Hi", format: DraftFormat.Embed)
            .Validate(Call())
            .ShouldSucceed()
            .Format.ShouldBe(new CommandFormat.Embed(None));

    [Theory]
    [InlineData("12345")]
    [InlineData("red")]
    public void ABadColourOnAnEmbed_IsAProblem(string colour) =>
        Draft("Hi", colour, DraftFormat.Embed).Problems.ShouldBe([CommandDraft.BadColour]);

    [Fact]
    public void ABadColourOnAPlainMessage_IsNoProblem() =>
        Draft("Hi", "red").Problems.ShouldBeEmpty();

    [Fact]
    public void PlainTextOver2000_IsAProblem_ButFitsAnEmbed()
    {
        var text = new string('a', 3000);

        Draft(text)
            .Problems.ShouldHaveSingleItem()
            .ShouldStartWith("A plain message command cannot exceed 2000");
        Draft(text, format: DraftFormat.Embed).Problems.ShouldBeEmpty();
        Draft(text).Text.ShouldBe(text);
    }

    [Fact]
    public void BlankText_IsAProblem() =>
        Draft("  \n ").Problems.ShouldBe(["Command content cannot be empty."]);

    [Fact]
    public void ARoleInBothLists_IsAProblem_NamingIt() =>
        Draft("Hi")
            .Apply(new DraftChange.Allow([Members, Muted]), _later)
            .Apply(new DraftChange.Deny([Muted]), _later)
            .Problems.ShouldBe([$"<@&{Muted.Value}> can't be both allowed and denied."]);

    [Fact]
    public void EveryProblem_IsListed() =>
        Draft(new string('a', 2001), "red", DraftFormat.Embed)
            .Apply(new DraftChange.Format(DraftFormat.Plain), _later)
            .Apply(new DraftChange.Allow([Members]), _later)
            .Apply(new DraftChange.Deny([Members]), _later)
            .Problems.Count.ShouldBe(2);

    [Fact]
    public void Changed_ComparesTextFormatColourAndRoles()
    {
        var current = Command("hello", "Hi");
        var draft = Draft(Some(current));

        draft.Changed.ShouldBeFalse();
        draft.Apply(new DraftChange.Text("Hi!"), _later).Changed.ShouldBeTrue();
        draft.Apply(new DraftChange.Format(DraftFormat.Embed), _later).Changed.ShouldBeTrue();
        draft.Apply(new DraftChange.Colour("123456"), _later).Changed.ShouldBeFalse();
        draft.Apply(new DraftChange.Deny([Muted]), _later).Changed.ShouldBeTrue();
        draft
            .Apply(new DraftChange.Deny([Muted]), _later)
            .Apply(new DraftChange.Deny([]), _later)
            .Changed.ShouldBeFalse();
    }

    [Fact]
    public void From_AVersionPick_StartsAsThePickedVersion_KeepingThePickersOpenedAt()
    {
        var current = Command("hello", "new", createdAt: CustomCommandFixture.Created.AddDays(2));
        var old = Command("hello", "old", access: new CommandAccess([Members], []));
        var page = new VersionPage(
            [
                new VersionEntry(current.CreatedAt, None, 2),
                new VersionEntry(old.CreatedAt, None, 1),
            ],
            2
        );
        var pick = VersionPick
            .New(FakeCommandDrafts.Token(4), Call(), new CommandVersion(current, 2), page)
            .WithPicked(new CommandVersion(old, 1), _later);

        var draft = CommandDraft.From(pick, Some(current), _ => true, _later);

        draft.Token.ShouldBe(pick.Token);
        draft.Text.ShouldBe("old");
        draft.Access.Allow.ShouldBe([Members]);
        draft.OpenedAt.ShouldBe(Some(current.CreatedAt));
        draft.Changed.ShouldBeTrue();
    }
}
