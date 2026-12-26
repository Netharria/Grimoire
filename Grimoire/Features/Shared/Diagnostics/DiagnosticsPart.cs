// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Functional.Discord;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>A module's part of the diagnostics: its rules over the guild as read, while it has any there.</summary>
public sealed record DiagnosticsPart(Module Module, Func<GuildState, Option<ModuleRules>> Rules);

/// <summary>
///     One module's rules, opened over its settings: what Fix changes for it and what it finds, over any layout, and
///     how Fix's reply words its writes. Pure.
/// </summary>
/// <param name="Changes">The overwrite changes the module needs over a layout, for Fix to plan and write.</param>
/// <param name="Scan">The module's scan of a layout's channels.</param>
public sealed record ModuleRules(
    Module Module,
    Func<GuildLayout, Seq<ChannelChange>> Changes,
    Func<GuildLayout, ModuleScan> Scan
)
{
    /// <summary>Fix's reply's lines for the module's writes that succeeded: "blocked muted members from posting in 3 channels".</summary>
    public Func<FixOutcome, Seq<string>> Done { get; init; } = _ => [];

    /// <summary>Fix's reply when the module was checked and nothing needed changing.</summary>
    public string NothingToChange { get; init; } = FixEmbeds.NothingICanChange;

    /// <summary>What the module finds over the layout, every channel scanned at once.</summary>
    [Pure]
    public PartFindings Analyze(GuildLayout layout) =>
        this.Scan(layout).Add(layout.Channels).Found();
}

/// <summary>A module's scan of a layout's channels, a batch at a time, and what it found once every batch is in.</summary>
public sealed record ModuleScan(Func<Seq<ChannelLayout>, ModuleScan> Add, Func<PartFindings> Found);

/// <summary>What one module found over one layout, in the report's terms.</summary>
/// <param name="Problems">Every problem the module found.</param>
/// <param name="Automatic">The problems <c>/Diagnostics Fix</c> can resolve.</param>
public sealed record PartFindings(Module Module, int Problems, int Automatic)
{
    /// <summary>Check's section for the module, given Fix's plan over the same layout and the attached file's style.</summary>
    public required Func<FixPlan, TextStyle, ModuleDiagnosis> Section { get; init; }

    /// <summary>Fix's "Still to do" for the module, given what a second Fix would still change, in a style.</summary>
    public required Func<FixPlan, TextStyle, DiagnosticsSection> Still { get; init; }
}
