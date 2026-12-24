// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Features.Shared.Editors;
using Grimoire.Features.Shared.ListEditor;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;
using Editor = Grimoire.Features.Shared.ListEditor.ApplyListChange;

namespace Grimoire.UnitTests.Features.Shared.ListEditor;

/// <summary>The shared list editor, through the diagnostics ignore list's description.</summary>
public sealed class ListEditorTests
{
    private static readonly ListTarget _helpers = new ListTarget.Role(new RoleId(401));
    private static readonly ListTarget _someone = new ListTarget.Member(new UserId(77));

    private static readonly ListEditorSet<DiagnosticsIgnoreList> _set =
        DiagnosticsIgnoreEditor.List;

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
            .ShouldBe([_helpers, _someone]);

    [Fact]
    public void TheEditor_ListsTheEntries_WithAnAddAndARemoveMenu()
    {
        var view = ListEditorView.Of(_set, [_helpers, _someone], 0, "", At);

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
        Text(ListEditorView.Of(_set, [], 0, "", At), 1).ShouldBe(_set.Empty);
        var many = toSeq(
            Enumerable.Range(1, 30).Select(id => new ListTarget.Member(new UserId((ulong)id)).As())
        );

        var second = ListEditorView.Of(_set, many, 1, "", At);

        Text(second, 1).Split('\n').Length.ShouldBe(10);
        Text(second, 2).ShouldBe("-# Page 2 of 2");
    }

    [Fact]
    public void TheStatus_NamesWhatChanged_AndWhatDidnt()
    {
        Editor
            .Status(ListChange.Add, [_helpers, _someone], [_helpers])
            .ShouldBe("Added <@&401>.\n<@77> was already on the list.");
        Editor
            .Status(ListChange.Remove, [_helpers, _someone], [])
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
                    _set,
                    ListChange.Add,
                    [_helpers, _someone],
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
                ApplyListChange<GrimoireRuntime>.Run(
                    _set,
                    ListChange.Remove,
                    [_helpers],
                    0,
                    TheCall
                )
            )
            .ShouldSucceed();

        answer.Log.IsNone.ShouldBeTrue();
        this._env.Settings.Versions<DiagnosticsIgnoreList>(Guild).IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void TheRoutes_CarryTheListsModuleAndPermission()
    {
        var route = ListEditorRoutes<GrimoireRuntime>
            .Of(_set, new InteractionId("diag", "remove", "0"))
            .ShouldBeSome();

        route.Name.ShouldBe("diagnostics_ignores.remove");
        route.Requires.ShouldBe(DiscordPermission.ManageGuild);
        ListEditorRoutes<GrimoireRuntime>
            .Of(_set, new InteractionId("diag", "never", "0"))
            .IsNone.ShouldBeTrue();
    }

    private static IEnumerable<string> Texts(DiscordInteractionResponseBuilder message) =>
        message.Components.OfType<DiscordTextDisplayComponent>().Select(text => text.Content);

    [Fact]
    public async Task Opening_AndTheOpenButton_ShowTheFirstPage_WithNoStatus()
    {
        var plain = await this
            ._env.Run(OpenListEditor<GrimoireRuntime>.View(_set, TheCall, 0, string.Empty))
            .ShouldSucceed();

        var opening = await this
            ._env.Run(OpenListEditor<GrimoireRuntime>.Run(_set, TheCall))
            .ShouldSucceed();
        var pressed = await this
            ._env.Run(
                ListEditorRoutes<GrimoireRuntime>
                    .Of(_set, new InteractionId("diag", SettingsEditorIds.Open, "0"))
                    .ShouldBeSome()
                    .Act(Pressed, TheCall)
            )
            .ShouldSucceed();

        Texts(opening.ShouldBeOfType<Opening.Message>().Content).ShouldBe(Texts(plain));
        Texts(pressed.ShouldBeOfType<Answer.Private>().Message).ShouldBe(Texts(plain));
    }

    private static Interaction Pressed =>
        new(
            Slash("interaction"),
            new InteractionId("diag", SettingsEditorIds.Open, "0"),
            InteractionSource.Component,
            true,
            [],
            [],
            None
        );
}
