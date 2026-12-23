// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Shared.Modules;

/// <summary>The modules' names and the two commands' wording. Pure.</summary>
public static class ModuleEmbeds
{
    public static Seq<ToggleableModule> All { get; } = toSeq(Enum.GetValues<ToggleableModule>());

    [Pure]
    public static string OnOff(bool enabled) => enabled ? "On" : "Off";
}
