// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Settings.Domain.Values;

/// <summary>How soon after it was added a removed reaction is logged: 1 to 300 seconds, 30 by default.</summary>
public readonly record struct QuickRemovalWindow
{
    public const int MinSeconds = 1;
    public const int MaxSeconds = 300;
    public static readonly QuickRemovalWindow Default = new(TimeSpan.FromSeconds(30));

    private QuickRemovalWindow(TimeSpan value)
    {
        this.Value = value;
    }

    public TimeSpan Value { get; }

    internal long TotalSeconds => (long)this.Value.TotalSeconds;

    /// <summary>Wraps a stored window, in whole seconds, without checking today's limits.</summary>
    internal static QuickRemovalWindow FromDatabase(long seconds) =>
        new(TimeSpan.FromSeconds(seconds));

    /// <summary>A new window in seconds, which must be within today's limits.</summary>
    public static Validation<Error, QuickRemovalWindow> Create(int seconds) =>
        seconds is >= MinSeconds and <= MaxSeconds
            ? Success<Error, QuickRemovalWindow>(
                new QuickRemovalWindow(TimeSpan.FromSeconds(seconds))
            )
            : new Invalid(
                $"The reaction removal window must be between {MinSeconds} and {MaxSeconds} seconds."
            );
}
