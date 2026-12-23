// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.


using JetBrains.Annotations;

namespace Grimoire.Domain;

/// <summary>Times as Postgres stores them.</summary>
public static class StoredTime
{
    /// <summary>
    ///     The time truncated to whole microseconds, in UTC: the value a <c>timestamptz</c> column gives back, so a
    ///     time the code holds equals the stored one.
    /// </summary>
    [Pure]
    public static DateTimeOffset Of(DateTimeOffset time) =>
        new(time.UtcTicks - (time.UtcTicks % TimeSpan.TicksPerMicrosecond), TimeSpan.Zero);
}
