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
using Grimoire.Features.CustomCommands.Leaderboard;
using Grimoire.Features.CustomCommands.Learn;
using Grimoire.Features.CustomCommands.Stats;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;
using LanguageExt;

namespace Grimoire.Features.CustomCommands;

/// <summary>
///     <c>/Commands</c>: the shell. Learn, Forget, Stats and Leaderboard run on the command runner; History and Revert
///     write through EF and drop the server's catalog after a write.
/// </summary>
[Command("Commands")]
public sealed partial class CustomCommandSettings(
    CommandRunner runner,
    IDbContextFactory<GrimoireDbContext> dbContextFactory,
    GuildLog guildLog,
    ICommandCatalogIO catalog)
{
    [UsedImplicitly]
    [RequireGuild]
    [ModuleGate(Module.Commands)]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    [Command("Learn")]
    [Description("Learn a new command or update an existing one")]
    public Task Learn(
        SlashCommandContext ctx,
        [MinMaxLength(1, 24)]
        [Parameter("name")]
        [Description("The name that the command will be called. This is used to activate the command.")]
        string name,
        [MinMaxLength(maxLength: CustomCommandContent.EmbedMaxLength)]
        [Parameter("content")]
        [Description("The content of the command. Use %mention or %message to add a message arguments")]
        string content,
        [Parameter("embed")] [Description("Put the message in an embed")]
        bool embed = false,
        [Parameter("embed_color")]
        [Description("Hexadecimal color of the embed, such as ff0000. Only used when embed is true.")]
        string? embedColor = null,
        [Parameter("restricted_use")]
        [Description("Only the permission roles may use this command. Otherwise, the permission roles may not use it.")]
        bool restrictedUse = false,
        [VariadicArgument(10)]
        [Parameter("permission_role")]
        [Description("A role the command is limited to, or blocked for without restricted_use.")]
        DiscordRole[]? permissionRoles = null)
        => runner.Run(ctx,
            (invocation, call) => LearnRequest.Validate(invocation, new LearnInput(call, name,
                ctx.Extension.IsBuiltInCommandName(name.Trim()), content, embed, Optional(embedColor), restrictedUse,
                toSeq(permissionRoles ?? []).Map(role => role.GetRoleId()))),
            LearnCommand<CommandRuntime>.Run);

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

    /// <summary>Saves a new version as a new row, then drops the server's catalog. Existing rows are never updated.</summary>
    private async Task SaveCommandAsync(CustomCommand command)
    {
        await using (var dbContext = await dbContextFactory.CreateDbContextAsync())
        {
            await dbContext.AddAsync(command);
            await dbContext.SaveChangesAsync();
        }

        await catalog.Forget(command.GuildId).RunAsync();
    }
}
