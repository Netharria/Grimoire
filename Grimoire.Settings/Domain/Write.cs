// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Settings.Domain;

/// <summary>
///     What a settings write did. Both cases are successes: a write of the value a setting already has stores nothing,
///     and the caller still treats it as done. Neither case holds wording: each command words an unchanged write
///     itself.
/// </summary>
public closed record Write<T>
{
    /// <summary>Maps a saved value. An unchanged write stays unchanged.</summary>
    public Write<TOut> Map<TOut>(Func<T, TOut> mapper) =>
        this.Match<Write<TOut>>(
            value => new Write<TOut>.Saved(mapper(value)),
            () => new Write<TOut>.Unchanged()
        );

    public TOut Match<TOut>(Func<T, TOut> saved, Func<TOut> unchanged) =>
        this switch
        {
            Saved(var value) => saved(value),
            Unchanged => unchanged(),
        };

    public sealed record Saved(T Value) : Write<T>;

    /// <summary>The value was already set, so nothing was stored.</summary>
    public sealed record Unchanged : Write<T>;

    /// <summary>This case as a <see cref="Write{T}" />.</summary>
    public Write<T> As() => this;
}
