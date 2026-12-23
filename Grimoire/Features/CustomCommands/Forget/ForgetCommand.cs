// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.CustomCommands.Forget;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildLog;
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
        [Command("Forget")]
        [Description("Forget a command that you have saved.")]
        public Task Forget(
            CommandContext ctx,
            [SlashAutoCompleteProvider<CommandNameChoices>]
            [Parameter("name")]
            [Description("The name of the command to forget.")]
                CustomCommandName name
        ) =>
            runner.Run(
                ctx,
                (invocation, call) =>
                    ModeratorCall
                        .Of(invocation, call)
                        .Map(validated => new ForgetRequest(validated, name)),
                ForgetCommand<CommandRuntime>.Run
            );
    }
}

namespace Grimoire.Features.CustomCommands.Forget
{
    /// <summary><c>/Commands Forget</c>: one statement; a name with nothing to delete was already forgotten.</summary>
    public static class ForgetCommand<RT>
        where RT : Has<Eff<RT>, IDatabaseIO>,
            Has<Eff<RT>, ICommandCatalogIO>,
            Has<Eff<RT>, ITelemetryIO>
    {
        public static Eff<RT, Reply> Run(ForgetRequest request) =>
            Db<RT>
                .WriteReturning<int>(CustomCommandSql.Forget(request.Call.Guild, request.Name))
                .Bind(versions =>
                    versions == 0
                        ? Eff<RT, Reply>.Pure(ForgetCommand.AlreadyForgotten(request.Name))
                        : CommandCatalog<RT>
                            .Forget(request.Call.Guild)
                            .Map(_ => ForgetCommand.Forgotten(request.Call, request.Name))
                );
    }

    public static class ForgetCommand
    {
        [Pure]
        public static Reply AlreadyForgotten(CustomCommandName name) =>
            Reply.Of(GrimoireColor.Green, $"Command `{name}` was already forgotten.");

        [Pure]
        public static Reply Forgotten(ModeratorCall call, CustomCommandName name) =>
            Reply
                .Of(GrimoireColor.Green, $"Removed command {name}")
                .Logged(
                    GuildLogMessage.Text(
                        call.Guild,
                        GuildLogType.Moderation,
                        call.At,
                        $"{MentionText.Of(call.Acting.Moderator)} asked {MentionText.Of(call.Acting.Bot.User.Id)} to forget "
                            + $"command `{name}`.",
                        GrimoireColor.Purple
                    )
                );
    }

    /// <summary>The command to forget, every version and every use.</summary>
    public sealed record ForgetRequest(ModeratorCall Call, CustomCommandName Name);
}
