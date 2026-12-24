// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using JetBrains.Annotations;

namespace Grimoire.Domain;

public readonly record struct Username
{
    /// <summary>Whether this is the username Discord gives a deleted account.</summary>
    public bool IsDeletedAccount => IsDeleted(this.Value);

    private Username(string value)
    {
        this.Value = value;
    }

    public string Value { get; }

    /// <summary>Whether <paramref name="username" /> is the username Discord gives a deleted account.</summary>
    [Pure]
    public static bool IsDeleted(string username) =>
        username.StartsWith(DeletedPrefix, StringComparison.Ordinal);

    /// <summary>The prefix Discord gives a deleted account's username.</summary>
    public const string DeletedPrefix = "deleted_user_";

    /// <summary>The value Discord sent, as it is.</summary>
    public static Username FromDiscord(string value) => new(value);

    /// <summary>Wraps a stored value as it is.</summary>
    internal static Username FromDatabase(string value) => new(value);

    [Pure]
    public bool Equals(Username other, StringComparison comparison) =>
        string.Equals(this.Value, other.Value, comparison);

    public override string ToString() => this.Value;
}
