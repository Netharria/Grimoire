// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;

namespace Grimoire.Domain;

/// <summary>A non-zero positive XP amount. Used for Earned, Awarded, and Migrated entries.</summary>
public readonly record struct PositiveXpAmount
{
    private PositiveXpAmount(long value)
    {
        this.Value = value;
    }

    public long Value { get; }

    /// <summary>Wraps a stored value without validating it.</summary>
    internal static PositiveXpAmount FromDatabase(long value) => new(value);

    public static Validation<Error, PositiveXpAmount> Create(long value) =>
        value > 0
            ? Success<Error, PositiveXpAmount>(new PositiveXpAmount(value))
            : new Invalid("XP amount must be greater than zero.");

    public override string ToString() => this.Value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>A non-zero negative XP amount. Used for Reclaimed entries.</summary>
public readonly record struct NegativeXpAmount
{
    private NegativeXpAmount(long value)
    {
        this.Value = value;
    }

    public long Value { get; }

    /// <summary>Wraps a stored value without validating it.</summary>
    internal static NegativeXpAmount FromDatabase(long value) => new(value);

    public static Validation<Error, NegativeXpAmount> Create(long value) =>
        value < 0
            ? Success<Error, NegativeXpAmount>(new NegativeXpAmount(value))
            : new Invalid("XP amount must be less than zero.");

    public override string ToString() => this.Value.ToString(CultureInfo.InvariantCulture);
}
