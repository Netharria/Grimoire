// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Shared.Modules;

internal partial class ModuleCommands
{
    [UsedImplicitly]
    [Command("View")]
    [Description("View the current states of the modules.")]
    [PrivateReply]
    public Task ViewAsync(CommandContext ctx) =>
        runner.Run(
            ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            ViewModules<CommandRuntime>.Run
        );
}

/// <summary><c>/Modules View</c>: each module, on or off.</summary>
public static class ViewModules<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        Settings<RT>.Read<ModuleStates>(call.Guild).Map(ViewModules.View);
}

public static class ViewModules
{
    /// <summary>The module as a list names it: "User log".</summary>
    [Pure]
    public static string Label(ToggleableModule module) =>
        module switch
        {
            ToggleableModule.Leveling => "Leveling",
            ToggleableModule.UserLog => "User log",
            ToggleableModule.Moderation => "Moderation",
            ToggleableModule.MessageLog => "Message log",
            ToggleableModule.Commands => "Custom commands",
            ToggleableModule.AntiSpam => "Spam filter",
            _ => throw new InvariantViolationException($"Unknown module {module}."),
        };

    /// <summary>One line per module, "**Leveling:** On".</summary>
    [Pure]
    public static Reply View(ModuleStates states) =>
        Reply.Of(
            GrimoireColor.Purple,
            string.Join(
                '\n',
                ModuleEmbeds.All.Map(module =>
                    $"**{Label(module)}:** {ModuleEmbeds.OnOff(states.IsEnabled(module.Module))}"
                )
            ),
            Title
        );

    public const string Title = "Modules";
}
