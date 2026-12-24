// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;

namespace Grimoire.Features.Moderation.ModSettings;

/// <summary>An auto pardon window as the replies and the View say it: in years, months (30 days) or days.</summary>
public static class AutoPardonText
{
    [Pure]
    public static string Of(TimeSpan length)
    {
        var days = (long)length.TotalDays;
        return days % 365 == 0 ? Count(days / 365, "year")
            : days % 30 == 0 ? Count(days / 30, "month")
            : Count(days, "day");
    }

    [Pure]
    private static string Count(long amount, string unit) =>
        $"{amount.ToString(CultureInfo.InvariantCulture)} {unit}{(amount == 1 ? "" : "s")}";
}
