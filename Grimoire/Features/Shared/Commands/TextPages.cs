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
}
