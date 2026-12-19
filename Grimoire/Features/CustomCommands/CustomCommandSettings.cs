// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.CustomCommands.Forget;
using Grimoire.Features.CustomCommands.History;
using Grimoire.Features.CustomCommands.Leaderboard;
using Grimoire.Features.CustomCommands.Learn;
using Grimoire.Features.CustomCommands.Stats;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;
using LanguageExt;

namespace Grimoire.Features.CustomCommands;

/// <summary>
///     <c>/Commands</c>: the shell. Learn and History open the editor and the version picker, whose buttons, menus and
///     modal <see cref="CommandEditorEvents" /> answers; Forget, Stats and Leaderboard reply.
/// </summary>
[Command("Commands")]
public sealed class CustomCommandSettings(CommandRunner runner)
{
    [UsedImplicitly]
    [RequireGuild]
    [ModuleGate(Module.Commands)]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    [Command("Learn")]
    [Description("Write a new command, or change one, in an editor with a preview.")]
    public Task Learn(
        CommandContext ctx,
        [MinMaxLength(1, 24)]
        [SlashAutoCompleteProvider<CommandNameChoices>]
        [Parameter("name")]
        [Description("The command's name: members use it as !name or /command name.")]
        string name)
        => runner.Open(ctx,
            (invocation, call) => LearnRequest.Validate(invocation,
                new LearnInput(call, name, ctx.Extension.IsBuiltInCommandName(name.Trim()))),
            OpenEditor<CommandRuntime>.Run,
            OpenEditor<CommandRuntime>.Launcher);

    [UsedImplicitly]
    [RequireGuild]
    [ModuleGate(Module.Commands)]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    [Command("History")]
    [Description("Browse a command's versions, and restore or edit one.")]
    public Task History(
        CommandContext ctx,
        [SlashAutoCompleteProvider<CommandNameChoices>]
        [Parameter("name")]
        [Description("The name of the command to view history for.")]
        CustomCommandName name)
        => runner.Open(ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call)
                .Map(validated => new HistoryRequest(validated, name)),
            OpenPicker<CommandRuntime>.Run,
            OpenPicker<CommandRuntime>.Launcher);

    [UsedImplicitly]
    [RequireGuild]
    [ModuleGate(Module.Commands)]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    [Command("Forget")]
    [Description("Forget a command that you have saved.")]
    public Task Forget(
        CommandContext ctx,
        [SlashAutoCompleteProvider<CommandNameChoices>]
        [Parameter("name")]
        [Description("The name of the command to forget.")]
        CustomCommandName name)
        => runner.Run(ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call)
                .Map(validated => new ForgetRequest(validated, name)),
            ForgetCommand<CommandRuntime>.Run);

    [UsedImplicitly]
    [RequireGuild]
    [ModuleGate(Module.Commands)]
    [Command("Stats")]
    [Description("View usage statistics for a command.")]
    public Task Stats(
        CommandContext ctx,
        [SlashAutoCompleteProvider<CommandNameChoices>]
        [Parameter("name")]
        [Description("The name of the command to view stats for.")]
        CustomCommandName name)
        => runner.Run(ctx,
            invocation => UsageRequest.Validate(invocation, Optional(ctx.Member).Map(MemberSnapshot.From),
                Some(name)),
            ShowStats<CommandRuntime>.Run);

    [UsedImplicitly]
    [RequireGuild]
    [ModuleGate(Module.Commands)]
    [Command("Leaderboard")]
    [Description("View command usage leaderboard. Omit name for overall rankings.")]
    public Task Leaderboard(
        CommandContext ctx,
        [SlashAutoCompleteProvider<CommandNameChoices>]
        [Parameter("name")]
        [Description("A specific command to see its per-user leaderboard. Leave blank for overall.")]
        CustomCommandName? name = null)
        => runner.Run(ctx,
            invocation => UsageRequest.Validate(invocation, Optional(ctx.Member).Map(MemberSnapshot.From),
                Optional(name)),
            ShowCommandLeaderboard<CommandRuntime>.Run);
}
