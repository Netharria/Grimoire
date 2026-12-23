// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Shared.Modules;

/// <summary>The modules' names and the two commands' wording. Pure.</summary>
public static class ModuleEmbeds
{
    public const string Title = "Modules";

    public static Seq<ToggleableModule> All { get; } = toSeq(Enum.GetValues<ToggleableModule>());

    /// <summary>The module as a list names it: "User log".</summary>
    [Pure]
    public static string Label(ToggleableModule module) => module switch
    {
        ToggleableModule.Leveling => "Leveling",
        ToggleableModule.UserLog => "User log",
        ToggleableModule.Moderation => "Moderation",
        ToggleableModule.MessageLog => "Message log",
        ToggleableModule.Commands => "Custom commands",
        ToggleableModule.AntiSpam => "Spam filter",
        _ => throw new InvariantViolationException($"Unknown module {module}.")
    };

    /// <summary>The module as a sentence names it: "the user log".</summary>
    [Pure]
    public static string Name(ToggleableModule module) => module switch
    {
        ToggleableModule.Leveling => "leveling",
        ToggleableModule.UserLog => "the user log",
        ToggleableModule.Moderation => "moderation",
        ToggleableModule.MessageLog => "the message log",
        ToggleableModule.Commands => "custom commands",
        ToggleableModule.AntiSpam => "the spam filter",
        _ => throw new InvariantViolationException($"Unknown module {module}.")
    };

    /// <summary>One line per module, "**Leveling:** On".</summary>
    [Pure]
    public static Reply View(ModuleStates states) =>
        Reply.Of(GrimoireColor.Purple,
            string.Join('\n', All.Map(module => $"**{Label(module)}:** {OnOff(states.IsEnabled(module.Module))}")),
            Title);

    /// <summary>Green and logged when the module changed; yellow, saying it's already so, when it didn't.</summary>
    [Pure]
    public static Reply Set(SetModuleRequest request, bool changed)
    {
        var name = Name(request.Module);
        var state = OnOff(request.Enable).ToLowerInvariant();
        return changed
            ? Reply.Of(GrimoireColor.Green, $"{Capitalized(name)} is now {state}.").Logged(GuildLogMessage.Text(
                request.Call.Guild, GuildLogType.Moderation, request.Call.At,
                $"{MentionText.Of(request.Call.Acting.Moderator)} turned {name} {state}.", GrimoireColor.Purple))
            : Reply.Of(GrimoireColor.Yellow, $"{Capitalized(name)} is already {state}.");
    }

    [Pure]
    private static string OnOff(bool enabled) => enabled ? "On" : "Off";

    [Pure]
    private static string Capitalized(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
