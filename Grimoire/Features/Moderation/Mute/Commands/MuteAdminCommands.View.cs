// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license.See LICENSE file in the project root for full license information.

namespace Grimoire.Features.Moderation.Mute.Commands;

public partial class MuteAdminCommands
{
    [Command("View")]
    [Description("View the current configured mute role and any active mutes.")]
    public async Task ViewMutesAsync(CommandContext ctx)
    {
        await ctx.DeferPrivateAsync();

        var guild = ctx.RequiredGuild;

        var muteRole = await this._settingsModule.GetConfiguredMuteRole(guild.GetGuildId())
            .OrNullDuringMigration();
        var role = await guild.GetRoleOrDefaultAsync(muteRole);
        var now = DateTimeOffset.UtcNow;
        var users = await Task.WhenAll(await this._settingsModule.GetAllMutes(guild.GetGuildId())
            .Where(mute => mute.EndTime > now)
            .Select(mute => DescribeMutedUserAsync(guild, mute))
            .ToArrayAsync());
        // Every page shows the mute role; the muted users are listed below it, as many pages as they need.
        await ctx.ReplyPagedAsync(
            new DiscordEmbedBuilder().AddField("Mute Role", role?.Mention ?? "None"),
            ["**Muted Users**", .. users.Length == 0 ? ["None"] : users],
            ephemeral: true);
    }

    private static async Task<string> DescribeMutedUserAsync(DiscordGuild guild, Settings.Domain.Mute mute)
        => Describe(mute, (await guild.GetMemberOrDefaultAsync(mute.UserId))?.Mention);

    /// <summary>
    ///     One line of the list. A Pending mute isn't on the member yet (spec 3.4, UX 7): it waits for them to rejoin,
    ///     or the processor is retrying it.
    /// </summary>
    [Pure]
    internal static string Describe(Settings.Domain.Mute mute, string? mention)
        => (mention, mute.State) switch
        {
            (null, Settings.Domain.ItemState.Pending) => $"`{mute.UserId}` (waiting for them to rejoin)",
            (null, _) => $"`{mute.UserId}` (left the server)",
            (_, Settings.Domain.ItemState.Pending) => $"{mention} (queued)",
            _ => mention
        };
}
