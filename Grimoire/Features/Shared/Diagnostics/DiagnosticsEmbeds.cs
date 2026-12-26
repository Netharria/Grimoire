// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>
///     The diagnostics' shared wording: the report joined from each module's section, the progress, and the ignore
///     list's replies, pages and log lines. Pure.
/// </summary>
public static class DiagnosticsEmbeds
{
    public const string Title = "Server diagnostics";
    public const int MaxDescriptionLength = 4000;

    public const string Reading =
        "Step 1 of 3: reading this server's settings, channels and roles…";

    public const string RecentTitle = "Recent problems";

    /// <summary>The modules in the report's order.</summary>
    public static readonly Seq<Module> Order =
    [
        Module.Moderation,
        Module.General,
        Module.AntiSpam,
        Module.MessageLog,
        Module.UserLog,
        Module.Leveling,
    ];

    /// <summary>A module in words, as its section is headed.</summary>
    [Pure]
    public static string Name(Module module) =>
        module switch
        {
            Module.Moderation => "Moderation",
            Module.General => "General",
            Module.AntiSpam => "Spam filter",
            Module.MessageLog => "Message log",
            Module.UserLog => "User log",
            Module.Leveling => "Leveling",
            Module.Commands => "Custom commands",
            _ => module.ToString(),
        };

    /// <summary>
    ///     "Recent problems": the recorded issues that still hold or can't be checked, newest first, each with its fix
    ///     (automatic when Fix's plan would clear it), when it was last seen and how often; and how many were cleared.
    ///     Empty with neither.
    /// </summary>
    [Pure]
    public static string Recent(RecentProblems recent, TextStyle style, bool file)
    {
        var cleared = recent.Cleared.Count;
        if (recent.Shown.IsEmpty)
            return cleared == 0
                ? string.Empty
                : $"{style.Heading(RecentTitle)}\nCleared {Count(cleared, "problem")} that {(cleared == 1 ? "is" : "are")} fixed now.";

        var intro =
            "Problems I ran into in the past week that are still there, newest first."
            + (
                cleared > 0
                    ? $" I cleared {cleared} that {(cleared == 1 ? "is" : "are")} fixed now."
                    : string.Empty
            );
        return $"{style.Heading(RecentTitle)}\n{intro}\n"
            + string.Join(
                "\n",
                recent.Shown.Map(problem => "- " + RecentLine(problem, style, file))
            );
    }

    /// <summary>"I can't post the delete log in #x. *Automatic:* run `/Diagnostics Fix`. — last seen &lt;t:…:R&gt;, 4 times."</summary>
    [Pure]
    public static string RecentLine(RecentProblem problem, TextStyle style, bool file)
    {
        var issue = problem.Issue;
        var fix = problem.Automatic
            ? $"{style.Italic("Automatic:")} run {style.Code("/Diagnostics Fix")}."
            : $"{style.Italic("By hand:")} {Uncapitalised(issue.SuggestedFix)}";
        var seen = file
            ? issue.LastSeen.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                + " UTC"
            : $"<t:{issue.LastSeen.ToUnixTimeSeconds()}:R>";
        return $"{issue.Summary} {fix} — last seen {seen}"
            + (issue.Count > 1 ? $", {issue.Count} times." : ".");
    }

    /// <summary>The text with its first letter lowered, unless it starts an acronym or a name in capitals.</summary>
    [Pure]
    public static string Uncapitalised(string text) =>
        text.Length > 1 && char.IsUpper(text[0]) && !char.IsUpper(text[1])
            ? char.ToLowerInvariant(text[0]) + text[1..]
            : text;

    /// <summary>
    ///     For each purpose in turn, a bold heading with its channel count and a table of the distinct channels written
    ///     for it. A purpose without a channel is left out.
    /// </summary>
    [Pure]
    public static string ByPurpose(
        Seq<FixReason> purposes,
        Seq<(Set<FixReason> Purposes, ChannelSnapshot Channel)> writes,
        TextStyle style
    )
    {
        var text = new StringBuilder();
        foreach (var purpose in purposes)
        {
            var channels = toSeq(
                writes
                    .Filter(write => write.Purposes.Contains(purpose))
                    .Map(write => write.Channel)
                    .DistinctBy(channel => channel.Id)
            );
            if (channels.IsEmpty)
                continue;

            text.Append($"{style.Bold(purpose.Heading)} ({Count(channels.Count, "channel")})\n\n");
            text.Append(MarkdownText.Table(channels.Map(channel => Named(channel, style)), 3))
                .Append('\n');
        }

        return text.ToString();
    }

    /// <summary>The channel as the report names it, a category marked as one.</summary>
    [Pure]
    public static string Named(ChannelSnapshot channel, TextStyle style) =>
        style.Channel(channel.Id)
        + (channel.Type is DiscordChannelType.Category ? " (category)" : string.Empty);

    /// <summary>"1 channel", "12 channels".</summary>
    [Pure]
    public static string Count(int count, string noun) =>
        count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    /// <summary>A section's heading in the attached Markdown file.</summary>
    [Pure]
    public static string Heading(string title) => $"### {title}\n\n";
}
