// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Settings.Enums;

public static class ToggleableModuleExtensions
{
    extension(ToggleableModule module)
    {
        /// <summary>The module as the gate names it.</summary>
        public Module Module =>
            module switch
            {
                ToggleableModule.Leveling => Module.Leveling,
                ToggleableModule.UserLog => Module.UserLog,
                ToggleableModule.Moderation => Module.Moderation,
                ToggleableModule.MessageLog => Module.MessageLog,
                ToggleableModule.Commands => Module.Commands,
                ToggleableModule.AntiSpam => Module.AntiSpam,
                _ => throw new ArgumentOutOfRangeException(nameof(module), module, null),
            };
    }
}

/// <summary>The modules a server can turn on and off: every <see cref="Module" /> but General, which is always on.</summary>
public enum ToggleableModule
{
    Leveling,
    UserLog,
    Moderation,
    MessageLog,
    Commands,
    AntiSpam,
}
