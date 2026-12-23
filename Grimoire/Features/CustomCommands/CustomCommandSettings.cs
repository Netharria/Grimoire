// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;

namespace Grimoire.Features.CustomCommands;

/// <summary>
///     <c>/Commands</c>: the shell. Learn and History open the editor and the version picker, whose buttons, menus and
///     modal <see cref="CommandEditorEvents" /> answers; Forget, Stats and Leaderboard reply.
/// </summary>
[Command("Commands")]
public sealed partial class CustomCommandSettings(CommandRunner runner);
