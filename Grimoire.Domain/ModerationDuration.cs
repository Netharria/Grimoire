// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text.RegularExpressions;

namespace Grimoire.Domain;

/// <summary>
///     How long a mute or lock lasts: 1 to 36,500 of one unit. An end time computed from it can't overflow. Only
///     <see cref="From" /> makes one.
/// </summary>
public readonly record struct ModerationDuration
{
    /// <summary>100 years in days, as the commands' <c>[MinMaxValue(1, 36_500)]</c> allows.</summary>
    public const int MaxAmount = 36_500;

    public const string FormatMessage =
        "Give the length as a number and a unit, such as 10m, 2h or 7d.";

    private static readonly Regex _shape = new(
        @"^\s*(\d{1,6})\s*([a-z]+)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    private ModerationDuration(DurationType unit, int amount, TimeSpan value)
    {
        this.Unit = unit;
        this.Amount = amount;
        this.Value = value;
    }

    public DurationType Unit { get; }
    public int Amount { get; }
    public TimeSpan Value { get; }

    /// <summary>
    ///     A duration of <paramref name="amount" /> <paramref name="unit" />s. Fails with <see cref="Invalid" /> when
    ///     the amount is outside 1 to <see cref="MaxAmount" /> or the unit isn't a defined <see cref="DurationType" />.
    /// </summary>
    public static Validation<Error, ModerationDuration> From(DurationType unit, int amount)
    {
        if (amount is < 1 or > MaxAmount)
            return new Invalid(
                $"A mute or lock lasts from 1 to {MaxAmount} minutes, hours or days."
            );

        return unit switch
        {
            DurationType.Minutes => Success<Error, ModerationDuration>(
                new ModerationDuration(unit, amount, TimeSpan.FromMinutes(amount))
            ),
            DurationType.Hours => Success<Error, ModerationDuration>(
                new ModerationDuration(unit, amount, TimeSpan.FromHours(amount))
            ),
            DurationType.Days => Success<Error, ModerationDuration>(
                new ModerationDuration(unit, amount, TimeSpan.FromDays(amount))
            ),
            _ => new Invalid("Choose minutes, hours or days."),
        };
    }

    /// <summary>
    ///     A length as a moderator types it: a number and a unit, with or without a space:
    ///     "5m", "5 min", "5 minutes", "2h", "2 hrs", "7d", "1 day". Case doesn't matter. Bounds as <see cref="From" />.
    /// </summary>
    public static Validation<Error, ModerationDuration> Parse(string? text)
    {
        var match = _shape.Match(text ?? string.Empty);
        if (!match.Success)
            return new Invalid(FormatMessage);
        return UnitOf(match.Groups[2].Value)
            .Match(
                unit => From(unit, int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)),
                () => Fail<Error, ModerationDuration>(new Invalid(FormatMessage))
            );
    }

    /// <summary>The unit a word names, for <see cref="Parse" /> and the text converter's look at the next word.</summary>
    public static Option<DurationType> UnitOf(string word) =>
        word.ToLowerInvariant() switch
        {
            "m" or "min" or "mins" or "minute" or "minutes" => DurationType.Minutes,
            "h" or "hr" or "hrs" or "hour" or "hours" => DurationType.Hours,
            "d" or "day" or "days" => DurationType.Days,
            _ => None,
        };

    /// <summary>"1 Minute", "5 Minutes".</summary>
    public override string ToString()
    {
        var unit = this.Unit switch
        {
            DurationType.Minutes => "Minute",
            DurationType.Hours => "Hour",
            _ => "Day",
        };
        return this.Amount == 1 ? $"1 {unit}" : $"{this.Amount} {unit}s";
    }
}

/// <summary>The unit a moderator gives a mute or lock's length in. The slash commands offer these as choices.</summary>
public enum DurationType
{
    Minutes,
    Hours,
    Days,
}
