// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Rows;
using Microsoft.EntityFrameworkCore;

namespace Grimoire.Settings.Services;

public sealed partial class SettingsModule
{
    public Task<Fin<Option<RoleId>>> GetConfiguredMuteRole(
        GuildId guildId,
        CancellationToken cancellationToken = default)
        => GetDocument<ModerationConfig>(guildId, cancellationToken)
            .MapFin(moderation => Optional(moderation.MuteRole));

    /// <summary>
    ///     Turns the mute role off. No command does; the integration tests use it to reach the unset state.
    /// </summary>
    internal Task<Fin<Write<GuildId>>> DisableMuteRole(
        GuildId guildId,
        ModeratorId moderatorId,
        CancellationToken cancellationToken = default)
        => UpdateDocument<ModerationConfig>(guildId, moderatorId,
                moderation => moderation with { MuteRole = null }, cancellationToken)
            .MapFin(write => write.Map(_ => guildId));

    public Task<Fin<Write<RoleId>>> SetMuteRole(
        GuildId guildId,
        ModeratorId moderatorId,
        RoleId muteRoleId,
        CancellationToken cancellationToken = default)
        => UpdateDocument<ModerationConfig>(guildId, moderatorId,
                moderation => moderation with { MuteRole = muteRoleId }, cancellationToken)
            .MapFin(write => write.Map(_ => muteRoleId));

    /// <summary>The guild's mutes in force.</summary>
    public async IAsyncEnumerable<Mute> GetAllMutes(
        GuildId guildId,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await using var dbContext = await this._dbContextFactory.CreateDbContextAsync(cancellationToken);
        await foreach (var row in dbContext.Mutes
                           .AsNoTracking()
                           .Where(row => row.GuildId == guildId)
                           .Where(InForce<MuteRow>())
                           .AsAsyncEnumerable()
                           .WithCancellation(cancellationToken))
            yield return row.ToMute();
    }
}
