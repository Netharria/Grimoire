// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using JetBrains.Annotations;

namespace Grimoire.Features.Shared.Modules;

/// <summary><c>/Modules Set</c>'s choices: every module but General, which is always on.</summary>
public enum ModuleChoice
{
    [ChoiceDisplayName("Leveling")] Leveling,
    [ChoiceDisplayName("User log")] UserLog,
    [ChoiceDisplayName("Moderation")] Moderation,
    [ChoiceDisplayName("Message log")] MessageLog,
    [ChoiceDisplayName("Custom commands")] Commands,
    [ChoiceDisplayName("Spam filter")] AntiSpam
}

[Command("Modules")]
[RequireGuild]
[RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
internal sealed class ModuleCommands(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("View")]
    [Description("View the current states of the modules.")]
    [PrivateReply]
    public Task ViewAsync(CommandContext ctx)
        => runner.Run(ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            ViewModules<CommandRuntime>.Run);

    [UsedImplicitly]
    [Command("Set")]
    [Description("Enable or Disable a module.")]
    public Task SetAsync(CommandContext ctx,
        [Parameter("module")] [Description("The module to enable or disable.")]
        ModuleChoice module,
        [Parameter("enable")] [Description("Whether to enable or disable the module.")]
        bool enable)
        => runner.Run(ctx,
            (invocation, call) => SetModuleRequest.Validate(invocation, new SetModuleInput(call, module, enable)),
            SetModule<CommandRuntime>.Run);
}
