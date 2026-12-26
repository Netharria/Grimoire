// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using Grimoire.Functional.Boundary;

namespace Grimoire.Features.Leveling.Settings;

/// <summary>
///     <c>/LevelSettings</c>: the shell. Every subcommand needs Manage Server; all but <c>View</c>, which shows whether
///     the module is on, need the Leveling module.
/// </summary>
[Command("LevelSettings")]
[Description("Commands for updating and viewing the server leveling settings.")]
[RequireGuild]
internal sealed partial class LevelSettingsCommands(CommandRunner runner);
