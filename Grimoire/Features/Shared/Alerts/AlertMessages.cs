// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text;
using Grimoire.Functional.Capabilities;
using LanguageExt;

namespace Grimoire.Features.Shared.Alerts;

/// <summary>The urgent post's text and the daily warning report. Pure.</summary>
public static class AlertMessages
{
    /// <summary>Discord's limit for a message's text.</summary>
    public const int MessageLimit = 2000;

    /// <summary>How many warnings the report's embed lists at most.</summary>
    public const int MaxEntries = 15;

    private const int MaxSampleLength = 150;

    /// <summary>Discord's limit for an embed description.</summary>
    private const int MaxDescriptionLength = 4096;

    /// <summary>Room kept for the "…and N more" line.</summary>
    private const int MoreLineLength = 64;

    /// <summary>
    ///     "[View trace](&lt;url&gt;)" for an alert that carries a trace id, when a trace link is set. A random error id
    ///     (raised outside any span) gets no link.
    /// </summary>
    [Pure]
    public static Option<string> TraceLink(Alert alert, Option<string> traceUrl) =>
        from traceId in alert.TraceId.Filter(id => id.Length == 32)
        from template in traceUrl.Filter(url => url.Contains("{traceId}", StringComparison.Ordinal))
        select $"[View trace](<{template.Replace("{traceId}", traceId, StringComparison.Ordinal)}>)";

    /// <summary>A repeat count's words: "repeated 1 more time", "repeated 3 more times".</summary>
    [Pure]
    public static string Repeated(int repeats) =>
        $"repeated {repeats} more {(repeats == 1 ? "time" : "times")}";

    /// <summary>
    ///     The urgent post: a header, the message, the trace link and the exception in a code block. Over 2,000
    ///     characters, the exception's text is cut first, then the message, each ending "…"; the code block is always
    ///     closed.
    /// </summary>
    [Pure]
    public static string Urgent(Alert alert, int repeats, Option<string> traceUrl)
    {
        var head = Header(alert, repeats) + "\n";
        var link = TraceLink(alert, traceUrl).Map(text => "\n" + text).IfNone("");
        var exception = alert.Exception.Map(ExceptionText);

        var fixedLength = head.Length + link.Length;
        var exceptionRoom = MessageLimit - fixedLength - alert.Message.Length - 1;
        var fitted = exception.Bind(text => FitBlock(text, exceptionRoom));
        var block = fitted.Map(text => "\n" + Block(text)).IfNone("");
        var message = Cut(alert.Message, MessageLimit - fixedLength - block.Length);

        return head + message + link + block;
    }

    [Pure]
    private static string Block(string text) => MarkdownText.Fence(text).TrimEnd('\n');

    /// <summary>
    ///     The report as a message: the embed, and when it couldn't show every warning, a Markdown file with all of them
    ///     in full.
    /// </summary>
    [Pure]
    public static DiscordMessageBuilder Report(Seq<WarningOccurrence> occurrences, DateOnly date)
    {
        var ordered = Ordered(occurrences);
        var (embed, shown) = ReportEmbed(ordered, date);
        var message = new DiscordMessageBuilder().AddEmbed(embed);
        return shown < ordered.Count
            ? message.AddFile(
                $"warning-report-{date:yyyy-MM-dd}.md",
                new MemoryStream(Encoding.UTF8.GetBytes(FullReport(ordered, date)))
            )
            : message;
    }

    /// <summary>The report's embed, and how many warnings it shows.</summary>
    [Pure]
    public static (DiscordEmbedBuilder Embed, int Shown) ReportEmbed(
        Seq<WarningOccurrence> occurrences,
        DateOnly date
    )
    {
        var ordered = Ordered(occurrences);
        var description = new StringBuilder();

        var shown = 0;
        foreach (var entry in ordered.Take(MaxEntries).Select(Entry))
        {
            if (description.Length + entry.Length > MaxDescriptionLength - MoreLineLength)
                break;
            description.Append(entry);
            shown++;
        }

        if (ordered.Count > shown)
            description
                .Append("…and ")
                .Append(ordered.Count - shown)
                .Append(" more, in the attached file.");

        var total = ordered.Sum(occurrence => occurrence.Count.Value);
        return (
            new DiscordEmbedBuilder()
                .WithColor(GrimoireColor.Yellow)
                .WithTitle($"Daily warning report, {date:yyyy-MM-dd}")
                .WithDescription(description.ToString())
                .WithFooter(
                    $"{ordered.Count} {(ordered.Count == 1 ? "kind" : "kinds")} of warning, {total} in all"
                ),
            shown
        );
    }

    /// <summary>
    ///     Every warning, most frequent first, as Markdown: a heading with its count and type, its times and guilds as a
    ///     list, and its whole sample message in a code block, shown exactly as written.
    /// </summary>
    [Pure]
    public static string FullReport(Seq<WarningOccurrence> occurrences, DateOnly date)
    {
        var report = new StringBuilder($"# Daily warning report, {date:yyyy-MM-dd}\n\n");
        foreach (var occurrence in Ordered(occurrences))
        {
            report
                .Append("## ")
                .Append(occurrence.Count.Value)
                .Append("× ")
                .Append(Title(occurrence))
                .Append("\n\n")
                .Append("- First seen: ")
                .Append(occurrence.FirstSeen.ToString("u", CultureInfo.InvariantCulture))
                .Append('\n')
                .Append("- Last seen: ")
                .Append(occurrence.LastSeen.ToString("u", CultureInfo.InvariantCulture))
                .Append('\n');
            if (!occurrence.Guilds.IsEmpty)
                report.Append("- Guilds: ").AppendJoin(", ", occurrence.Guilds).Append('\n');
            report.Append('\n').Append(MarkdownText.Fence(occurrence.Sample)).Append('\n');
        }

        return report.ToString();
    }

    [Pure]
    private static string Header(Alert alert, int repeats)
    {
        var header = new StringBuilder("**[URGENT]** ").Append(alert.Type);
        alert.Discriminator.Iter(discriminator => header.Append(' ').Append(Code(discriminator)));
        alert.Guild.Iter(guild => header.Append(" (guild ").Append(guild).Append(')'));
        if (repeats > 0)
            header.Append(" — ").Append(Repeated(repeats)).Append(" since the last alert");
        return header.ToString();
    }

    /// <summary>The text cut to fit a code block in <paramref name="room" />; None when not even "…" fits.</summary>
    [Pure]
    private static Option<string> FitBlock(string text, int room)
    {
        if (Block(text).Length <= room)
            return text;

        var overhead = Block(string.Empty).Length;
        return room - overhead >= Ellipsis.Length ? Some(Cut(text, room - overhead)) : None;
    }

    /// <summary>The text, or its start and "…" in <paramref name="max" /> characters.</summary>
    [Pure]
    private static string Cut(string text, int max) =>
        text.Length <= max ? text
        : max < Ellipsis.Length ? string.Empty
        : text[..(max - Ellipsis.Length)] + Ellipsis;

    private const string Ellipsis = "…";

    [Pure]
    private static string ExceptionText(Exception exception)
    {
        var messages = new StringBuilder();
        for (var current = exception; current is not null; current = current.InnerException)
            messages.AppendLine(current.Message);

        var shortStackTrace = exception.StackTrace is null
            ? string.Empty
            : string.Join(
                '\n',
                exception
                    .StackTrace.Split('\n')
                    .Where(line =>
                        line.StartsWith("   at Grimoire", StringComparison.OrdinalIgnoreCase)
                    )
                    .Select(line =>
                        line[(line.IndexOf(" in ", StringComparison.OrdinalIgnoreCase) + 4)..]
                    )
                    .Select(line => '"' + line.Replace(":line", "\" line"))
            );

        return $"{messages}\n{shortStackTrace}";
    }

    [Pure]
    private static Seq<WarningOccurrence> Ordered(Seq<WarningOccurrence> occurrences) =>
        toSeq(occurrences.OrderByDescending(occurrence => occurrence.Count.Value));

    [Pure]
    private static string Entry(WarningOccurrence occurrence)
    {
        var entry = new StringBuilder();
        entry.Append("**").Append(occurrence.Count.Value).Append("×** ").Append(Title(occurrence));
        entry.Append("\nLast <t:").Append(occurrence.LastSeen.ToUnixTimeSeconds()).Append(":R>");
        if (!occurrence.Guilds.IsEmpty)
            entry
                .Append(" · ")
                .Append(occurrence.Guilds.Count)
                .Append(occurrence.Guilds.Count == 1 ? " guild" : " guilds");
        entry
            .Append("\n> ")
            .AppendLine(Cut(occurrence.Sample, MaxSampleLength).ReplaceLineEndings(" "));
        return entry.ToString();
    }

    /// <summary>"GuildIssue `audit-log.forbidden` (`System.Exception`)".</summary>
    [Pure]
    private static string Title(WarningOccurrence occurrence) =>
        occurrence.Type
        + occurrence.Discriminator.Map(discriminator => " " + Code(discriminator)).IfNone("")
        + occurrence.ExceptionType.Map(type => $" ({Code(type.Value)})").IfNone("");

    /// <summary>Inline code, with any backtick inside replaced by an apostrophe.</summary>
    [Pure]
    private static string Code(string text) => $"`{text.Replace('`', '\'')}`";
}
