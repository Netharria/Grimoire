// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Settings.Domain.Documents;

public static class DocumentWrite
{
    /// <summary>
    ///     Applies the change to the latest version, or to <c>T.Empty</c> when there is none. A failed change fails the
    ///     plan. A change that leaves the document equal by <see cref="EqualityComparer{T}.Default" /> plans a
    ///     <see cref="WritePlan{T, R}.Keep" />.
    /// </summary>
    public static Fin<WritePlan<T, R>> Plan<T, R>(
        Option<StoredDocument<T>> latest,
        Func<T, Fin<(T Document, R Result)>> change
    )
        where T : class, ISettingsDocument<T>
    {
        var current = latest.Map(stored => stored.Document).IfNone(T.Empty);
        var version = latest.Map(stored => stored.Version).IfNone(0);
        return change(current)
            .Map(changed =>
                EqualityComparer<T>.Default.Equals(changed.Document, current)
                    ? new WritePlan<T, R>.Keep(current).As()
                    : new WritePlan<T, R>.Insert(version + 1, changed.Document, changed.Result).As()
            );
    }
}

/// <summary>
///     What a write does, decided from the latest version. Pure: the write loop's only effects are SQL.
/// </summary>
public closed record WritePlan<T, R>
{
    /// <summary>The change leaves the document equal, by value: store nothing.</summary>
    public sealed record Keep(T Current) : WritePlan<T, R>;

    /// <summary>Store <paramref name="Document" /> as <paramref name="Version" />, if that is still the next one.</summary>
    public sealed record Insert(int Version, T Document, R Result) : WritePlan<T, R>;

    /// <summary>This case as a <see cref="WritePlan{T, R}" />.</summary>
    public WritePlan<T, R> As() => this;
}

/// <summary>The latest stored version of a document.</summary>
public sealed record StoredDocument<T>(int Version, T Document);
