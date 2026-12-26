// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Features.Shared.MemberNames;

/// <summary>
///     How a member is named in a ranked list: from their stored names, or by their mention when there are none. Pure.
/// </summary>
public static class MemberName
{
    public const string Deleted = "Deleted User";

    /// <summary>
    ///     "Display Name (username)"; one name when they're equal or only one is stored; "Deleted User" for a deleted
    ///     account; the mention with neither. Markdown in names is escaped.
    /// </summary>
    [Pure]
    public static (string Text, MemberNameKind Kind) Of(
        Option<string> displayName,
        Option<string> username,
        UserId user
    )
    {
        var display = displayName.Filter(name => !string.IsNullOrWhiteSpace(name));
        var name = username.Filter(stored => !string.IsNullOrWhiteSpace(stored));

        if (name.Exists(Username.IsDeleted))
            return (Deleted, MemberNameKind.Deleted);

        return (display.Case, name.Case) switch
        {
            (string shown, string stored)
                when string.Equals(shown, stored, StringComparison.Ordinal) => (
                Formatter.Sanitize(stored),
                MemberNameKind.DisplayAndUsername
            ),
            (string shown, string stored) => (
                $"{Formatter.Sanitize(shown)} ({Formatter.Sanitize(stored)})",
                MemberNameKind.DisplayAndUsername
            ),
            (string shown, _) => (Formatter.Sanitize(shown), MemberNameKind.Display),
            (_, string stored) => (Formatter.Sanitize(stored), MemberNameKind.Username),
            _ => (MentionText.Of(user), MemberNameKind.Mention),
        };
    }
}

/// <summary>Which stored names a line showed.</summary>
public static class MemberNameWithId
{
    /// <summary>
    ///     "Display Name (username, id)"; "Name (id)" when they're equal or only one is stored; "Deleted User (id)" for
    ///     a deleted account; None with neither. Markdown in names is escaped.
    /// </summary>
    [Pure]
    public static Option<string> Of(
        Option<string> displayName,
        Option<string> username,
        UserId user
    )
    {
        var display = displayName.Filter(name => !string.IsNullOrWhiteSpace(name));
        var name = username.Filter(stored => !string.IsNullOrWhiteSpace(stored));
        var id = user.Value;

        if (name.Exists(Username.IsDeleted))
            return $"{MemberName.Deleted} ({id})";

        return (display.Case, name.Case) switch
        {
            (string shown, string stored)
                when string.Equals(shown, stored, StringComparison.Ordinal) =>
                $"{MarkdownText.Escape(stored)} ({id})",
            (string shown, string stored) =>
                $"{MarkdownText.Escape(shown)} ({MarkdownText.Escape(stored)}, {id})",
            (string shown, _) => $"{MarkdownText.Escape(shown)} ({id})",
            (_, string stored) => $"{MarkdownText.Escape(stored)} ({id})",
            _ => None,
        };
    }
}

public enum MemberNameKind
{
    DisplayAndUsername,
    Display,
    Username,
    Deleted,
    Mention,
}
