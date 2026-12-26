// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Features.CustomCommands;

/// <summary>
///     The names of the bot's own commands, which a custom command may not take: <c>!leaderboard</c> always means
///     <c>/Leaderboard</c>.
/// </summary>
public static class BuiltInCommandNames
{
    extension(CommandsExtension extension)
    {
        /// <summary>
        ///     Whether <paramref name="name" /> is a top-level bot command, ignoring case. Text aliases are not
        ///     checked.
        /// </summary>
        public bool IsBuiltInCommandName(string name) =>
            extension.Commands.Values.Any(command =>
                string.Equals(command.Name, name, StringComparison.OrdinalIgnoreCase)
            );
    }
}
