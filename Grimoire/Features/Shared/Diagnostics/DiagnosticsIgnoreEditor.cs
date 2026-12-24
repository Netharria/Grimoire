// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Editors;
using Grimoire.Features.Shared.ListEditor;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;
using LanguageExt;

namespace Grimoire.Features.Shared.Diagnostics;

internal sealed partial class DiagnosticsCommands
{
    /// <summary>
    ///     <c>/Diagnostics Ignore</c>: the roles and members the diagnostics leave out of Moderation's checks. Edit
    ///     opens the list editor (as text, a launcher); View replies publicly. Moderation's, so gated on it.
    /// </summary>
    [Command("Ignore")]
    [ModuleGate(Module.Moderation)]
    [Description("Manage the roles and members that the diagnostics leave out.")]
    internal sealed partial class IgnoreCommands(CommandRunner runner)
    {
        [UsedImplicitly]
        [Command("Edit")]
        [Description("Choose the roles or members the diagnostics leave out.")]
        public Task EditAsync(CommandContext ctx) =>
            runner.Open(
                ctx,
                (invocation, call) => ModeratorCall.Of(invocation, call),
                call => OpenListEditor<CommandRuntime>.Run(DiagnosticsIgnoreEditor.List, call),
                DiagnosticsIgnoreEditor.Launcher
            );
    }
}

/// <summary>The roles and members the diagnostics leave out, as a list editor.</summary>
public static class DiagnosticsIgnoreEditor
{
    /// <summary>The public reply of the text command: its button opens the editor privately.</summary>
    [System.Diagnostics.Contracts.Pure]
    public static Reply Launcher(ModeratorCall call) =>
        EditorLauncher.Of(
            "Diagnostics ignore list",
            $"{MentionText.Of(call.Acting.Moderator)} asked to edit it.",
            DiagnosticsIgnoreEditor.List.Open,
            "✏️ Open the editor"
        );

    public static ListEditorSet<DiagnosticsIgnoreList> List =>
        new(
            "diag",
            "diagnostics_ignores",
            "Diagnostics · ignored roles and members",
            "The diagnostics leave these out of Moderation's checks, e.g. moderators who may speak in locked channels. "
                + "Administrator roles are always left out.",
            "the diagnostics ignore list",
            "*No roles or members are ignored.*",
            "Ignore these roles or members…",
            "Stop ignoring these roles or members…",
            Module.Moderation,
            DiscordPermission.ManageGuild,
            Items,
            (ignores, picked) => Changed(picked, ignores.Add(picked.Map(Of))),
            (ignores, picked) => Changed(picked, ignores.Remove(picked.Map(Of)))
        );

    /// <summary>The ignored roles, then the ignored members, each by id.</summary>
    [System.Diagnostics.Contracts.Pure]
    public static Seq<ListTarget> Items(DiagnosticsIgnoreList ignores) =>
        toSeq(
            ignores
                .Roles.OrderBy(role => role.Value)
                .Select(role => new ListTarget.Role(role).As())
                .ToArray()
        )
        + toSeq(
            ignores
                .Members.OrderBy(member => member.Value)
                .Select(member => new ListTarget.Member(member).As())
                .ToArray()
        );

    private static DiagnosticsTarget Of(ListTarget target) =>
        target switch
        {
            ListTarget.Member member => new DiagnosticsTarget.Member(member.Id),
            ListTarget.Role role => new DiagnosticsTarget.Role(role.Id),
        };

    private static (DiagnosticsIgnoreList, Seq<ListTarget>) Changed(
        Seq<ListTarget> picked,
        (DiagnosticsIgnoreList Document, IReadOnlyList<DiagnosticsTarget> Changed) result
    )
    {
        var changed = toHashSet(result.Changed);
        return (result.Document, picked.Filter(target => changed.Contains(Of(target))));
    }
}

/// <summary>Answers the diagnostics ignore list's editor.</summary>
public sealed class DiagnosticsIgnoreEditorEvents(InteractionRunner runner)
    : IEventHandler<ComponentInteractionCreatedEventArgs>
{
    public Task HandleEventAsync(
        DiscordClient sender,
        ComponentInteractionCreatedEventArgs eventArgs
    ) =>
        runner.Run(eventArgs, (id, _) =>
            ListEditorRoutes<GrimoireRuntime>.Of(DiagnosticsIgnoreEditor.List, id)
        );
}
