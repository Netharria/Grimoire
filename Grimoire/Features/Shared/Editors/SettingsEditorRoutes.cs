// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Shared.Editors;

/// <summary>
///     A settings editor's routes: <c>open</c> (the launcher's button, a new private editor) and <c>page</c> through the
///     editor's view, and its menus through its own table. Each carries the editor's module and permission.
/// </summary>
public static class SettingsEditorRoutes<RT>
{
    /// <summary>The route for <paramref name="id" /> when its feature is <paramref name="feature" />. Pure.</summary>
    /// <param name="editor">The bounded telemetry name the route's name starts with.</param>
    /// <param name="view">The editor on a page, with no status.</param>
    /// <param name="menus">The editor's other actions, by action and page; None for an action it doesn't have.</param>
    [Pure]
    public static Option<InteractionRoute<RT>> Of(
        InteractionId id,
        string feature,
        string editor,
        Module module,
        DiscordPermission permission,
        Func<ModeratorCall, int, Eff<RT, DiscordInteractionResponseBuilder>> view,
        Func<string, int, Option<Func<Interaction, ModeratorCall, Eff<RT, Answer>>>> menus
    ) =>
        id.Feature != feature
            ? None
            : from page in SettingsEditorIds.PageOf(id)
            from act in Act(id.Action, page, view, menus)
            select new InteractionRoute<RT>($"{editor}.{id.Action}", module, permission, act);

    private static Option<Func<Interaction, ModeratorCall, Eff<RT, Answer>>> Act(
        string action,
        int page,
        Func<ModeratorCall, int, Eff<RT, DiscordInteractionResponseBuilder>> view,
        Func<string, int, Option<Func<Interaction, ModeratorCall, Eff<RT, Answer>>>> menus
    ) =>
        action switch
        {
            SettingsEditorIds.Open => Some<Func<Interaction, ModeratorCall, Eff<RT, Answer>>>(
                (_, call) => view(call, 0).Map(Answer (shown) => new Answer.Private(shown))
            ),
            SettingsEditorIds.Page => Some<Func<Interaction, ModeratorCall, Eff<RT, Answer>>>(
                (_, call) => view(call, page).Map(Answer (shown) => new Answer.Update(shown))
            ),
            _ => menus(action, page),
        };
}
