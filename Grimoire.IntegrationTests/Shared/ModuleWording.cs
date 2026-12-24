// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Modules;
using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>What <c>/Modules</c> says, from the command's own names.</summary>
internal static class ModuleWording
{
    /// <summary>The reply to turning <paramref name="module" /> on or off: "Leveling is now on."</summary>
    public static string Turned(ModuleChoice module, bool on)
    {
        var name = Name(module);
        return $"{char.ToUpperInvariant(name[0])}{name[1..]} is now {State(on)}.";
    }

    /// <summary>The mod log line: "@admin turned leveling on."</summary>
    public static string Logged(FakeUser by, ModuleChoice module, bool on) =>
        $"{by.Mention} turned {Name(module)} {State(on)}.";

    /// <summary>The View's line for <paramref name="module" />: "**Leveling:** On".</summary>
    public static string Line(ModuleChoice module, bool on) =>
        $"**{ViewModules.Label(SetModuleRequest.ModuleOf(module))}:** {(on ? "On" : "Off")}";

    /// <summary>The whole View with only <paramref name="on" /> turned on.</summary>
    public static string View(params ModuleChoice[] on) =>
        string.Join(
            '\n',
            Enum.GetValues<ModuleChoice>()
                .OrderBy(module => (int)SetModuleRequest.ModuleOf(module))
                .Select(module => Line(module, on.Contains(module)))
        );

    private static string Name(ModuleChoice module) =>
        SetModule.Name(SetModuleRequest.ModuleOf(module));

    private static string State(bool on) => on ? "on" : "off";
}
