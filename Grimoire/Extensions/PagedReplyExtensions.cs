// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text;

namespace Grimoire.Extensions;

public static class PagedReplyExtensions
{
    /// <summary>Discord's limit for an embed description.</summary>
    internal const int MaxPageLength = 4096;

    /// <summary>
    ///     Packs lines into pages of at most <paramref name="maxLength" /> characters, breaking only between lines. A
    ///     line too long for any page, such as a 4,096-character reward message with its prefix, is split across pages.
    /// </summary>
    internal static IReadOnlyList<string> Paginate(IEnumerable<string> lines, int maxLength = MaxPageLength)
    {
        List<string> pages = [];
        var page = new StringBuilder();
        foreach (var line in lines.SelectMany(line =>
                     line.Length <= maxLength ? [line] : line.Chunk(maxLength).Select(chunk => new string(chunk))))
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
        return pages;
    }
}
