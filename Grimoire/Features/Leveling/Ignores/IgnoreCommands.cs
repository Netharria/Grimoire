// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.ChannelRules;
using Grimoire.Features.Shared.Editors;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;

namespace Grimoire.Features.Leveling.Ignores;

/// <summary>
///     <c>/Ignore</c>: the shell. Edit opens the XP editors (as text, a launcher); View replies. Both need Manage
///     Server and the Leveling module.
/// </summary>
[Command("Ignore")]
[Description("Commands for updating and viewing where and by whom XP is earned.")]
[RequireGuild]
[ModuleGate(Module.Leveling)]
internal sealed class IgnoreCommands(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Edit")]
    [Description("Choose the channels where XP is earned or not, and the members and roles that earn none.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    public Task EditAsync(CommandContext ctx)
        => runner.Open(ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            call => OpenChannelRules<CommandRuntime>.Run(XpIgnoreEditors.Channels, call),
            call => EditorLauncher.Of("XP ignores", $"{MentionText.Of(call.Acting.Moderator)} asked to edit them.",
                XpIgnoreEditors.Channels.Open, "✏️ Open the editor"));

    [UsedImplicitly]
    [Command("View")]
    [Description("Displays the XP channel rules, and the ignored roles and users.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    public Task ViewAsync(CommandContext ctx)
        => runner.Run(ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            ViewIgnores<CommandRuntime>.Run);
}
