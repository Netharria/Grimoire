// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using Grimoire.Functional.Boundary;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;

namespace Grimoire.Features.Moderation.Mute;

[UsedImplicitly]
[RequireGuild]
[RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
[RequirePermissions([DiscordPermission.ManageRoles], [])]
[ModuleGate(Module.Moderation)]
[Command("Mutes")]
[Description("Manages the mute role settings.")]
public sealed partial class MuteAdminCommands(CommandRunner runner);
