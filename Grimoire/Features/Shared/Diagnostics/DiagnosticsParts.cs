// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>The modules' scans as an effect, with the command's progress between batches.</summary>
public static class DiagnosticsScan<RT>
    where RT : Has<Eff<RT>, ICommandIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>The channels scanned between two counted updates.</summary>
    public const int BatchSize = 100;

    /// <summary>
    ///     What each module finds over the layout, every module's scan given each batch of channels in turn; a counted
    ///     update between batches when there's more than one.
    /// </summary>
    /// <param name="title">The progress title: the command's whose step this is.</param>
    public static Eff<RT, Seq<PartFindings>> Run(
        GuildLayout layout,
        Seq<ModuleRules> modules,
        string title
    )
    {
        var total = layout.Channels.Count;
        return toSeq(layout.Channels.Chunk(BatchSize))
            .Fold(
                Eff<RT, (Seq<ModuleScan> Scans, int Done)>.Pure(
                    (modules.Map(module => module.Scan(layout)), 0)
                ),
                (sofar, batch) => sofar.Bind(state => Batch(state, toSeq(batch), total, title))
            )
            .Map(state => state.Scans.Map(scan => scan.Found()));
    }

    private static Eff<RT, (Seq<ModuleScan> Scans, int Done)> Batch(
        (Seq<ModuleScan> Scans, int Done) state,
        Seq<ChannelLayout> batch,
        int total,
        string title
    )
    {
        var done = state.Done + batch.Count;
        return Effect
            .When(
                !state.Scans.IsEmpty && total > BatchSize && done < total,
                Command<RT>.Progress(title, DiagnosticsParts.Checked(done, total), done, total)
            )
            .Map(_ => (state.Scans.Map(scan => scan.Add(batch)), done));
    }
}

/// <summary>Every module's part of the diagnostics, in the report's order.</summary>
public static class DiagnosticsParts
{
    public static Seq<DiagnosticsPart> All { get; } = [ModerationDiagnostics.Part];

    [Pure]
    public static string Checked(int done, int total) => $"Checked {done} of {total} channels…";
}
