// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Capabilities;
using LanguageExt;

namespace Grimoire.Functional.Boundary;

/// <summary>What <see cref="CommandEvents" /> decides and writes about a command, over plain values. Pure.</summary>
public static class CommandEventRules
{
    /// <summary>
    ///     Whether a command that took <paramref name="durationMs" /> in total is slow: past
    ///     <paramref name="limitMs" />.
    /// </summary>
    [Pure]
    public static bool IsSlow(long durationMs, long limitMs) => durationMs > limitMs;

    /// <summary>A slow command's warning alert.</summary>
    [Pure]
    public static Alert SlowAlert(string command, long durationMs, Option<GuildId> guild) =>
        new()
        {
            Severity = AlertSeverity.Warning,
            Type = AlertType.SlowCommand,
            Discriminator = command,
            Message = $"{command} took {durationMs}ms",
            Guild = guild,
        };

    /// <summary>
    ///     Milliseconds from Discord's creation time to <paramref name="now" />, gateway delay included; -1 when the
    ///     creation time is unknown.
    /// </summary>
    [Pure]
    public static long ElapsedMs(DateTimeOffset? createdAt, DateTimeOffset now) =>
        createdAt is { } value ? (long)(now - value).TotalMilliseconds : -1;

    /// <summary>The duration to record for a command, or None when its elapsed time is unknown (negative).</summary>
    [Pure]
    public static Option<TimeSpan> Duration(long elapsedMs) =>
        elapsedMs >= 0 ? TimeSpan.FromMilliseconds(elapsedMs) : None;

    /// <summary>The <c>kind</c> tag of a command's duration: <c>slash</c> or <c>text</c>.</summary>
    [Pure]
    public static string Kind(bool slash) => slash ? "slash" : "text";

    /// <summary>The arguments for a log line: <c> name 'value'</c> for each, or empty when there are none.</summary>
    [Pure]
    public static string ArgumentLine(IEnumerable<(string Name, object? Value)> arguments) =>
        arguments
            .Aggregate(new StringBuilder(), (line, argument) =>
                line.Append(' ')
                    .Append(argument.Name)
                    .Append(" '")
                    .Append(argument.Value)
                    .Append('\'')
            )
            .ToString();

    /// <summary>The reply to a command the bot lacked permissions for.</summary>
    [Pure]
    public static string MissingPermissionText(string summary, string fix) =>
        $"{summary}\n**Suggested fix:** {fix}";

    /// <summary>The reply to a command whose checks failed: each distinct reason on its own line.</summary>
    [Pure]
    public static string ChecksFailedText(IEnumerable<string> reasons) =>
        string.Join('\n', reasons.Distinct());

    /// <summary>The reply to a command that threw, quoting the error id the log carries.</summary>
    [Pure]
    public static string ErrorText(string command, string errorId) =>
        $"Encountered exception while executing {command} [ID {errorId}]";
}
