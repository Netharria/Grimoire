// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Settings.Domain.Documents;

/// <summary>Who made a version of a settings document (spec 3.1, section 3.8).</summary>
public abstract record Provenance
{
    private Provenance() { }

    /// <summary>
    ///     Carried over from <c>main</c>'s tables by the legacy copy (specs 2.2 and 2.5), which wrote <c>SetBy</c> 0 and
    ///     <c>SetAt</c> 0001-01-01 because neither was known.
    /// </summary>
    public sealed record Copied : Provenance;

    public sealed record SetBy(ModeratorId Moderator, DateTimeOffset At) : Provenance;

    /// <summary>
    ///     Reads the stored pair. The legacy copy's sentinels become <see cref="Copied" /> here and nowhere else, so no
    ///     other code sees a moderator id of 0 or the year 1 (DD-6).
    /// </summary>
    public static Provenance FromDatabase(ulong setBy, DateTimeOffset setAt)
        => setBy == 0 && setAt == DateTimeOffset.MinValue ? new Copied() : new SetBy(new ModeratorId(setBy), setAt);
}

/// <summary>One stored version of a document, with who made it.</summary>
public sealed record SettingsVersion<T>(int Version, T Document, Provenance Provenance);

/// <summary>The newest versions of a document, newest first, and how many versions there are in all.</summary>
public sealed record SettingsHistory<T>(Seq<SettingsVersion<T>> Newest, int Total);
