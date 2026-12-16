// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Data;

namespace Grimoire.Features.Shared.UserInfo;

/// <summary>/UserInfo's own statements. Its sins come from <c>SinSql.ForUser</c>.</summary>
public static class UserInfoSql
{
    public const string UsernamesName = "UserInfo.Usernames";
    public const string DisplayNamesName = "UserInfo.DisplayNames";
    public const string TotalXpName = "UserInfo.TotalXp";

    /// <summary>The user's newest usernames, newest first.</summary>
    public static Sql Usernames(UserId user, int limit) =>
        Sql.Read(UsernamesName, """
                                SELECT "Username" FROM "UsernameHistory"
                                WHERE "UserId" = @User
                                ORDER BY "Timestamp" DESC
                                LIMIT @Limit
                                """, new { User = user, Limit = limit });

    /// <summary>The member's newest display names in this guild, newest first, without rows that hold none.</summary>
    public static Sql DisplayNames(GuildId guild, UserId user, int limit) =>
        Sql.Read(DisplayNamesName, """
                                   SELECT "DisplayName" FROM "ServerDisplayNameHistory"
                                   WHERE "UserId" = @User AND "GuildId" = @Guild AND "DisplayName" IS NOT NULL
                                   ORDER BY "Timestamp" DESC
                                   LIMIT @Limit
                                   """, new { User = user, Guild = guild, Limit = limit });

    /// <summary>The member's XP in this guild; 0 with none.</summary>
    public static Sql TotalXp(GuildId guild, UserId user) =>
        Sql.Read(TotalXpName, """
                              SELECT coalesce(sum("Xp"), 0)::bigint FROM "XpHistory"
                              WHERE "UserId" = @User AND "GuildId" = @Guild
                              """, new { User = user, Guild = guild });
}
