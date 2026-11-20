// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Services;
using JetBrains.Annotations;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.Commands;

/// <summary>
///     <c>/settings</c> (spec 3.1). Not gated on a module: a disabled module's history is still worth seeing.
/// </summary>
[Command("Settings")]
[RequireGuild]
[RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
internal sealed class SettingsCommands(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("History")]
    [Description("Who changed a group of settings, when, and what they changed.")]
    [PrivateReply]
    public Task HistoryAsync(CommandContext ctx,
        [Parameter("setting")] [Description("The group of settings to show.")]
        SettingsHistoryChoice setting)
        => runner.Run(ctx, invocation => SettingsHistory.Validate(invocation, setting),
            SettingsHistory.Run<CommandRuntime>);
}

/// <summary>The settings documents, named as the commands that change them name them (spec 3.1, UX 2).</summary>
public enum SettingsHistoryChoice
{
    [ChoiceDisplayName("Modules")] Modules,
    [ChoiceDisplayName("General (mod log, user command channel)")] General,
    [ChoiceDisplayName("Leveling")] Leveling,
    [ChoiceDisplayName("Rewards")] Rewards,
    [ChoiceDisplayName("XP ignores")] XpIgnores,
    [ChoiceDisplayName("Message log")] MessageLog,
    [ChoiceDisplayName("Message log overrides")] MessageLogOverrides,
    [ChoiceDisplayName("Moderation")] Moderation,
    [ChoiceDisplayName("Spam filter overrides")] SpamFilterOverrides,
    [ChoiceDisplayName("Diagnostics ignores")] DiagnosticsIgnores,
    [ChoiceDisplayName("User log")] UserLog
}

public sealed record SettingsHistoryRequest(GuildId Guild, SettingsHistoryChoice Setting);

/// <summary>The history command's core: pure validation, then one read and a pure render.</summary>
public static class SettingsHistory
{
    /// <summary>The newest versions shown, plus one to describe the oldest shown against.</summary>
    internal const int Read = SettingsHistoryView.Shown + 1;

    public static Validation<Error, SettingsHistoryRequest> Validate(Invocation invocation,
        SettingsHistoryChoice setting) =>
        invocation.Guild.Match(
            Some: guild => Enum.IsDefined(setting)
                ? Success<Error, SettingsHistoryRequest>(new SettingsHistoryRequest(guild, setting))
                : Fail<Error, SettingsHistoryRequest>(new Invalid("Choose one of the listed settings.")),
            None: () => Fail<Error, SettingsHistoryRequest>(new Invalid("This command can only be used in a server.")));

    public static Eff<RT, Reply> Run<RT>(SettingsHistoryRequest request)
        where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO> =>
        request.Setting switch
        {
            SettingsHistoryChoice.Modules => Show<RT, ModuleStates>(request.Guild, "Module",
                SettingsHistoryView.Changes),
            SettingsHistoryChoice.General => Show<RT, GeneralConfig>(request.Guild, "General",
                SettingsHistoryView.Changes),
            SettingsHistoryChoice.Leveling => Show<RT, LevelingConfig>(request.Guild, "Leveling",
                SettingsHistoryView.Changes),
            SettingsHistoryChoice.Rewards => Show<RT, LevelRewards>(request.Guild, "Reward",
                SettingsHistoryView.Changes),
            SettingsHistoryChoice.XpIgnores => Show<RT, XpExclusions>(request.Guild, "XP ignore",
                SettingsHistoryView.Changes),
            SettingsHistoryChoice.MessageLog => Show<RT, MessageLogConfig>(request.Guild, "Message log",
                SettingsHistoryView.Changes),
            SettingsHistoryChoice.MessageLogOverrides => Show<RT, MessageLogOverrides>(request.Guild,
                "Message log override", SettingsHistoryView.Changes),
            SettingsHistoryChoice.Moderation => Show<RT, ModerationConfig>(request.Guild, "Moderation",
                SettingsHistoryView.Changes),
            SettingsHistoryChoice.SpamFilterOverrides => Show<RT, SpamFilterOverrides>(request.Guild,
                "Spam filter override", SettingsHistoryView.Changes),
            SettingsHistoryChoice.DiagnosticsIgnores => Show<RT, DiagnosticsIgnoreList>(request.Guild,
                "Diagnostics ignore", SettingsHistoryView.Changes),
            SettingsHistoryChoice.UserLog => Show<RT, UserLogConfig>(request.Guild, "User log",
                SettingsHistoryView.Changes),
            _ => throw new InvariantViolationException()
        };

    private static Eff<RT, Reply> Show<RT, T>(GuildId guild, string name, Func<T, T, Seq<string>> changes)
        where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
        where T : class, ISettingsDocument<T> =>
        Settings<RT>.History<T>(guild, Read).Map(history => SettingsHistoryView.Render(name, history, changes));
}
