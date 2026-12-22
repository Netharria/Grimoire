// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;

namespace Grimoire.Migrations.Model;

/// <summary>The stored rows of the documents and the state tables, as the migrations model maps them.</summary>
internal sealed class GuildSettingRow
{
    public required GuildId GuildId { get; init; }
    public required SettingsDocument Document { get; init; }
    public required int Version { get; init; }

    /// <summary>The document as <c>jsonb</c>, in <see cref="SettingsJson" />'s encoding.</summary>
    public required string Value { get; init; }

    public required ModeratorId SetBy { get; init; }
    public required DateTimeOffset SetAt { get; init; }
}

/// <summary>
///     The columns every state table shares. Who set the item is on each table's own row type: a mute's may be the
///     system, and a lock's is always a moderator.
/// </summary>
internal abstract class ItemRow
{
    public required GuildId GuildId { get; init; }
    public required DateTimeOffset SetAt { get; init; }
    public required DateTimeOffset EndTime { get; init; }
    public required string State { get; init; }
    public DateTimeOffset? ActivatedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public ModeratorId? RemovedBy { get; init; }
    public ModerationReason? RemoveReason { get; init; }

    /// <summary>The outbox's retry columns.</summary>
    public int Attempts { get; init; }

    public DateTimeOffset? NextAttemptAt { get; init; }

    /// <summary>An <see cref="ItemFailure" />'s name, or null.</summary>
    public string? LastFailure { get; init; }
}

internal sealed class MuteRow : ItemRow
{
    public required UserId UserId { get; init; }
    public required SinId SinId { get; init; }
    public RoleId? MuteRoleId { get; init; }

    /// <summary>Null for the system (a spam mute), as on <c>Sins</c>.</summary>
    public ModeratorId? ModeratorId { get; init; }
}

internal sealed class ChannelLockRow : ItemRow
{
    public required ChannelId ChannelId { get; init; }
    public required ModeratorId ModeratorId { get; init; }
    public ModerationReason? Reason { get; init; }
    public required PreviouslyAllowedPermissions PreviouslyAllowed { get; init; }
    public required PreviouslyDeniedPermissions PreviouslyDenied { get; init; }
}

internal sealed class ThreadLockRow : ItemRow
{
    public required ChannelId ChannelId { get; init; }
    public required ModeratorId ModeratorId { get; init; }
    public ModerationReason? Reason { get; init; }
}

/// <summary>When a guild's settings were last scanned for channels and roles that no longer exist.</summary>
internal sealed class SettingsScanRow
{
    public required GuildId GuildId { get; init; }
    public required DateTimeOffset ScannedAt { get; init; }
}
