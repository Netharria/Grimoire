// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;

namespace Grimoire.Features.Leveling.Ignores;

/// <summary><c>/Ignore</c>: the shell. Every subcommand needs Manage Server and the Leveling module.</summary>
[Command("Ignore")]
[Description("Commands for updating and viewing the server ignore list.")]
[RequireGuild]
[ModuleGate(Module.Leveling)]
internal sealed class IgnoreCommands(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Add")]
    [Description("Adds users, channels or roles to the ignored xp list. As text: !ignore add #channel @role @user")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    public Task AddAsync(CommandContext ctx,
        [Parameter("channel")] [Description("The channel to ignore.")]
        IgnoreLead? channel = null,
        [VariadicArgument(24)] [Parameter("items")] [Description("The users or roles to ignore.")]
        SnowflakeObject[]? items = null)
        => Change(ctx, IgnoreDirection.Ignore, channel, items);

    [UsedImplicitly]
    [Command("Remove")]
    [Description("Removes users, channels or roles from the ignored xp list. As text: !ignore remove @user")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    public Task RemoveAsync(CommandContext ctx,
        [Parameter("channel")] [Description("The channel to remove from the ignore xp list.")]
        IgnoreLead? channel = null,
        [VariadicArgument(24)]
        [Parameter("items")]
        [Description("The users or roles to remove from the ignore xp list.")]
        SnowflakeObject[]? items = null)
        => Change(ctx, IgnoreDirection.Unignore, channel, items);

    [UsedImplicitly]
    [Command("View")]
    [Description("Displays all ignored users, channels and roles on this server.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    public Task ViewAsync(CommandContext ctx)
        => runner.Run(ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            ViewIgnores<CommandRuntime>.Run);

    private Task Change(CommandContext ctx, IgnoreDirection direction, IgnoreLead? channel, SnowflakeObject[]? items)
        => runner.Run(ctx,
            (invocation, call) => IgnoreRequest.Validate(invocation,
                new IgnoreInput(call, direction, IgnoreInput.WordsOf(channel, items))),
            ChangeIgnores<CommandRuntime>.Run);
}
