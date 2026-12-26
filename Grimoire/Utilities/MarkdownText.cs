// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text;
using System.Text.RegularExpressions;

namespace Grimoire.Utilities;

/// <summary>Markdown for the files the bot uploads, which Discord renders. Pure.</summary>
public static partial class MarkdownText
{
    /// <summary>Text shown as typed: Markdown's special characters escaped, and line breaks kept as spaces.</summary>
    [Pure]
    public static string Escape(string text) =>
        Special().Replace(text.ReplaceLineEndings(" "), @"\$1");

    /// <summary>
    ///     Text in a code block, exactly as written. The fence is longer than any run of backticks inside, so the text
    ///     can't close it.
    /// </summary>
    [Pure]
    public static string Fence(string text)
    {
        var longest = Backticks().Matches(text).Select(run => run.Length).DefaultIfEmpty(0).Max();
        var fence = new string('`', Math.Max(3, longest + 1));
        return $"{fence}\n{text.TrimEnd('\n')}\n{fence}\n";
    }

    /// <summary>
    ///     Cells in a table <paramref name="columns" /> wide, filled row by row, with an empty header row, which
    ///     Markdown tables need. A cell's text should already be escaped.
    /// </summary>
    [Pure]
    public static string Table(IEnumerable<string> cells, int columns)
    {
        var text = new StringBuilder("|")
            .Append(string.Concat(Enumerable.Repeat("   |", columns)))
            .Append('\n')
            .Append('|')
            .Append(string.Concat(Enumerable.Repeat("---|", columns)))
            .Append('\n');
        foreach (var row in cells.Chunk(columns))
            text.Append("| ")
                .AppendJoin(
                    " | ",
                    row.Concat(Enumerable.Repeat(string.Empty, columns - row.Length))
                )
                .Append(" |\n");
        return text.ToString();
    }

    [GeneratedRegex(@"([\\`*_~|<>#\[\]])", RegexOptions.CultureInvariant)]
    private static partial Regex Special();

    [GeneratedRegex("`+", RegexOptions.CultureInvariant)]
    private static partial Regex Backticks();
}
