// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.Modules;

public sealed record SetModuleInput(ModeratorCallInput Call, ModuleChoice Module, bool Enable);

/// <summary>A module turned on or off. Only <see cref="Validate" /> makes one.</summary>
public sealed record SetModuleRequest
{
    private SetModuleRequest(ModeratorCall call, ToggleableModule module, bool enable)
    {
        Call = call;
        Module = module;
        Enable = enable;
    }

    public ModeratorCall Call { get; }
    public ToggleableModule Module { get; }
    public bool Enable { get; }

    /// <summary>Pure: the call, with the choice as the settings layer names it.</summary>
    [Pure]
    public static Validation<Error, SetModuleRequest> Validate(Invocation invocation, SetModuleInput input) =>
        ModeratorCall.Of(invocation, input.Call)
            .Map(call => new SetModuleRequest(call, ModuleOf(input.Module), input.Enable));

    [Pure]
    public static ToggleableModule ModuleOf(ModuleChoice choice) => choice switch
    {
        ModuleChoice.Leveling => ToggleableModule.Leveling,
        ModuleChoice.UserLog => ToggleableModule.UserLog,
        ModuleChoice.Moderation => ToggleableModule.Moderation,
        ModuleChoice.MessageLog => ToggleableModule.MessageLog,
        ModuleChoice.Commands => ToggleableModule.Commands,
        ModuleChoice.AntiSpam => ToggleableModule.AntiSpam,
        _ => throw new InvariantViolationException($"Unknown module choice {choice}.")
    };
}

public static class SetModule<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(SetModuleRequest request) =>
        Settings<RT>.Update<ModuleStates>(request.Call,
                states => Fin.Succ(states.With(request.Module, request.Enable)))
            .Map(write => ModuleEmbeds.Set(request, write.Match(_ => true, () => false)));
}
