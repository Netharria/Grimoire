// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Features.Shared.ListEditor;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared.ListEditor;

using Editor = Grimoire.Features.Shared.ListEditor.ApplyListChange;

/// <summary>The shared list editor, through the diagnostics ignore list's description.</summary>
public sealed class ListEditorTests
{
    private static readonly ListTarget Helpers = new ListTarget.Role(new RoleId(401));
    private static readonly ListTarget Someone = new ListTarget.Member(new UserId(77));

    private static readonly ListEditorSet<DiagnosticsIgnoreList> Set = DiagnosticsIgnoreEditor.List;

    private readonly TestEnv _env = new();

    private static ModeratorCall TheCall =>
        ModeratorCall.Of(Slash("interaction"), Call()).ShouldSucceed();

    private static string Text(DiscordInteractionResponseBuilder message, int index) =>
        message.Components.OfType<DiscordTextDisplayComponent>().ElementAt(index).Content;

    private static Interaction Picked(Seq<string> values, params ulong[] roles) =>
        new(
            Slash("interaction"),
            new InteractionId("diag", "add", "0"),
            InteractionSource.Component,
            true,
            values,
            [],
            None
        )
        {
            ResolvedRoles = toSet(roles),
        };

    [Fact]
    public void APick_IsARoleWhenResolvedAsOne_ElseAMember_WithoutEveryone() =>
        Editor
            .Picked(Picked(["401", "77", Guild.Value.ToString(), "401"], 401), Guild)
            .ShouldBe([Helpers, Someone]);

    [Fact]
    public void TheEditor_ListsTheEntries_WithAnAddAndARemoveMenu()
    {
        var view = ListEditorView.Of(Set, [Helpers, Someone], 0, "", At);

        Text(view, 1).ShouldBe("<@&401>\n<@77>");
        view.Components.OfType<DiscordActionRowComponent>()
            .SelectMany(row => row.Components)
            .Select(component => (component.CustomId, component.GetType()))
            .ShouldBe([
                ("diag:add:0.0", typeof(DiscordMentionableSelectComponent)),
                ("diag:remove:0.0", typeof(DiscordMentionableSelectComponent)),
            ]);
    }

    [Fact]
    public void AnEmptyList_SaysSo_AndALongOneIsPaged()
    {
        Text(ListEditorView.Of(Set, [], 0, "", At), 1).ShouldBe(Set.Empty);
        var many = toSeq(
            Enumerable
                .Range(1, 30)
                .Select(ListTarget (id) => new ListTarget.Member(new UserId((ulong)id)))
        );

        var second = ListEditorView.Of(Set, many, 1, "", At);

        Text(second, 1).Split('\n').Length.ShouldBe(10);
        Text(second, 2).ShouldBe("-# Page 2 of 2");
    }

    [Fact]
    public void TheStatus_NamesWhatChanged_AndWhatDidnt()
    {
        Editor
            .Status(ListChange.Add, [Helpers, Someone], [Helpers])
            .ShouldBe("Added <@&401>.\n<@77> was already on the list.");
        Editor
            .Status(ListChange.Remove, [Helpers, Someone], [])
            .ShouldBe("<@&401>, <@77> weren't on the list.");
        Editor.Status(ListChange.Add, [], []).ShouldBe(Editor.Everyone);
    }

    [Fact]
    public async Task Add_WritesOnce_RedrawsAndLogsWhatItAdded()
    {
        this._env.Settings.Has(
            Guild,
            DiagnosticsIgnoreList.Empty.Add([new DiagnosticsTarget.Member(new UserId(77))]).Document
        );

        var answer = await this
            ._env.Run(
                ApplyListChange<GrimoireRuntime>.Run(
                    Set,
                    ListChange.Add,
                    [Helpers, Someone],
                    0,
                    TheCall
                )
            )
            .ShouldSucceed();

        this._env.Settings.Versions<DiagnosticsIgnoreList>(Guild)
            .Last.ShouldBeSome()
            .Document.Roles.ShouldBe(Set(new RoleId(401)));
        Text(answer.ShouldBeOfType<Answer.Update>().Message, 1).ShouldBe("<@&401>\n<@77>");
        answer
            .Log.ShouldBeSome()
            .Message.Embeds.Single()
            .Description.ShouldBe($"<@{Moderator}> added <@&401> to the diagnostics ignore list.");
    }

    [Fact]
    public async Task ARemoveThatChangesNothing_LogsNothing()
    {
        var answer = await this
            ._env.Run(
                ApplyListChange<GrimoireRuntime>.Run(Set, ListChange.Remove, [Helpers], 0, TheCall)
            )
            .ShouldSucceed();

        answer.Log.IsNone.ShouldBeTrue();
        this._env.Settings.Versions<DiagnosticsIgnoreList>(Guild).IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void TheRoutes_CarryTheListsModuleAndPermission()
    {
        var route = ListEditorRoutes<GrimoireRuntime>
            .Of(Set, new InteractionId("diag", "remove", "0"))
            .ShouldBeSome();

        route.Name.ShouldBe("diagnostics_ignores.remove");
        route.Requires.ShouldBe(DiscordPermission.ManageGuild);
        ListEditorRoutes<GrimoireRuntime>
            .Of(Set, new InteractionId("diag", "never", "0"))
            .IsNone.ShouldBeTrue();
    }
}
