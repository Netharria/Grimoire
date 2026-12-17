// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using JetBrains.Annotations;

namespace Grimoire.Domain;

[UsedImplicitly]
public sealed record UsernameHistory
{
    public required UserId UserId { get; init; }
    public required Username Username { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
}

public readonly record struct Username
{
    private Username(string value)
    {
        Value = value;
    }

    public string Value { get; }

    /// <summary>The prefix Discord gives a deleted account's username.</summary>
    public const string DeletedPrefix = "deleted_user_";

    /// <summary>Wraps the value as given, without validating it.</summary>
    public static Username Create(string value) => new(value);

    /// <summary>Whether this is the username Discord gives a deleted account.</summary>
    public bool IsDeletedAccount => Value.StartsWith(DeletedPrefix, StringComparison.Ordinal);

    [Pure]
    public bool Equals(Username other, StringComparison comparison)
        => string.Equals(Value, other.Value, comparison);

    public override string ToString() => Value;
}
