// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text;
using LanguageExt;

namespace Grimoire.Features.Shared.Commands;

/// <summary>Lines packed into embed pages for a paged reply. Pure.</summary>
public static class TextPages
{
    /// <summary>A page holds at most this many characters; a line is never split.</summary>
    public const int PageLength = 2048;

    /// <summary>Lines packed into pages of at most <see cref="PageLength" /> characters, never splitting a line.</summary>
    [Pure]
    public static Seq<string> Of(Seq<string> lines)
    {
        var pages = new List<string>();
        var page = new StringBuilder(PageLength);
        foreach (var line in lines)
        {
            if (page.Length > 0 && page.Length + line.Length > PageLength)
            {
                pages.Add(page.ToString());
                page.Clear();
            }

            page.Append(line);
        }

        if (page.Length > 0)
            pages.Add(page.ToString());
        return toSeq(pages);
    }

    /// <summary>
    ///     Lines joined with newlines into pages of at most <paramref name="maxLength" /> characters, breaking only
    ///     between lines. A line too long for any page is split across pages.
    /// </summary>
    [Pure]
    public static Seq<string> Joined(Seq<string> lines, int maxLength)
    {
        var pages = new List<string>();
        var page = new StringBuilder();
        foreach (
            var line in lines.SelectMany(line =>
                line.Length <= maxLength
                    ? [line]
                    : line.Chunk(maxLength).Select(chunk => new string(chunk))
            )
        )
        {
            if (page.Length > 0 && page.Length + 1 + line.Length > maxLength)
            {
                pages.Add(page.ToString());
                page.Clear();
            }

            if (page.Length > 0)
                page.Append('\n');
            page.Append(line);
        }

        if (page.Length > 0)
            pages.Add(page.ToString());
        return toSeq(pages);
    }
}
