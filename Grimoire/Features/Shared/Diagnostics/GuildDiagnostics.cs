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
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>One module's part of the report, rendered in one style.</summary>
/// <param name="Problems">The module's problems: its setup problems and its findings.</param>
/// <param name="Automatic">The problems <c>/Diagnostics Fix</c> can resolve.</param>
/// <param name="Kinds">Each problem's kind, for the findings counter: <c>mute_role_not_denied</c>, ….</param>
/// <param name="Summary">The section's part of the summary: no problems, or one line per kind.</param>
/// <param name="Details">The section's part of the attached report, after every summary.</param>
public sealed record DiagnosticsSection(Module Module, int Problems, int Automatic, Seq<string> Kinds, string Summary,
    string Details)
{
    /// <summary>What <c>/Diagnostics Fix</c> would do for the module, by purpose: "stop muted members posting in 20 channels".</summary>
    public Seq<string> FixChanges { get; init; }

    /// <summary>The distinct channels Fix would change for the module.</summary>
    public int FixChannels { get; init; }

    /// <summary>A sentence on what Fix changes beyond the problems; empty for none.</summary>
    public string Also { get; init; } = string.Empty;

    /// <summary>The module's own tags for the command's root span.</summary>
    public Tags Tags { get; init; } = Tags.Empty;
}

/// <summary>One module's section, for the embed and for the attached file.</summary>
public sealed record ModuleDiagnosis(DiagnosticsSection Embed, DiagnosticsSection File);

/// <summary>
///     What <c>/Diagnostics Check</c> found in a guild: a section per module that's on, the modules skipped, and what
///     <c>/Diagnostics Fix</c> would change.
/// </summary>
public sealed record Diagnosis(GuildLayout Layout, Seq<ModuleDiagnosis> Modules, Seq<Module> Skipped, FixPlan Plan)
{
    public int Problems => this.Modules.Sum(module => module.Embed.Problems);
    public int Automatic => this.Modules.Sum(module => module.Embed.Automatic);
    public int FixChannels => this.Modules.Sum(module => module.Embed.FixChannels);
}

/// <summary>
///     The diagnostics as an effect: the layout, then each module's checks while it's on, with the command's progress
///     between the steps, then Fix's plan and the telemetry. <c>/Diagnostics Check</c> reports it; <c>/Diagnostics
///     Fix</c> will act on its plan.
/// </summary>
public static class GuildDiagnostics<RT>
    where RT : Has<Eff<RT>, ICommandIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, ILogIO>, Has<Eff<RT>, ITelemetryIO>,
    Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, IDiscordIO>
{
    public static Eff<RT, Diagnosis> Report(GuildId guild) =>
        from _ in Command<RT>.Progress(DiagnosticsEmbeds.Title, DiagnosticsEmbeds.Reading)
        from layout in Discord<RT>.GetLayout(guild)
        from moderation in Settings<RT>.WhenEnabled<ModerationConfig>(guild)
        from ignores in IgnoresWhen(guild, moderation)
        from __ in Command<RT>.Progress(DiagnosticsEmbeds.Title,
            DiagnosticsEmbeds.Checking(layout.Channels.Count, layout.Roles.Count - 1))
        from result in Moderation(layout, moderation, ignores)
        from ___ in Command<RT>.Progress(DiagnosticsEmbeds.Title, DiagnosticsEmbeds.Planning)
        let diagnosis = Diagnosed(layout, moderation, result)
        from ____ in DiagnosticsTelemetry<RT>.Diagnosed(diagnosis)
        select diagnosis;

    /// <summary>The ignore list when Moderation is on; it's Moderation's document.</summary>
    private static Eff<RT, DiagnosticsIgnoreList> IgnoresWhen(GuildId guild, Option<ModerationConfig> moderation) =>
        moderation.IsSome
            ? Settings<RT>.Read<DiagnosticsIgnoreList>(guild)
            : Eff<RT, DiagnosticsIgnoreList>.Pure(DiagnosticsIgnoreList.Empty);

    private static Eff<RT, Option<DiagnosticsResult>> Moderation(GuildLayout layout, Option<ModerationConfig> moderation,
        DiagnosticsIgnoreList ignores) =>
        moderation.Match(
            Some: config => ModerationDiagnostics<RT>.Check(layout, Optional(config.MuteRole), ignores).Map(Some),
            None: () => Eff<RT, Option<DiagnosticsResult>>.Pure(None));

    private static Diagnosis Diagnosed(GuildLayout layout, Option<ModerationConfig> moderation,
        Option<DiagnosticsResult> result)
    {
        var plan = moderation
            .Map(config => FixPlan.Of(layout, MuteRoleState.Of(Optional(config.MuteRole), layout)))
            .IfNone(FixPlan.Empty);
        var sections = result.Map(found => ModerationDiagnosticsEmbeds.Module(layout, found, plan)).ToSeq();
        return new Diagnosis(layout, sections, moderation.IsSome ? [] : [Module.Moderation], plan);
    }
}
