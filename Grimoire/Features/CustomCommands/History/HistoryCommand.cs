// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.CustomCommands.History;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Editors;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.CustomCommands
{
    public partial class CustomCommandSettings
    {
        [UsedImplicitly]
        [RequireGuild]
        [ModuleGate(Module.Commands)]
        [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
        [Command("History")]
        [Description("Browse a command's versions, and restore or edit one.")]
        public Task History(
            CommandContext ctx,
            [SlashAutoCompleteProvider<CommandNameChoices>]
            [Parameter("name")]
            [Description("The name of the command to view history for.")]
                CustomCommandName name
        ) =>
            runner.Open(
                ctx,
                (invocation, call) =>
                    ModeratorCall
                        .Of(invocation, call)
                        .Map(validated => new HistoryRequest(validated, name)),
                OpenPicker<CommandRuntime>.Run,
                OpenPicker<CommandRuntime>.Launcher
            );
    }
}

namespace Grimoire.Features.CustomCommands.History
{
    /// <summary>
    ///     <c>/Commands History name</c>: a private version picker on the newest version, with the newest
    ///     <see cref="VersionPage.Size" /> in its menu.
    /// </summary>
    public static class OpenPicker<RT>
        where RT : Has<Eff<RT>, IDatabaseIO>,
            Has<Eff<RT>, ICommandDraftsIO>,
            Has<Eff<RT>, ITelemetryIO>
    {
        /// <summary>A launcher's press: the same picker, for whoever pressed it.</summary>
        public static Eff<RT, Answer> Launched(Interaction interaction, ModeratorCall call) =>
            from name in Effect.Validated<RT, CustomCommandName>(
                CustomCommandName.Create(interaction.Id.Token)
            )
            from opening in Run(new HistoryRequest(call, name))
            select Answer.Of(opening);

        public static Eff<RT, Opening> Run(HistoryRequest request) =>
            from page in Versions<RT>.Page(request.Call.Guild, request.Name, None)
            from newest in Effect.Require<RT, VersionEntry>(
                page.Entries.Head,
                new NotFound(CustomCommandEmbeds.NotFound(request.Name))
            )
            from version in Versions<RT>.Version(request.Call.Guild, request.Name, newest)
            from token in CommandDrafts<RT>.NewToken
            let pick = VersionPick.New(token, request.Call, version, page)
            from _ in CommandDrafts<RT>.Put(new EditorSession.Browsing(pick), request.Call.At)
            select (Opening)new Opening.Message(VersionPicker.Of(pick));

        /// <summary>The public reply of text <c>!commands history name</c>: its button opens the version picker.</summary>
        [Pure]
        public static Reply Launcher(HistoryRequest request) =>
            EditorLauncher.Of(
                $"!{request.Name}'s versions",
                $"{MentionText.Of(request.Call.Acting.Moderator)} asked to browse them.",
                new InteractionId(EditorIds.Feature, EditorIds.History, request.Name.Value),
                "🕘 Browse versions"
            );
    }

    /// <summary>The command whose versions to browse.</summary>
    public sealed record HistoryRequest(ModeratorCall Call, CustomCommandName Name);

    /// <summary>The version picker's reads.</summary>
}
