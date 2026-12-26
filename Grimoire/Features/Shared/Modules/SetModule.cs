// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.Shared.GuildLog;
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
    [Command("Set")]
    [Description("Enable or Disable a module.")]
    public Task SetAsync(
        CommandContext ctx,
        [Parameter("module")] [Description("The module to enable or disable.")] ModuleChoice module,
        [Parameter("enable")] [Description("Whether to enable or disable the module.")] bool enable
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                SetModuleRequest.Validate(invocation, new SetModuleInput(call, module, enable)),
            SetModule<CommandRuntime>.Run
        );
}

public sealed record SetModuleInput(ModeratorCallInput Call, ModuleChoice Module, bool Enable);

/// <summary><c>/Modules Set</c>'s choices: every module but General, which is always on.</summary>
public enum ModuleChoice
{
    [ChoiceDisplayName("Leveling")]
    Leveling,

    [ChoiceDisplayName("User log")]
    UserLog,

    [ChoiceDisplayName("Moderation")]
    Moderation,

    [ChoiceDisplayName("Message log")]
    MessageLog,

    [ChoiceDisplayName("Custom commands")]
    Commands,

    [ChoiceDisplayName("Spam filter")]
    AntiSpam,
}

/// <summary>A module turned on or off. Only <see cref="Validate" /> makes one.</summary>
public sealed record SetModuleRequest
{
    private SetModuleRequest(ModeratorCall call, ToggleableModule module, bool enable)
    {
        this.Call = call;
        this.Module = module;
        this.Enable = enable;
    }

    public ModeratorCall Call { get; }
    public ToggleableModule Module { get; }
    public bool Enable { get; }

    /// <summary>Pure: the call, with the choice as the settings layer names it.</summary>
    [Pure]
    public static Validation<Error, SetModuleRequest> Validate(
        Invocation invocation,
        SetModuleInput input
    ) =>
        ModeratorCall
            .Of(invocation, input.Call)
            .Map(call => new SetModuleRequest(call, ModuleOf(input.Module), input.Enable));

    [Pure]
    public static ToggleableModule ModuleOf(ModuleChoice choice) =>
        choice switch
        {
            ModuleChoice.Leveling => ToggleableModule.Leveling,
            ModuleChoice.UserLog => ToggleableModule.UserLog,
            ModuleChoice.Moderation => ToggleableModule.Moderation,
            ModuleChoice.MessageLog => ToggleableModule.MessageLog,
            ModuleChoice.Commands => ToggleableModule.Commands,
            ModuleChoice.AntiSpam => ToggleableModule.AntiSpam,
            _ => throw new InvariantViolationException($"Unknown module choice {choice}."),
        };
}

public static class SetModule<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(SetModuleRequest request) =>
        Settings<RT>
            .Update<ModuleStates>(request.Call, states =>
                Fin.Succ(states.With(request.Module, request.Enable))
            )
            .Map(write => SetModule.Set(request, write.Match(_ => true, () => false)));
}

public static class SetModule
{
    [Pure]
    private static string Capitalized(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>The module as a sentence names it: "the user log".</summary>
    [Pure]
    public static string Name(ToggleableModule module) =>
        module switch
        {
            ToggleableModule.Leveling => "leveling",
            ToggleableModule.UserLog => "the user log",
            ToggleableModule.Moderation => "moderation",
            ToggleableModule.MessageLog => "the message log",
            ToggleableModule.Commands => "custom commands",
            ToggleableModule.AntiSpam => "the spam filter",
            _ => throw new InvariantViolationException($"Unknown module {module}."),
        };

    /// <summary>Green and logged when the module changed; yellow, saying it's already so, when it didn't.</summary>
    [Pure]
    public static Reply Set(SetModuleRequest request, bool changed)
    {
        var name = Name(request.Module);
        var state = ModuleEmbeds.OnOff(request.Enable).ToLowerInvariant();
        return changed
            ? Reply
                .Of(GrimoireColor.Green, $"{Capitalized(name)} is now {state}.")
                .Logged(
                    GuildLogMessage.Text(
                        request.Call.Guild,
                        GuildLogType.Moderation,
                        request.Call.At,
                        $"{MentionText.Of(request.Call.Acting.Moderator)} turned {name} {state}.",
                        GrimoireColor.Purple
                    )
                )
            : Reply.Of(GrimoireColor.Yellow, $"{Capitalized(name)} is already {state}.");
    }
}
