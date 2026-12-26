// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Shared.Diagnostics;

internal sealed partial class DiagnosticsCommands
{
    [UsedImplicitly]
    [Command("Fix")]
    [Description(
        "Updates channel permissions so mutes, locks and the logs work wherever the bot can change them."
    )]
    [PrivateReply]
    [SlowAfter(120)]
    public Task FixAsync(CommandContext ctx) =>
        runner.Run(
            ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            FixDiagnostics<CommandRuntime>.Run
        );
}

/// <summary>
///     <c>/Diagnostics Fix</c>: reads the server again, then carries out the plan <c>/Diagnostics Check</c> reports
///     (each module's edits, and the repairs whatever modules are on), clears the recorded issues it
///     fixed, and replies with what it did and what's still to do by hand. A failed read fails the command before
///     anything is written.
/// </summary>
public static class FixDiagnostics<RT>
    where RT : Has<Eff<RT>, ICommandIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IDatabaseIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        from _ in Command<RT>.Progress(FixEmbeds.Title, DiagnosticsEmbeds.Reading)
        from state in GuildDiagnostics<RT>.Read(call.Guild)
        from outcome in ApplyFix<RT>.Run(
            call,
            state.Layout,
            state.Rules,
            state.RepairChanges,
            FixEmbeds.Fix
        )
        let report = FixReport.Of(state, outcome)
        from __ in GuildDiagnostics<RT>.Resolve(call.Guild, report.ProblemsAfter.Cleared)
        from ___ in DiagnosticsTelemetry<RT>.Rechecked(
            state,
            report.SettingsAfter,
            report.ProblemsAfter
        )
        select FixEmbeds.Reply(outcome, report.Extras);
}

/// <summary>
///     The rest of the diagnostics around a run of Fix: the settings check and the recorded issues before it and over
///     the layout it left, and what that adds to Fix's reply.
/// </summary>
public sealed record FixReport(
    SettingsResult SettingsBefore,
    SettingsResult SettingsAfter,
    RecentProblems ProblemsBefore,
    RecentProblems ProblemsAfter,
    FixExtras Extras
)
{
    [System.Diagnostics.Contracts.Pure]
    public static FixReport Of(GuildState state, FixOutcome outcome)
    {
        var settingsBefore = state.Check(state.Layout);
        var problemsBefore = state.Problems(state.Layout);
        var settingsAfter = state.Check(outcome.After);
        var problemsAfter = state.Problems(outcome.After);
        var modules = DiagnosticsEmbeds.Order.Filter(state.IsOn);
        var lines = modules.Map(module =>
            (
                Module: module,
                Lines: FixDiagnostics.ByHand(
                    settingsAfter.For(module),
                    TextStyle.MarkdownIn(outcome.After)
                )
            )
        );
        var embed =
            lines.Bind(entry => entry.Lines)
            + problemsAfter.Shown.Map(problem =>
                DiagnosticsEmbeds.RecentLine(problem, TextStyle.Markdown, false)
            );
        var parts = state.Rules.Map(rules => rules.Module);
        var extras = new FixExtras(
            settingsBefore.Problems + problemsBefore.Shown.Count,
            settingsAfter.Problems + problemsAfter.Shown.Count,
            settingsAfter.Problems - settingsAfter.Automatic + problemsAfter.Shown.Count,
            state.Logs,
            embed.IsEmpty
                ? string.Empty
                : "**Still to do by hand:**\n" + string.Join("\n", embed.Map(line => $"- {line}")),
            File(settingsAfter, problemsAfter, modules, parts, state.FileStyle(outcome.After))
        )
        {
            Names = state.Names,
        };
        return new FixReport(settingsBefore, settingsAfter, problemsBefore, problemsAfter, extras);
    }

    /// <summary>
    ///     The attached report's "Still to do" past the modules' own: each module's lines and leftovers, then the recent
    ///     problems. A module with a part of its own heads its lines as its settings.
    /// </summary>
    [System.Diagnostics.Contracts.Pure]
    private static string File(
        SettingsResult settings,
        RecentProblems problems,
        Seq<Module> modules,
        Seq<Module> parts,
        TextStyle style
    )
    {
        var text = new StringBuilder();
        foreach (var module in modules)
        {
            var mine = settings.For(module);
            var lines =
                SettingsDiagnosticsEmbeds.Lines(mine, style)
                + mine.Leftovers.Map(leftover =>
                    SettingsDiagnosticsEmbeds.Leftover(leftover, style)
                );
            if (lines.IsEmpty)
                continue;

            text.Append(
                    DiagnosticsEmbeds.Heading(
                        parts.Exists(part => part == module)
                            ? $"{DiagnosticsEmbeds.Name(module)} settings"
                            : DiagnosticsEmbeds.Name(module)
                    )
                )
                .Append(string.Concat(lines.Map(line => $"- {line}\n")))
                .Append('\n');
        }

        if (!problems.Shown.IsEmpty)
            text.Append(DiagnosticsEmbeds.Heading(DiagnosticsEmbeds.RecentTitle))
                .Append(
                    string.Concat(
                        problems.Shown.Map(problem =>
                            $"- {DiagnosticsEmbeds.RecentLine(problem, style, true)}\n"
                        )
                    )
                )
                .Append('\n');
        return text.ToString();
    }
}

public static class FixDiagnostics
{
    /// <summary>The lines only people can act on: every setup problem and each finding that isn't automatic.</summary>
    [Pure]
    public static Seq<string> ByHand(SettingsResult result, TextStyle style) =>
        result.Setup.Map(finding => SettingsDiagnosticsEmbeds.Setup(finding, style))
        + result
            .Findings.Filter(finding => finding.Remedy is not Remedy.Automatic)
            .Map(finding => SettingsDiagnosticsEmbeds.Line(finding, style));
}
