// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Migrations.Model;

/// <summary>A <c>CustomCommands</c> row: one version of a command.</summary>
internal closed record CustomCommand
{
    public required CustomCommandName Name { get; init; }
    public required GuildId GuildId { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required CustomCommandContent Content { get; init; }
    public ModeratorId? ModeratorId { get; init; }
    public ICollection<CustomCommandRole> Roles { get; init; } = [];
}

internal sealed record TextCustomCommand : CustomCommand;

internal sealed record EmbedCustomCommand : CustomCommand
{
    public CustomCommandEmbedColor? EmbedColor { get; init; }
}

/// <summary>A <c>CustomCommandsRole</c> row: a role allowed or denied one version of a command.</summary>
internal closed record CustomCommandRole
{
    public required RoleId RoleId { get; init; }
    public required CustomCommandName Name { get; init; }
    public required GuildId GuildId { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public CustomCommand? CustomCommand { get; init; }
}

internal sealed record CustomCommandDenyRole : CustomCommandRole;

internal sealed record CustomCommandAllowRole : CustomCommandRole;

/// <summary>A <c>CustomCommandUsages</c> row: one use, or several folded together.</summary>
internal sealed record CustomCommandUsage
{
    public required CustomCommandName Name { get; init; }
    public required GuildId GuildId { get; init; }
    public required UserId UserId { get; init; }
    public required DateTimeOffset UsedAt { get; init; }
    public int Uses { get; init; } = 1;
}
