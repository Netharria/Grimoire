// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Features.Shared.GuildIssues;

/// <summary>The "Setup problem" post in the moderation log. Pure.</summary>
public static class GuildIssueEmbeds
{
    /// <summary>The post's footer, for every issue.</summary>
    public const string Footer =
        "Shown at most once a day for each problem. /Diagnostics Check lists every problem; /Diagnostics Fix fixes "
        + "what I can.";

    /// <summary>The problem, who fixes it, how often it happened since it was last shown, and the footer.</summary>
    [Pure]
    public static DiscordMessageBuilder Post(GuildIssue issue, int repeats, DateTimeOffset at) =>
        new DiscordMessageBuilder().AddEmbed(new DiscordEmbedBuilder()
            .WithAuthor("Setup problem")
            .WithColor(GrimoireColor.Yellow)
            .WithDescription($"{issue.Summary}\n{FixLine(issue)}{RepeatLine(repeats)}")
            .WithFooter(Footer)
            .WithTimestamp(at));

    /// <summary>"This happened 1 more time since it was last shown", or nothing for none.</summary>
    [Pure]
    public static string RepeatLine(int repeats) =>
        repeats > 0
            ? $"\nThis happened {repeats} more {(repeats == 1 ? "time" : "times")} since it was last shown."
            : string.Empty;

    /// <summary>
    ///     Who fixes it: <c>/Diagnostics Fix</c>, likely, with the hand fix kept; or the hand fix alone.
    /// </summary>
    [Pure]
    public static string FixLine(GuildIssue issue) => issue.Fix switch
    {
        IssueFix.DiagnosticsFix =>
            "**Fix:** run `/Diagnostics Fix`, which can likely do this for you. If it can't, it'll say what's left, "
            + $"or do it by hand: {Uncapitalised(issue.SuggestedFix)}",
        IssueFix.ByHand => $"**Fix (by hand):** {issue.SuggestedFix}",
        _ => throw new UnreachableException($"Unhandled issue fix {issue.Fix}.")
    };

    [Pure]
    private static string Uncapitalised(string text) =>
        text.Length > 1 && char.IsUpper(text[0]) && !char.IsUpper(text[1])
            ? char.ToLowerInvariant(text[0]) + text[1..]
            : text;
}
