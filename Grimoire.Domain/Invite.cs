// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Domain;

public readonly record struct InviteCode
{
    private InviteCode(string value)
    {
        this.Value = value;
    }

    public string Value { get; }

    /// <summary>The value Discord sent, as it is.</summary>
    public static InviteCode FromDiscord(string value) => new(value);

    /// <summary>Wraps a stored value as it is.</summary>
    internal static InviteCode FromDatabase(string value) => new(value);

    public override string ToString() => this.Value;
}

public readonly record struct InviteUrl
{
    private InviteUrl(string value)
    {
        this.Value = value;
    }

    public string Value { get; }

    /// <summary>The value Discord sent, as it is.</summary>
    public static InviteUrl FromDiscord(string value) => new(value);

    /// <summary>Wraps a stored value as it is.</summary>
    internal static InviteUrl FromDatabase(string value) => new(value);

    public override string ToString() => this.Value;
}
