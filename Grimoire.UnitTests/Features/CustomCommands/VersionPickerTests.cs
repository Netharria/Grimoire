// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.CustomCommands.History;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;

namespace Grimoire.UnitTests.Features.CustomCommands;

/// <summary>The version menu's labels and pages, menu values and custom ids.</summary>
public sealed class VersionPickerTests
{
    private static readonly DateTimeOffset _at = new(2027, 1, 4, 18, 30, 0, TimeSpan.Zero);

    private static VersionPage Page(int from, int to, int total) =>
        new(
            toSeq(
                Enumerable
                    .Range(from, to - from + 1)
                    .Reverse()
                    .Select(number => new VersionEntry(_at.AddDays(number), None, number))
            ),
            total
        );

    [Fact]
    public void Label_NamesTheNumberDateAndAuthor_AndMarksTheCurrent()
    {
        VersionPicker
            .Label(new VersionEntry(_at, Some("Mara"), 3), 3)
            .ShouldBe("v3 — Jan 4, 2027 by Mara (current)");
        VersionPicker.Label(new VersionEntry(_at, None, 1), 3).ShouldBe("v1 — Jan 4, 2027");
    }

    [Fact]
    public void Label_IsCutToDiscordsLimit() =>
        VersionPicker
            .Label(new VersionEntry(_at, Some(new string('a', 200)), 1), 3)
            .Length.ShouldBe(100);

    [Fact]
    public void TheNewestPage_HasOnlyOlder()
    {
        var page = Page(8, 30, 30);

        page.HasNewer.ShouldBeFalse();
        page.HasOlder.ShouldBeTrue();
        page.OlderFrom.ShouldBe(7);
    }

    [Fact]
    public void AMiddlePage_PagesBothWays()
    {
        var page = Page(10, 32, 60);

        page.HasNewer.ShouldBeTrue();
        page.NewerFrom.ShouldBe(55);
        page.OlderFrom.ShouldBe(9);
    }

    [Fact]
    public void TheNewerPage_StopsAtTheNewest() => Page(20, 42, 50).NewerFrom.ShouldBe(50);

    [Fact]
    public void AVersion_RoundTripsThroughItsMenuValue() =>
        CustomCommandVersion
            .Parse(new CustomCommandVersion(_at).Value)
            .ShouldBe(Some(new CustomCommandVersion(_at)));

    [Theory]
    [InlineData("older")]
    [InlineData("-5")]
    [InlineData("99999999999999999999")]
    [InlineData(null)]
    public void AValueThatIsntAVersion_IsNone(string? value) =>
        CustomCommandVersion.Parse(value).IsNone.ShouldBeTrue();

    [Fact]
    public void AnInteractionId_RoundTrips() =>
        InteractionId
            .Parse(new InteractionId("cc", "save", "abc12345").ToString())
            .ShouldBe(Some(new InteractionId("cc", "save", "abc12345")));

    [Theory]
    [InlineData("cc:save")]
    [InlineData("cc::abc")]
    [InlineData("")]
    public void ACustomIdOfAnotherShape_IsNotOurs(string id) =>
        InteractionId.Parse(id).IsNone.ShouldBeTrue();

    [Fact]
    public void AToken_KeepsAnyFurtherSeparators() =>
        InteractionId.Parse("cc:open:a:b").ShouldBe(Some(new InteractionId("cc", "open", "a:b")));

    [Fact]
    public void TheRoutes_AnswerOnlyOurFeature()
    {
        EditorRoutes<GrimoireRuntime>
            .Of(new InteractionId("xp", "save", "t"), [])
            .IsNone.ShouldBeTrue();
        EditorRoutes<GrimoireRuntime>
            .Of(new InteractionId("cc", "nope", "t"), [])
            .IsNone.ShouldBeTrue();
    }

    [Fact]
    public void TheVersionMenusPageEntries_AreThePageRoute()
    {
        var id = new InteractionId(EditorIds.Feature, EditorIds.Pick, "t");

        EditorRoutes<GrimoireRuntime>
            .Of(id, [EditorIds.Older])
            .ShouldBeSome()
            .Name.ShouldBe(EditorIds.Page);
        EditorRoutes<GrimoireRuntime>.Of(id, ["123"]).ShouldBeSome().Name.ShouldBe(EditorIds.Pick);
    }

    [Fact]
    public void EveryRoute_IsTheCommandsModules_AndNeedsManageServer()
    {
        foreach (
            var action in new[]
            {
                EditorIds.Edit,
                EditorIds.Submit,
                EditorIds.Colour,
                EditorIds.ColourSubmit,
                EditorIds.Format,
                EditorIds.Allow,
                EditorIds.Deny,
                EditorIds.Save,
                EditorIds.SaveAnyway,
                EditorIds.Cancel,
                EditorIds.Pick,
                EditorIds.Restore,
                EditorIds.RestoreAnyway,
                EditorIds.EditVersion,
            }
        )
        {
            var route = EditorRoutes<GrimoireRuntime>
                .Of(new InteractionId(EditorIds.Feature, action, "t"), [])
                .ShouldBeSome();
            route.Gate.ShouldBe(Module.Commands);
            route.Requires.ShouldBe(DiscordPermission.ManageGuild);
        }
    }

    [Fact]
    public void EveryCustomId_FitsDiscordsLimit() =>
        EditorIds
            .Of(EditorIds.RestoreAnyway, DraftToken.New())
            .Length.ShouldBeLessThanOrEqualTo(InteractionId.MaxLength);
}
