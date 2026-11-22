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
    public async Task<Fin<Option<RoleId>>> GetEffectiveMuteRole(
        GuildId guildId,
        CancellationToken cancellationToken = default)
    {
        if (!await IsModuleEnabled(Module.Moderation, guildId, cancellationToken)
                .OrDefaultDuringMigration(false))
            return Option<RoleId>.None;
        return await GetConfiguredMuteRole(guildId, cancellationToken);
    }

    public Task<Fin<Option<RoleId>>> GetConfiguredMuteRole(
        GuildId guildId,
        CancellationToken cancellationToken = default)
        => GetDocument<ModerationConfig>(guildId, cancellationToken)
            .MapFin(moderation => Optional(moderation.MuteRole));

    /// <summary>No command turns the mute role off; the integration tests use this to reach the unset state.</summary>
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

    /// <summary>
    ///     The spam filter's bridge until 3.7: records a mute it has already applied, as Active. A mute of a muted member
    ///     replaces the one in force, which is Removed by this mute's moderator, in the same transaction. Ported code
    ///     records a Pending mute through <c>MuteActions</c> instead (spec 3.4).
    /// </summary>
    [Obsolete("Bridge for the spam filter until spec 3.7. Ported code records mutes through MuteActions.")]
    public Task<Fin<Mute>> AddMute(
        UserId userId,
        GuildId guildId,
        ModeratorId moderatorId,
        SinId sinId,
        DateTimeOffset endTime,
        RoleId? muteRoleId,
        CancellationToken cancellationToken = default)
    {
        var setAt = ItemState.Stored(DateTimeOffset.UtcNow);
        if (endTime <= setAt || moderatorId.Value == userId.Value || sinId.Value <= 0)
            return Task.FromResult(Fin.Fail<Mute>(new Invalid("Mute parameters are invalid.")));

        return ExecuteSafelyAsync(async ct =>
        {
            await using var dbContext = await this._dbContextFactory.CreateDbContextAsync(ct);
            var row = await InTransaction(dbContext, async innerCt =>
            {
                await EndInForce(dbContext.Mutes.Where(row => row.UserId == userId && row.GuildId == guildId),
                    new ItemState.Removed(setAt, moderatorId, null), innerCt);
                var added = new MuteRow
                {
                    GuildId = guildId,
                    UserId = userId,
                    SinId = sinId,
                    MuteRoleId = muteRoleId,
                    ModeratorId = moderatorId,
                    SetAt = setAt,
                    EndTime = endTime,
                    State = nameof(ItemState.Active),
                    ActivatedAt = setAt
                };
                dbContext.Mutes.Add(added);
                await dbContext.SaveChangesAsync(innerCt);
                return added;
            }, ct);
            return Fin.Succ<Mute>(row.ToMute());
        }, "Could not save the mute.", cancellationToken);
    }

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
