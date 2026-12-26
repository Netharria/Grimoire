// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Telemetry;
using LanguageExt;

namespace Grimoire.Functional.Boundary;

/// <summary>When a command's progress is shown, and how it looks. Pure.</summary>
public static class ProgressRules
{
    /// <summary>The <c>grimoire.progress.step</c> of a milestone.</summary>
    public const string Milestone = "milestone";

    /// <summary>The <c>grimoire.progress.step</c> of a counted update.</summary>
    public const string Counted = "counted";

    /// <summary>The least time between a counted update and the progress before it.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromSeconds(1);

    /// <summary>
    ///     Whether a counted update is shown: always when no progress has been, otherwise once <paramref name="gap" />
    ///     has passed since the last.
    /// </summary>
    [Pure]
    public static bool Due(Option<TimeSpan> sinceLastShown, TimeSpan gap) =>
        sinceLastShown.Match(since => since >= gap, () => true);

    /// <summary>The progress message: the command's title, and the step in hand.</summary>
    [Pure]
    public static DiscordEmbed Embed(string title, string step) =>
        new DiscordEmbedBuilder()
            .WithColor(GrimoireColor.Purple)
            .WithTitle(title)
            .WithDescription(step)
            .Build();

    /// <summary>The <c>progress</c> span event's tags.</summary>
    [Pure]
    public static Tags Tags(string step, bool shown) =>
        Telemetry.Tags.Of(
            (TelemetryNames.ProgressStep, step),
            (TelemetryNames.ProgressShown, shown)
        );
}
