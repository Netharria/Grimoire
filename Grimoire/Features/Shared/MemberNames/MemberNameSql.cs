// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Data.Dapper;
using Grimoire.Functional.Data;
using LanguageExt;

namespace Grimoire.Features.Shared.MemberNames;

/// <summary>
///     The SQL that reads a member's newest stored names for <see cref="MemberName.Of" />: two lateral joins, one per
///     history table, selected as <c>"DisplayName"</c> and <c>"Username"</c>.
/// </summary>
public static class MemberNameSql
{
    /// <summary>The two columns the joins add, for a select list.</summary>
    public const string Columns = """names_display."DisplayName", names_user."Username" """;

    /// <summary>
    ///     The newest display name of <paramref name="user" /> in <paramref name="guild" />, and their newest username,
    ///     where both are column expressions of the query the joins are added to.
    /// </summary>
    public static string Joins(string user, string guild) => $"""
        LEFT JOIN LATERAL (SELECT h."DisplayName" FROM "ServerDisplayNameHistory" h
                           WHERE h."UserId" = {user} AND h."GuildId" = {guild}
                           ORDER BY h."Timestamp" DESC LIMIT 1) names_display ON true
        LEFT JOIN LATERAL (SELECT h."Username" FROM "UsernameHistory" h
                           WHERE h."UserId" = {user}
                           ORDER BY h."Timestamp" DESC LIMIT 1) names_user ON true
        """;

    public const string OfName = "MemberNames.Of";

    /// <summary>Each of <paramref name="users" /> with their newest display name in the guild and newest username.</summary>
    public static Sql Of(GuildId guild, Seq<UserId> users) =>
        Sql.Read(
            OfName,
            $"""
            SELECT u.id AS "User", {Columns}
            FROM unnest(@Users) AS u(id)
            {Joins("u.id", "@Guild")}
            """,
            new { Guild = guild, Users = DatabaseColumns.Ids(users) }
        );

    /// <summary>One row of <see cref="Of" />.</summary>
    public sealed record Named(UserId User, string? DisplayName, string? Username);
}
