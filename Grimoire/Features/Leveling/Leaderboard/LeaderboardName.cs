// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using LanguageExt;

namespace Grimoire.Features.Leveling.Leaderboard;

/// <summary>Which stored names a leaderboard line showed: the <c>grimoire.xp.leaderboard.name</c> tag.</summary>
public enum LeaderboardNameKind
{
    DisplayAndUsername,
    Display,
    Username,
    Deleted,
    Mention
}

/// <summary>
///     How a ranked member is named on the leaderboard: from their stored names, or by their mention when there are
///     none. Pure.
/// </summary>
public static class LeaderboardName
{
    public const string Deleted = "Deleted User";

    /// <summary>
    ///     "Display Name (username)"; one name when they're equal or only one is stored; "Deleted User" for a deleted
    ///     account; the mention with neither. Markdown in names is escaped.
    /// </summary>
    [Pure]
    public static (string Text, LeaderboardNameKind Kind) Of(Option<string> displayName, Option<string> username,
        UserId user)
    {
        var display = displayName.Filter(name => !string.IsNullOrWhiteSpace(name));
        var name = username.Filter(stored => !string.IsNullOrWhiteSpace(stored));

        if (name.Exists(stored => Username.Create(stored).IsDeletedAccount))
            return (Deleted, LeaderboardNameKind.Deleted);

        return (display.Case, name.Case) switch
        {
            (string shown, string stored) when string.Equals(shown, stored, StringComparison.Ordinal) =>
                (Formatter.Sanitize(stored), LeaderboardNameKind.DisplayAndUsername),
            (string shown, string stored) =>
                ($"{Formatter.Sanitize(shown)} ({Formatter.Sanitize(stored)})", LeaderboardNameKind.DisplayAndUsername),
            (string shown, _) => (Formatter.Sanitize(shown), LeaderboardNameKind.Display),
            (_, string stored) => (Formatter.Sanitize(stored), LeaderboardNameKind.Username),
            _ => (ModerationEmbeds.Mention(user), LeaderboardNameKind.Mention)
        };
    }
}
