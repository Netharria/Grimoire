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

    /// <summary>"I can't post the delete log in #x. *Fix automatically:* run `/Diagnostics Fix`. — last seen &lt;t:…:R&gt;, 4 times."</summary>
    [Pure]
    public static string RecentLine(RecentProblem problem, TextStyle style, bool file)
    {
        var issue = problem.Issue;
        var fix = problem.Automatic
            ? $"{style.Italic("Fix automatically:")} run {style.Code("/Diagnostics Fix")}."
            : $"{style.Italic("Fix by hand:")} {Uncapitalised(issue.SuggestedFix)}";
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
    ///     For each purpose in turn, a bold heading with its channel count and a line per channel with the change made
    ///     there. A purpose without a channel is left out.
    /// </summary>
    [Pure]
    public static string ByPurpose(Seq<FixReason> purposes, Seq<PlannedEdit> edits, TextStyle style)
    {
        var text = new StringBuilder();
        foreach (var purpose in purposes)
        {
            var mine = edits.Filter(edit => edit.Purposes.Contains(purpose));
            if (mine.IsEmpty)
                continue;

            var channels = mine.Map(edit => edit.Channel.Id).Distinct().Count;
            text.Append($"{style.Bold(purpose.Heading)} ({Count(channels, "channel")})\n\n");
            text.Append(Lines(mine, style)).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>
    ///     A line per place a change is made, "- #general: Muted: deny **Send Messages**", each category followed by its
    ///     synced channels: those with the same change on one line, any other on a line of its own.
    /// </summary>
    [Pure]
    public static string Lines(Seq<PlannedEdit> edits, TextStyle style) =>
        string.Concat(
            edits.GroupBy(edit => edit.FixedAt).Select(group => GroupLines(toSeq(group), style))
        );

    [Pure]
    private static string GroupLines(Seq<PlannedEdit> group, TextStyle style)
    {
        var channels = toSeq(
            group
                .GroupBy(edit => edit.Channel.Id)
                .Select(edits => (edits.First().Channel, Change: Changes(toSeq(edits), style)))
        );
        var fixedAt = group.Head.Map(edit => edit.FixedAt);
        return channels
            .Find(channel => fixedAt == Some(channel.Channel.Id))
            .Match(
                head =>
                    $"- {Named(head.Channel, style)}: {head.Change}\n"
                    + Synced(
                        channels.Filter(channel => channel.Channel.Id != head.Channel.Id),
                        head.Change,
                        style
                    ),
                () =>
                    string.Concat(
                        channels.Map(channel =>
                            $"- {Named(channel.Channel, style)}: {channel.Change}\n"
                        )
                    )
            );
    }

    /// <summary>The synced channels under their category's line: "Synced, same change: #a, #b", then the others.</summary>
    [Pure]
    private static string Synced(
        Seq<(ChannelSnapshot Channel, string Change)> synced,
        string change,
        TextStyle style
    )
    {
        var same = synced.Filter(channel => channel.Change == change);
        var other = synced.Filter(channel => channel.Change != change);
        return (
                same.IsEmpty
                    ? string.Empty
                    : $"  - Synced, same change: {string.Join(", ", same.Map(channel => Named(channel.Channel, style)))}\n"
            )
            + string.Concat(
                other.Map(channel => $"  - {Named(channel.Channel, style)}: {channel.Change}\n")
            );
    }

    /// <summary>The changes to one channel's overwrites, one per target: "Muted: deny **Send Messages**; Grimoire (me): allow …".</summary>
    [Pure]
    public static string Changes(Seq<PlannedEdit> edits, TextStyle style) =>
        string.Join("; ", edits.Map(edit => Change(edit.Target, edit.Allowed, edit.Denied, style)));

    /// <summary>
    ///     "Muted: deny **Send Messages** and **Add Reactions**", "Grimoire (me): allow **View Channel**"; "no new
    ///     permissions" when the edit adds none.
    /// </summary>
    [Pure]
    public static string Change(
        OverwriteTarget target,
        DiscordPermissions allowed,
        DiscordPermissions denied,
        TextStyle style
    )
    {
        var bits = Seq(Bits("allow", allowed, style), Bits("deny", denied, style)).Somes();
        return $"{Target(target, style)}: "
            + (bits.IsEmpty ? "no new permissions" : string.Join("; ", bits));
    }

    /// <summary>A role by its name, a member as the style names them.</summary>
    [Pure]
    public static string Target(OverwriteTarget target, TextStyle style) =>
        target switch
        {
            OverwriteTarget.Role(var role) => style.RoleById(role),
            OverwriteTarget.Member(var member) => style.Member(member),
        };

    [Pure]
    private static Option<string> Bits(string verb, DiscordPermissions bits, TextStyle style)
    {
        var permissions = PermissionNames.In(bits);
        return permissions.IsEmpty ? None : Some($"{verb} {Remedies.Names(permissions, style)}");
    }

    /// <summary>The channel as the report names it, a category marked as one.</summary>
    [Pure]
    public static string Named(ChannelSnapshot channel, TextStyle style) =>
        style.Channel(channel.Id)
        + (channel.Type is DiscordChannelType.Category ? " (category)" : string.Empty);

    /// <summary>The reply's closing sentence when problems are left to people.</summary>
    public const string SeeReport = "See attached report for required manual fixes.";

    /// <summary>"1 channel", "12 channels".</summary>
    [Pure]
    public static string Count(int count, string noun) =>
        count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    /// <summary>A section's heading in the attached Markdown file.</summary>
    [Pure]
    public static string Heading(string title) => $"### {title}\n\n";
}
