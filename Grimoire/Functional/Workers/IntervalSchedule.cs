// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Functional.Workers;

/// <summary>Whether a job that runs once per interval is due. Pure.</summary>
public static class IntervalSchedule
{
    /// <summary>Due when it hasn't run since startup, or last ran at least <paramref name="every" /> ago.</summary>
    [Pure]
    public static bool IsDue(Option<DateTimeOffset> lastRun, DateTimeOffset now, TimeSpan every) =>
        lastRun.Match(last => now - last >= every, () => true);
}
