// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using JetBrains.Annotations;

namespace Grimoire.Domain;

public readonly record struct InviteCode
{
    private InviteCode(string value)
    {
        Value = value;
    }

    public string Value { get; }

    /// <summary>The value Discord sent, as it is.</summary>
    public static InviteCode FromDiscord(string value) => new(value);

    /// <summary>Wraps a stored value as it is.</summary>
    internal static InviteCode FromDatabase(string value) => new(value);

    public override string ToString() => Value;
}

public readonly record struct InviteUrl
{
    private InviteUrl(string value)
    {
        Value = value;
    }

    public string Value { get; }

    /// <summary>The value Discord sent, as it is.</summary>
    public static InviteUrl FromDiscord(string value) => new(value);

    /// <summary>Wraps a stored value as it is.</summary>
    internal static InviteUrl FromDatabase(string value) => new(value);

    public override string ToString() => Value;
}

/// <summary>How many times an invite can be used.</summary>
public closed record InviteLimit
{
    /// <summary>Discord's <c>max_uses</c>, where 0 is unlimited.</summary>
    [Pure]
    public static InviteLimit Of(int maxUses) => maxUses > 0 ? new UpTo(maxUses) : new Unlimited();

    /// <summary>Whether <paramref name="uses" /> leaves exactly one use.</summary>
    [Pure]
    public abstract bool HasOneLeft(int uses);

    public sealed record Unlimited : InviteLimit
    {
        public override bool HasOneLeft(int uses) => false;
    }

    public sealed record UpTo(int Max) : InviteLimit
    {
        public override bool HasOneLeft(int uses) => uses + 1 == Max;
    }
}

/// <summary>When an invite stops working.</summary>
public closed record InviteExpiry
{
    /// <summary>Discord's <c>created_at</c> and <c>max_age</c> in seconds, where 0 never expires.</summary>
    [Pure]
    public static InviteExpiry Of(DateTimeOffset createdAt, int maxAgeSeconds) =>
        maxAgeSeconds > 0 ? new At(createdAt.AddSeconds(maxAgeSeconds)) : new Never();

    /// <summary>Whether the invite has stopped working by <paramref name="now" />.</summary>
    [Pure]
    public abstract bool HasPassed(DateTimeOffset now);

    public sealed record Never : InviteExpiry
    {
        public override bool HasPassed(DateTimeOffset now) => false;
    }

    public sealed record At(DateTimeOffset Time) : InviteExpiry
    {
        public override bool HasPassed(DateTimeOffset now) => now >= Time;
    }
}
