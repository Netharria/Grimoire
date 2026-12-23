// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.CustomCommands.History;
using Grimoire.Features.CustomCommands.Learn;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.CustomCommands;

/// <summary>
///     The editor's and the version picker's buttons, menus and modal submits, handed to the interaction runner with
///     their routes. An interaction whose custom id isn't <c>cc:…</c> is someone else's.
/// </summary>
public sealed class CommandEditorEvents(InteractionRunner runner)
    : IEventHandler<ComponentInteractionCreatedEventArgs>,
        IEventHandler<ModalSubmittedEventArgs>
{
    public Task HandleEventAsync(
        DiscordClient sender,
        ComponentInteractionCreatedEventArgs eventArgs
    ) => runner.Run(eventArgs, EditorRoutes<GrimoireRuntime>.Of);

    public Task HandleEventAsync(DiscordClient sender, ModalSubmittedEventArgs eventArgs) =>
        runner.Run(eventArgs, EditorRoutes<GrimoireRuntime>.Of);
}

/// <summary>
///     Which route answers a custom id. Every route is the Commands module's and needs Manage Server, as
///     <c>/Commands Learn</c> and <c>/Commands History</c> do, checked against the presser's permissions at each
///     press.
/// </summary>
public static class EditorRoutes<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ICommandCatalogIO>,
        Has<Eff<RT>, ICommandDraftsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ISettingsIO>
{
    /// <summary>
    ///     The route for <paramref name="id" />; the version menu's page entries are the <c>page</c> route. Pure.
    /// </summary>
    [Pure]
    public static Option<InteractionRoute<RT>> Of(InteractionId id, Seq<string> values) =>
        id.Feature != EditorIds.Feature
            ? None
            : id.Action switch
            {
                EditorIds.Edit => Route(EditorIds.Edit, EditDraft<RT>.Edit),
                EditorIds.Submit => Route(EditorIds.Submit, EditDraft<RT>.Submit),
                EditorIds.Colour => Route(EditorIds.Colour, EditDraft<RT>.Colour),
                EditorIds.ColourSubmit => Route(EditorIds.ColourSubmit, EditDraft<RT>.ColourSubmit),
                EditorIds.Format => Route(EditorIds.Format, EditDraft<RT>.Format),
                EditorIds.Allow => Route(EditorIds.Allow, EditDraft<RT>.Allow),
                EditorIds.Deny => Route(EditorIds.Deny, EditDraft<RT>.Deny),
                EditorIds.Cancel => Route(EditorIds.Cancel, SessionAnswers<RT>.Cancel),
                EditorIds.Save => Route(EditorIds.Save, SaveDraft<RT>.Save),
                EditorIds.SaveAnyway => Route(EditorIds.SaveAnyway, SaveDraft<RT>.SaveAnyway),
                EditorIds.Pick when values.Head.Exists(IsPageEntry) => Route(
                    EditorIds.Page,
                    PickVersion<RT>.Page
                ),
                EditorIds.Pick => Route(EditorIds.Pick, PickVersion<RT>.Pick),
                EditorIds.Restore => Route(EditorIds.Restore, PickVersion<RT>.Restore),
                EditorIds.RestoreAnyway => Route(
                    EditorIds.RestoreAnyway,
                    PickVersion<RT>.RestoreAnyway
                ),
                EditorIds.EditVersion => Route(EditorIds.EditVersion, PickVersion<RT>.Edit),
                EditorIds.Open => Route(EditorIds.Open, OpenEditor<RT>.Launched),
                EditorIds.History => Route(EditorIds.History, OpenPicker<RT>.Launched),
                _ => None,
            };

    private static Option<InteractionRoute<RT>> Route(
        string name,
        Func<Interaction, ModeratorCall, Eff<RT, Answer>> act
    ) => new InteractionRoute<RT>(name, Module.Commands, DiscordPermission.ManageGuild, act);

    private static bool IsPageEntry(string value) => value is EditorIds.Older or EditorIds.Newer;
}
