// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Utilities;

/// <summary>Text cut to a length. Pure.</summary>
public static class TextCut
{
    /// <summary>The text cut to <paramref name="maxLength" /> with "…", never between a surrogate pair.</summary>
    [Pure]
    public static string To(string input, int maxLength)
    {
        if (input.Length <= maxLength)
            return input;

        const string ellipsis = "…";
        var cut = input[..(maxLength - ellipsis.Length)];
        if (cut.Length > 0 && char.IsHighSurrogate(cut[^1]))
            cut = cut[..^1];
        return string.Concat(cut, ellipsis);
    }
}
