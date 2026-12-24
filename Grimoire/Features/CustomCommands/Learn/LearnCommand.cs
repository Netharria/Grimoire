// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.CustomCommands.Learn;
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
        [Command("Learn")]
        [Description("Write a new command, or change one, in an editor with a preview.")]
        public Task Learn(
            CommandContext ctx,
            [MinMaxLength(1, 24)]
            [SlashAutoCompleteProvider<CommandNameChoices>]
            [Parameter("name")]
            [Description("The command's name: members use it as !name or /command name.")]
                string name
        ) =>
            runner.Open(
                ctx,
                (invocation, call) =>
                    LearnRequest.Validate(
                        invocation,
                        new LearnInput(call, name, ctx.Extension.IsBuiltInCommandName(name.Trim()))
                    ),
                OpenEditor<CommandRuntime>.Run,
                OpenEditor<CommandRuntime>.Launcher
            );
    }
}

namespace Grimoire.Features.CustomCommands.Learn
{
    /// <summary>
    ///     <c>/Commands Learn name</c>: a draft of the command as it is now, kept for the moderator. A new name opens the
    ///     modal for its text; an existing one opens the editor on its current version.
    /// </summary>
    public static class OpenEditor<RT>
        where RT : Has<Eff<RT>, ICommandCatalogIO>,
            Has<Eff<RT>, ICommandDraftsIO>,
            Has<Eff<RT>, IDiscordIO>,
            Has<Eff<RT>, ITelemetryIO>
    {
        /// <summary>A launcher's press: the same opening, for whoever pressed it.</summary>
        public static Eff<RT, Answer> Launched(Interaction interaction, ModeratorCall call) =>
            from request in Effect.Validated<RT, LearnRequest>(
                LearnRequest.Of(call, interaction.Id.Token)
            )
            from opening in Run(request)
            select Answer.Of(opening);

        public static Eff<RT, Opening> Run(LearnRequest request) =>
            from current in CommandCatalog<RT>.Find(request.Call.Guild, request.Name)
            from roles in ExistingRoles<RT>.Of(
                request.Call.Guild,
                current.Map(command => command.Access)
            )
            from token in CommandDrafts<RT>.NewToken
            let draft = CommandDraft.New(token, request.Call, request.Name, current, roles)
            from _ in CommandDrafts<RT>.Put(new EditorSession.Editing(draft), request.Call.At)
            select Opening(draft);

        private static Opening Opening(CommandDraft draft) =>
            draft.Current.IsSome
                ? new Opening.Message(EditorView.Of(draft))
                : new Opening.Modal(EditorView.Modal(draft));

        /// <summary>The public reply of text <c>!commands learn name</c>: its button opens the editor.</summary>
        [Pure]
        public static Reply Launcher(LearnRequest request) =>
            EditorLauncher.Of(
                $"!{request.Name}",
                $"{MentionText.Of(request.Call.Acting.Moderator)} asked to edit it.",
                new InteractionId(EditorIds.Feature, EditorIds.Open, request.Name.Value),
                "✏️ Open the editor"
            );
    }

    /// <summary>The command to open the editor on.</summary>
    public sealed record LearnRequest
    {
        private LearnRequest(ModeratorCall call, CustomCommandName name)
        {
            this.Call = call;
            this.Name = name;
        }

        public ModeratorCall Call { get; }
        public CustomCommandName Name { get; }

        /// <summary>
        ///     A launcher's press: the name was checked when the launcher was posted, and is read back from its button.
        ///     Pure.
        /// </summary>
        [Pure]
        public static Validation<Error, LearnRequest> Of(ModeratorCall call, string name) =>
            CustomCommandName.Create(name).Map(valid => new LearnRequest(call, valid));

        /// <summary>A valid name that isn't one of Grimoire's own commands. Pure.</summary>
        [Pure]
        public static Validation<Error, LearnRequest> Validate(
            Invocation invocation,
            LearnInput input
        ) =>
            from call in ModeratorCall.Of(invocation, input.Call)
            from name in CustomCommandName
                .Create(input.Name)
                .Bind(name =>
                    input.IsBuiltIn
                        ? Fail<Error, CustomCommandName>(new Invalid(LearnCommand.BuiltIn(name)))
                        : Success<Error, CustomCommandName>(name)
                )
            select new LearnRequest(call, name);
    }

    public static class LearnCommand
    {
        [Pure]
        public static string BuiltIn(CustomCommandName name) =>
            $"`{name}` is the name of one of Grimoire's own commands, so a custom command can't use it.";
    }

    /// <summary><c>/Commands Learn</c>'s name, as typed, and whether it's one of Grimoire's own commands.</summary>
    public sealed record LearnInput(ModeratorCallInput Call, string Name, bool IsBuiltIn);
}
