// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text;
using DSharpPlus.Commands.ContextChecks;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>
///     <c>/Diagnostics</c>: the shell. Every subcommand needs Manage Guild; each action's file declares its own
///     method. Check runs whatever modules are on; the Ignore group is Moderation's.
/// </summary>
[Command("Diagnostics")]
[Description("Checks the server setup for problems that stop the bot from working.")]
[RequireGuild]
[RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
internal sealed partial class DiagnosticsCommands(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Check")]
    [Description("Checks whether the bot can do its job in this server: mutes, locks and more.")]
    [PrivateReply]
    public Task CheckAsync(CommandContext ctx) =>
        runner.Run(
            ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            CheckDiagnostics<CommandRuntime>.Run
        );
}

/// <summary>
///     <c>/Diagnostics Check</c>: every module's checks that are on, with their progress shown as they run, then the
///     summary with the whole report attached. A failed read is the generic error: a report from missing settings
///     would look right and be wrong.
/// </summary>
public static class CheckDiagnostics<RT>
    where RT : Has<Eff<RT>, ICommandIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        GuildDiagnostics<RT>.Report(call.Guild).Map(CheckDiagnostics.Report);
}

public static class CheckDiagnostics
{
    [Pure]
    private static string Body(
        Diagnosis diagnosis,
        Seq<DiagnosticsSection> sections,
        TextStyle style
    )
    {
        var recent = DiagnosticsEmbeds.Recent(diagnosis.Recent, style, style != TextStyle.Markdown);
        var parts =
            sections.Map(section =>
                $"{style.Heading(DiagnosticsEmbeds.Name(section.Module))}\n{section.Summary}"
            )
            + (
                diagnosis.Skipped.IsEmpty
                    ? []
                    : Seq(string.Join("\n", diagnosis.Skipped.Map(Skipped)))
            )
            + (recent.Length > 0 ? Seq(recent) : []);
        var closing =
            diagnosis.Problems > 0
                ? CanDo(diagnosis, sections, style)
                : StillWould(sections, diagnosis.RepairChanges, style, diagnosis.FixChannels);
        return string.Join("\n\n", closing.Length > 0 ? parts.Add(closing) : parts).Trim();
    }

    [Pure]
    private static string Bullets(Seq<string> lines) =>
        string.Concat(lines.Map(line => $"- {line}\n"));

    /// <summary>
    ///     What <c>/Diagnostics Fix</c> would do: how many problems it fixes, then what it would change, as a list, then
    ///     how many are left to people.
    /// </summary>
    [Pure]
    private static string CanDo(
        Diagnosis diagnosis,
        Seq<DiagnosticsSection> sections,
        TextStyle style
    )
    {
        var automatic = diagnosis.Automatic;
        var byHand = diagnosis.Problems - automatic;
        var changes = sections.Bind(section => section.FixChanges) + diagnosis.RepairChanges;
        var fix = style.Code("/Diagnostics Fix");
        var rest =
            byHand == 0 ? "The attached report lists every channel."
            : automatic > 0 ? $"The other {byHand} need you: see the attached report."
            : "They need you: see the attached report.";
        if (changes.IsEmpty)
            return rest;

        var fixes =
            automatic > 0
                ? style.Bold(
                    $"{fix} can fix {automatic} of {DiagnosticsEmbeds.Count(diagnosis.Problems, "problem")}."
                )
                : $"{fix} can't fix these problems.";
        return $"{fixes} It would update {DiagnosticsEmbeds.Count(diagnosis.FixChannels, "channel")}"
            + (diagnosis.RepairChanges.IsEmpty ? " so mutes and locks keep working" : string.Empty)
            + ":\n"
            + Bullets(changes)
            + "\n"
            + rest;
    }

    /// <summary>The attached report's list of what Fix would change for the logs and for what Discord refused.</summary>
    [Pure]
    private static string RepairSection(FixPlan plan, TextStyle style)
    {
        var text = new StringBuilder();
        foreach (var purpose in Seq(FixReasons.LogChannel, FixReasons.RefusedPermission))
        {
            var channels = toSeq(
                plan.Edits.Filter(edit => edit.Purposes.Contains(purpose))
                    .Map(edit => edit.Channel)
                    .DistinctBy(channel => channel.Id)
            );
            if (channels.IsEmpty)
                continue;

            text.Append(
                $"{style.Bold(purpose.Heading)} "
                    + $"({DiagnosticsEmbeds.Count(channels.Count, "channel")})\n\n"
            );
            text.Append(
                    MarkdownText.Table(
                        channels.Map(channel => DiagnosticsEmbeds.Named(channel, style)),
                        3
                    )
                )
                .Append('\n');
        }

        return text.Length == 0
            ? string.Empty
            : DiagnosticsEmbeds.Heading(
                "What /Diagnostics Fix would change for the logs and refused permissions"
            ) + text;
    }

    /// <summary>The reply: the summary embed, with the whole report attached.</summary>
    [Pure]
    public static Reply Report(Diagnosis diagnosis) =>
        Reply.Of(Summary(diagnosis)).WithFile(CheckDiagnostics.FileName, Text(diagnosis));

    /// <summary>The line for a module whose checks were skipped because it's off.</summary>
    [Pure]
    public static string Skipped(Module module) =>
        $"{DiagnosticsEmbeds.Name(module)} is off, so its checks were skipped.";

    /// <summary>With no problems: what Fix would still change, so mutes and locks keep working later.</summary>
    [Pure]
    private static string StillWould(
        Seq<DiagnosticsSection> sections,
        Seq<string> repairs,
        TextStyle style,
        int channels
    )
    {
        var changes = sections.Bind(section => section.FixChanges) + repairs;
        return changes.IsEmpty
            ? string.Empty
            : $"{style.Code("/Diagnostics Fix")} would still update {DiagnosticsEmbeds.Count(channels, "channel")}, so mutes and locks keep "
                + $"working if permissions change later:\n{Bullets(changes).TrimEnd('\n')}";
    }

    /// <summary>
    ///     The summary: each module's section under its heading, the modules skipped, and what <c>/Diagnostics Fix</c>
    ///     would do. Yellow with problems, green without.
    /// </summary>
    [Pure]
    public static DiscordEmbed Summary(Diagnosis diagnosis)
    {
        var description = Body(
            diagnosis,
            diagnosis.Modules.Map(module => module.Embed),
            TextStyle.Markdown
        );
        return new DiscordEmbedBuilder()
            .WithColor(diagnosis.Problems > 0 ? GrimoireColor.Yellow : GrimoireColor.Green)
            .WithTitle(DiagnosticsEmbeds.Title)
            .WithDescription(
                description.Length <= DiagnosticsEmbeds.MaxDescriptionLength
                    ? description
                    : description[..(DiagnosticsEmbeds.MaxDescriptionLength - 3)] + "..."
            )
            .Build();
    }

    /// <summary>The attached Markdown report: the same summary, with names for mentions, then each module's details.</summary>
    [Pure]
    public static string Text(Diagnosis diagnosis)
    {
        var sections = diagnosis.Modules.Map(module => module.File);
        var style = TextStyle.File(diagnosis.Layout);
        return (
                $"# {DiagnosticsEmbeds.Title}\n\n"
                + Body(diagnosis, sections, style)
                + "\n\n"
                + string.Concat(sections.Map(section => section.Details))
                + RepairSection(diagnosis.Plan, style)
            ).TrimEnd('\n') + "\n";
    }

    public const string FileName = "server-diagnostics.md";
}
