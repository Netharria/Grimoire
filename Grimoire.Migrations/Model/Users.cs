// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Migrations.Model;

/// <summary>A <c>UsernameHistory</c> row.</summary>
internal sealed record UsernameHistory
{
    public required UserId UserId { get; init; }
    public required Username Username { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
}

/// <summary>A <c>ServerDisplayNameHistory</c> row. A <c>null</c> name means no nickname.</summary>
internal sealed record ServerDisplayNameHistory
{
    public required DisplayName? DisplayName { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
    public required UserId UserId { get; init; }
    public required GuildId GuildId { get; init; }
}

/// <summary>An <c>Avatars</c> row.</summary>
internal sealed record Avatar
{
    public required AvatarFileName FileName { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
    public required UserId UserId { get; init; }
    public required GuildId GuildId { get; init; }
}
