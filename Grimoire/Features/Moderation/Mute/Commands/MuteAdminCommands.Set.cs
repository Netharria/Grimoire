// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license.See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Settings.Enums;

namespace Grimoire.Features.Moderation.Mute.Commands;

public partial class MuteAdminCommands
{
    [Command("Set")]
    [RequireModuleEnabled(Module.Moderation)]
    [Description("Sets the role that is used for muting users.")]
    public async Task SetMuteRoleAsync(
        CommandContext ctx,
        [Parameter("role")] [Description("The role to use for muting users.")]
        DiscordRole role)
    {
        await ctx.DeferResponseAsync();

        var guild = ctx.RequiredGuild;

        if (MuteRoleProblem(guild, role) is { } problem)
        {
            await ctx.SendWarningResponseAsync(problem);
            return;
        }

        await ctx.ReplyResultAsync(
            await this._settingsModule.SetMuteRole(guild.GetGuildId(), ctx.GetModeratorId(), role.GetRoleId()),
            $"Will now use role {role.Mention} for muting users. Run `/Diagnostics Fix` so it's denied in every channel.",
            () => this._guildLog.SendLogMessageAsync(new GuildLogTextMessage
            {
                GuildId = guild.GetGuildId(),
                GuildLogType = GuildLogType.Moderation,
                Color = GrimoireColor.Purple,
                Description = $"{ctx.User.Mention} updated the mute role to {role.Mention}"
            }));
    }

    private static string? MuteRoleProblem(DiscordGuild guild, DiscordRole role)
        => role switch
        {
            _ when role.Id == guild.Id => "@everyone can't be the mute role.",
            { IsManaged: true } => "A role managed by an integration can't be the mute role.",
            _ when role.Position >= guild.CurrentMember.Hierarchy =>
                $"{role.Mention} is at or above my highest role, so I couldn't give it to anyone.",
            _ => null
        };
}
