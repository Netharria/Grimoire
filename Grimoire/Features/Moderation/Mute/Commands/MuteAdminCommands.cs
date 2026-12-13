// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Settings.Services;
using JetBrains.Annotations;

namespace Grimoire.Features.Moderation.Mute.Commands;

/// <summary>
///     <c>/Mutes</c>: the mute role's settings. Each subcommand needs Manage Guild, and the bot Manage Roles. Create is
///     gated on Moderation through the runner; Set and View, unported, through the module check.
/// </summary>
[UsedImplicitly]
[RequireGuild]
[RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
[RequirePermissions([DiscordPermission.ManageRoles], [])]
[Command("Mutes")]
[Description("Manages the mute role settings.")]
public sealed partial class MuteAdminCommands(SettingsModule settingsModule, GuildLog guildLog, CommandRunner runner)
{
    private readonly GuildLog _guildLog = guildLog;
    private readonly SettingsModule _settingsModule = settingsModule;
}
