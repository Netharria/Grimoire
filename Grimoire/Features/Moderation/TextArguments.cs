// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Features.Moderation;

/// <summary>Reads words from a text command's raw arguments. Pure.</summary>
public static class TextArguments
{
    /// <summary>
    ///     Whether a length starting at <paramref name="word" /> takes the next word too: a bare number followed by a
    ///     unit.
    /// </summary>
    [Pure]
    public static bool TakesUnit(string word, Option<string> next) =>
        word.Length > 0
        && word.All(char.IsAsciiDigit)
        && next.Exists(unit => ModerationDuration.UnitOf(unit).IsSome);

    /// <summary>The word starting at <paramref name="nextIndex" />, without moving to it. None at the end.</summary>
    [Pure]
    public static Option<string> NextWord(string raw, int nextIndex)
    {
        if (nextIndex >= raw.Length)
            return None;
        var rest = raw[nextIndex..].TrimStart();
        var end = rest.IndexOfAny([' ', '\n', '\t']);
        var next = end < 0 ? rest : rest[..end];
        return next.Length == 0 ? None : Some(next);
    }

    /// <summary>The raw text from <paramref name="index" /> to the end, as typed, without its leading spaces.</summary>
    [Pure]
    public static string RestFrom(string raw, int index) =>
        raw[Math.Clamp(index, 0, raw.Length)..].TrimStart();
}
