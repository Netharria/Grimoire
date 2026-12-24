// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using Grimoire.Functional.Boundary;
using Grimoire.Settings.Enums;

namespace Grimoire.Features.Leveling.Rewards;

/// <summary><c>/Rewards</c>: the shell. Every subcommand needs Manage Server and the Leveling module.</summary>
[Command("Rewards")]
[Description("Commands for updating and viewing the server rewards.")]
[RequireGuild]
[ModuleGate(Module.Leveling)]
internal sealed partial class RewardCommands(CommandRunner runner);
