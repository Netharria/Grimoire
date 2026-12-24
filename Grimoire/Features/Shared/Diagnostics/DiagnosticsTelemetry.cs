// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.RegularExpressions;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.Diagnostics;

public static class DiagnosticsTelemetry<RT>
    where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>The root span's tags, each problem counted by its module and kind, and each issue checked again.</summary>
    public static Eff<RT, Unit> Diagnosed(GuildState state, Diagnosis diagnosis) =>
        from _ in Telemetry<RT>.Tag(DiagnosticsTelemetry.Tags(state, diagnosis))
        from __ in Counted(
            Counter.DiagnosticsFindings,
            diagnosis.Modules.Bind(module =>
                module.Embed.Kinds.Map(kind =>
                    Tags.Of(
                        (
                            DiagnosticsTelemetry.DiagnosticsModule,
                            DiagnosticsTelemetry.KindOf(module.Embed.Module)
                        ),
                        (DiagnosticsTelemetry.DiagnosticsKind, kind)
                    )
                )
            )
        )
        from ___ in Counted(
            Counter.GuildIssuesRechecked,
            DiagnosticsTelemetry.Rechecked(diagnosis.Recent)
        )
        select unit;

    private static Eff<RT, Unit> Counted(Counter counter, Seq<Tags> tags) =>
        tags.Fold(Effect.Done<RT>(), (counted, each) =>
            counted.Bind(_ => Telemetry<RT>.Count(counter, each))
        );

    /// <summary>Fix's part: what it read, and each issue checked again over the layout it left.</summary>
    public static Eff<RT, Unit> Rechecked(
        GuildState state,
        SettingsResult settings,
        RecentProblems recent
    ) =>
        from _ in Telemetry<RT>.Tag(DiagnosticsTelemetry.Read(state, settings, recent))
        from __ in Counted(Counter.GuildIssuesRechecked, DiagnosticsTelemetry.Rechecked(recent))
        select unit;
}

/// <summary>The diagnostics' tag values. Every value is bounded. Pure.</summary>
public static partial class DiagnosticsTelemetry
{
    public const string DiagnosticsAutomatic = "grimoire.diagnostics.automatic";
    public const string DiagnosticsByHand = "grimoire.diagnostics.by_hand";
    public const string DiagnosticsFixChannels = "grimoire.diagnostics.fix_channels";
    public const string DiagnosticsKind = "grimoire.diagnostics.kind";
    public const string DiagnosticsModule = "grimoire.diagnostics.module";
    public const string DiagnosticsLeftovers = "grimoire.diagnostics.leftovers";
    public const string DiagnosticsLookups = "grimoire.diagnostics.lookups";
    public const string DiagnosticsRecentIssues = "grimoire.diagnostics.recent_issues";
    public const string DiagnosticsIssuesCleared = "grimoire.diagnostics.issues_cleared";
    public const string GuildIssueStatus = "grimoire.guild_issues.status";
    public const string GuildIssueCheck = "grimoire.guild_issues.check";

    /// <summary>Each recorded issue checked again: its status and its check's case.</summary>
    [Pure]
    public static Seq<Tags> Rechecked(RecentProblems recent) =>
        recent.Shown.Map(problem => Recheck(problem.Status, problem.Issue.Check))
        + recent.Cleared.Map(issue => Recheck(IssueStatus.Resolved, issue.Check));

    /// <summary>
    ///     The totals on the root span: the problems by who fixes them, the channels Fix would change, the settings
    ///     naming deleted things, the lookups, the recent issues read and those cleared; each module's own tags.
    /// </summary>
    [Pure]
    public static Tags Tags(GuildState state, Diagnosis diagnosis) =>
        diagnosis.Modules.Fold(
            Functional
                .Telemetry.Tags.Of(
                    (DiagnosticsTelemetry.DiagnosticsAutomatic, diagnosis.Automatic),
                    (
                        DiagnosticsTelemetry.DiagnosticsByHand,
                        diagnosis.Problems - diagnosis.Automatic
                    ),
                    (DiagnosticsTelemetry.DiagnosticsFixChannels, diagnosis.FixChannels)
                )
                .Add(Read(state, diagnosis.Settings, diagnosis.Recent)),
            (tags, module) => tags.Add(module.Embed.Tags)
        );

    /// <summary>What Check and Fix both tag: the leftovers, the lookups, the recent issues and those cleared.</summary>
    [Pure]
    public static Tags Read(GuildState state, SettingsResult settings, RecentProblems recent) =>
        Functional.Telemetry.Tags.Of(
            (DiagnosticsTelemetry.DiagnosticsLeftovers, settings.Leftovers.Count),
            (DiagnosticsTelemetry.DiagnosticsLookups, state.Lookups.Count),
            (DiagnosticsTelemetry.DiagnosticsRecentIssues, state.Recent.Count),
            (DiagnosticsTelemetry.DiagnosticsIssuesCleared, recent.Cleared.Count)
        );

    [Pure]
    private static Tags Recheck(IssueStatus status, IssueCheck check) =>
        Functional.Telemetry.Tags.Of(
            (DiagnosticsTelemetry.GuildIssueStatus, KindOf(status)),
            (DiagnosticsTelemetry.GuildIssueCheck, CheckOf(check))
        );

    /// <summary>A problem's kind as the counter tags it: <c>MuteRoleAboveBot</c> becomes <c>mute_role_above_bot</c>.</summary>
    [Pure]
    public static string KindOf<T>(T kind)
        where T : struct, Enum => Snake(kind.ToString());

    [Pure]
    private static string Snake(string name) => Words().Replace(name, "_$1").ToLowerInvariant();

    [GeneratedRegex("(?<=[a-z])([A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    /// <summary>An issue check's case as the counter tags it: <c>LogPostable</c> becomes <c>log_postable</c>.</summary>
    [Pure]
    public static string CheckOf(IssueCheck check) => Snake(check.GetType().Name);
}
