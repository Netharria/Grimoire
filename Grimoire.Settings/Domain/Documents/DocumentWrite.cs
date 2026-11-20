// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Settings.Domain.Documents;

/// <summary>The latest stored version of a document.</summary>
public sealed record StoredDocument<T>(int Version, T Document);

/// <summary>
///     What a write does, decided from the latest version (spec 3.1, section 3.3). Pure, so the write loop's only
///     effects are SQL.
/// </summary>
public abstract record WritePlan<T, R>
{
    private WritePlan() { }

    /// <summary>The change leaves the document equal, by value: store nothing.</summary>
    public sealed record Keep(T Current) : WritePlan<T, R>;

    /// <summary>Store <paramref name="Document" /> as <paramref name="Version" />, if that is still the next one.</summary>
    public sealed record Insert(int Version, T Document, R Result) : WritePlan<T, R>;
}

public static class DocumentWrite
{
    /// <summary>
    ///     Applies the change to the latest version, or to <c>T.Empty</c> when there is none. A failed change fails the
    ///     plan. Equality is <see cref="EqualityComparer{T}.Default" />: on a generic <c>T</c>, <c>==</c> compares
    ///     references, so every write would count as a change (the bug spec 2.2 found).
    /// </summary>
    public static Fin<WritePlan<T, R>> Plan<T, R>(Option<StoredDocument<T>> latest, Func<T, Fin<(T Document, R Result)>> change)
        where T : class, ISettingsDocument<T>
    {
        var current = latest.Map(stored => stored.Document).IfNone(T.Empty);
        var version = latest.Map(stored => stored.Version).IfNone(0);
        return change(current).Map<WritePlan<T, R>>(changed =>
            EqualityComparer<T>.Default.Equals(changed.Document, current)
                ? new WritePlan<T, R>.Keep(current)
                : new WritePlan<T, R>.Insert(version + 1, changed.Document, changed.Result));
    }
}
