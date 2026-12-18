// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Leveling.Settings;

/// <summary>The command's arguments, as the shell copied them. Unchecked.</summary>
public sealed record SetLevelSettingInput(ModeratorCallInput Call, LevelSettingsOptions Setting, int Value);

/// <summary>A setting change that may be stored. Only <see cref="Validate" /> makes one.</summary>
public sealed record SetLevelSettingRequest
{
    private SetLevelSettingRequest(ModeratorCall call, LevelSettingChange change)
    {
        Call = call;
        Change = change;
    }

    public ModeratorCall Call { get; }
    public LevelSettingChange Change { get; }

    /// <summary>Pure and applicative: the call, and the value within its setting's limits.</summary>
    [Pure]
    public static Validation<Error, SetLevelSettingRequest> Validate(Invocation invocation,
        SetLevelSettingInput input) =>
        (ModeratorCall.Of(invocation, input.Call), LevelSettingChange.Create(SettingOf(input.Setting), input.Value))
        .Apply((call, change) => new SetLevelSettingRequest(call, change))
        .As();

    /// <summary>The slash choice as the settings layer names it.</summary>
    [Pure]
    public static LevelSettings SettingOf(LevelSettingsOptions option) => option switch
    {
        LevelSettingsOptions.TextTime => LevelSettings.XpTimeoutPeriod,
        LevelSettingsOptions.Base => LevelSettings.Base,
        LevelSettingsOptions.Modifier => LevelSettings.Modifier,
        LevelSettingsOptions.Amount => LevelSettings.Amount,
        _ => throw new InvariantViolationException($"Unknown level setting option {option}.")
    };
}

/// <summary>
///     <c>/LevelSettings Set</c>: one write, then the reply; a change is posted to the mod log, an unchanged setting
///     isn't.
/// </summary>
public static class SetLevelSetting<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(SetLevelSettingRequest request) =>
        Settings<RT>.Update<LevelingConfig>(request.Call, config => Fin.Succ(request.Change.Apply(config)))
            .Map(write => LevelingEmbeds.SettingSet(request.Call, request.Change,
                write.Match(_ => true, () => false)));
}
