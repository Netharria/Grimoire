// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Editors;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.ListEditor;

/// <summary>
///     The list editor's routes for one list: <c>open</c> (the launcher's button, a new private editor), <c>page</c>,
///     <c>add</c> and <c>remove</c>. Each carries the list's module and permission.
/// </summary>
public static class ListEditorRoutes<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    /// <summary>The route for <paramref name="id" /> when it's one of <paramref name="set" />'s. Pure.</summary>
    [Pure]
    public static Option<InteractionRoute<RT>> Of<TDoc>(ListEditorSet<TDoc> set, InteractionId id)
        where TDoc : class, ISettingsDocument<TDoc> =>
        SettingsEditorRoutes<RT>.Of(
            id,
            set.Feature,
            set.Editor,
            set.Module,
            set.Permission,
            (call, page) => OpenListEditor<RT>.View(set, call, page, string.Empty),
            (action, page) => Menu(set, action, page)
        );

    private static Option<Func<Interaction, ModeratorCall, Eff<RT, Answer>>> Menu<TDoc>(
        ListEditorSet<TDoc> set,
        string action,
        int page
    )
        where TDoc : class, ISettingsDocument<TDoc> =>
        action switch
        {
            ListEditorIds.Add => Change(set, ListChange.Add, page),
            ListEditorIds.Remove => Change(set, ListChange.Remove, page),
            _ => None,
        };

    private static Option<Func<Interaction, ModeratorCall, Eff<RT, Answer>>> Change<TDoc>(
        ListEditorSet<TDoc> set,
        ListChange change,
        int page
    )
        where TDoc : class, ISettingsDocument<TDoc> =>
        Some<Func<Interaction, ModeratorCall, Eff<RT, Answer>>>(
            (interaction, call) =>
                ApplyListChange<RT>.Run(
                    set,
                    change,
                    ApplyListChange.Picked(interaction, call.Guild),
                    page,
                    call
                )
        );
}
