// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Leveling.Settings;

internal partial class LevelSettingsCommands
{
    [UsedImplicitly]
    [Command("Set")]
    [Description("Set a leveling setting.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    [ModuleGate(Module.Leveling)]
    public Task SetAsync(
        CommandContext ctx,
        [Parameter("setting")] [Description("The setting to change.")] LevelSettingsOptions setting,
        [MinMaxValue(1, int.MaxValue)]
        [Parameter("value")]
        [Description("The value to change the setting to.")]
            int value
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                SetLevelSettingRequest.Validate(
                    invocation,
                    new SetLevelSettingInput(call, setting, value)
                ),
            SetLevelSetting<CommandRuntime>.Run
        );
}

/// <summary>The command's arguments, as the shell copied them. Unchecked.</summary>
public sealed record SetLevelSettingInput(
    ModeratorCallInput Call,
    LevelSettingsOptions Setting,
    int Value
);

/// <summary>The setting <c>/LevelSettings Set</c> changes: the slash choices, by display name.</summary>
public enum LevelSettingsOptions
{
    [ChoiceDisplayName("Timeout between xp gains in minutes")]
    TextTime,

    [ChoiceDisplayName("Base - linear xp per level modifier")]
    Base,

    [ChoiceDisplayName("Modifier - exponential xp per level modifier")]
    Modifier,

    [ChoiceDisplayName("Amount per xp gain.")]
    Amount,
}

/// <summary>A setting change that may be stored. Only <see cref="Validate" /> makes one.</summary>
public sealed record SetLevelSettingRequest
{
    private SetLevelSettingRequest(ModeratorCall call, LevelSettingChange change)
    {
        this.Call = call;
        this.Change = change;
    }

    public ModeratorCall Call { get; }
    public LevelSettingChange Change { get; }

    /// <summary>Pure and applicative: the call, and the value within its setting's limits.</summary>
    [Pure]
    public static Validation<Error, SetLevelSettingRequest> Validate(
        Invocation invocation,
        SetLevelSettingInput input
    ) =>
        (
            ModeratorCall.Of(invocation, input.Call),
            LevelSettingChange.Create(SettingOf(input.Setting), input.Value)
        )
            .Apply((call, change) => new SetLevelSettingRequest(call, change))
            .As();

    /// <summary>The slash choice as the settings layer names it.</summary>
    [Pure]
    public static LevelSettings SettingOf(LevelSettingsOptions option) =>
        option switch
        {
            LevelSettingsOptions.TextTime => LevelSettings.XpTimeoutPeriod,
            LevelSettingsOptions.Base => LevelSettings.Base,
            LevelSettingsOptions.Modifier => LevelSettings.Modifier,
            LevelSettingsOptions.Amount => LevelSettings.Amount,
            _ => throw new InvariantViolationException($"Unknown level setting option {option}."),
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
        Settings<RT>
            .Update<LevelingConfig>(request.Call, config => Fin.Succ(request.Change.Apply(config)))
            .Map(write =>
                SetLevelSetting.SettingSet(
                    request.Call,
                    request.Change,
                    write.Match(_ => true, () => false)
                )
            );
}

public static class SetLevelSetting
{
    [Pure]
    private static string Capitalized(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>The setting as <c>View</c> names it, and its value as a reader would say it.</summary>
    [Pure]
    public static (string Subject, string Value) Describe(LevelSettingChange change) =>
        change switch
        {
            LevelSettingChange.Cooldown cooldown => (
                "the XP cooldown",
                LevelSettingsEmbeds.Minutes(cooldown.Value)
            ),
            LevelSettingChange.Amount amount => ("XP per message", amount.Value.ToString()),
            LevelSettingChange.Base levelBase => ("the level base", levelBase.Value.ToString()),
            LevelSettingChange.Modifier modifier => (
                "the level modifier",
                modifier.Value.ToString()
            ),
        };

    /// <summary>
    ///     <c>/LevelSettings Set</c>'s reply: green and posted to the mod log with who set it when it changed; yellow,
    ///     saying it's already so, when it didn't.
    /// </summary>
    [Pure]
    public static Reply SettingSet(ModeratorCall call, LevelSettingChange change, bool changed)
    {
        var (subject, value) = Describe(change);
        return changed
            ? Reply
                .Of(GrimoireColor.Green, $"{Capitalized(subject)} is now {value}.")
                .Logged(
                    GuildLogMessage.Text(
                        call.Guild,
                        GuildLogType.Moderation,
                        call.At,
                        $"{MentionText.Of(call.Acting.Moderator)} set {subject} to {value}.",
                        GrimoireColor.DarkPurple
                    )
                )
            : Reply.Of(GrimoireColor.Yellow, $"{Capitalized(subject)} is already {value}.");
    }
}
