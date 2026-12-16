// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using JetBrains.Annotations;

namespace Grimoire.Domain;

/// <summary>
///     A member's display name on a server over time. A <c>null</c> means the member had no nickname.
/// </summary>
[UsedImplicitly]
public sealed record ServerDisplayNameHistory
{
    public required DisplayName? DisplayName { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
    public required UserId UserId { get; init; }
    public required GuildId GuildId { get; init; }
}

/// <summary>A member's name as the server shows it: their nickname, else their global name, else their username.</summary>
public readonly record struct DisplayName
{
    private DisplayName(string value)
    {
        Value = value;
    }

    public string Value { get; }

    internal static DisplayName FromDatabase(string value) => new(value);

    /// <summary>The value Discord sent, trimmed.</summary>
    public static DisplayName FromDiscord(string value) => new(value.Trim());

    public override string ToString() => Value;
}
