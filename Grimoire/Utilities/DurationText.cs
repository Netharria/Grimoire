// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;

namespace Grimoire.Utilities;

/// <summary>A length of time as the settings replies say it. Pure.</summary>
public static class DurationText
{
    /// <summary>"1 day", "3 minutes", "90 seconds": the largest whole unit.</summary>
    [Pure]
    public static string Of(TimeSpan span) =>
        span switch
        {
            { TotalDays: >= 1 } when span.TotalDays % 1 == 0 => Unit((int)span.TotalDays, "day"),
            { TotalHours: >= 1 } when span.TotalHours % 1 == 0 => Unit(
                (int)span.TotalHours,
                "hour"
            ),
            { TotalMinutes: >= 1 } when span.TotalMinutes % 1 == 0 => Unit(
                (int)span.TotalMinutes,
                "minute"
            ),
            _ => Unit((int)span.TotalSeconds, "second"),
        };

    private static string Unit(int count, string unit) =>
        $"{count.ToString(CultureInfo.InvariantCulture)} {unit}{(count == 1 ? "" : "s")}";
}
