// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Data.Dapper;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Data;
using LanguageExt;

namespace Grimoire.Features.Shared.SettingsCleanup;

/// <summary>The settings scan's statements. Pure: each builds a <see cref="Sql" /> value.</summary>
public static class SettingsScanSql
{
    public const string DueName = "SettingsScans.Due";
    public const string RecordName = "SettingsScans.Record";

    /// <summary>
    ///     The joined guilds never scanned, or last scanned before <paramref name="before" />: never scanned first, then
    ///     the longest ago, at most <paramref name="limit" />.
    /// </summary>
    public static Sql Due(Seq<GuildId> joined, DateTimeOffset before, int limit) =>
        Sql.Read(DueName, """
                          SELECT joined."GuildId"
                          FROM unnest(@Joined::bigint[]) AS joined("GuildId")
                          LEFT JOIN "Settings"."SettingsScans" AS scans ON scans."GuildId" = joined."GuildId"
                          WHERE scans."ScannedAt" IS NULL OR scans."ScannedAt" < @Before
                          ORDER BY scans."ScannedAt" NULLS FIRST, joined."GuildId"
                          LIMIT @Limit
                          """, new { Joined = DatabaseColumns.Ids(joined), Before = before, Limit = limit });

    /// <summary>The guild was scanned at <paramref name="at" />, to the microsecond.</summary>
    public static Sql Record(GuildId guild, DateTimeOffset at) =>
        Sql.Write(RecordName, """
                              INSERT INTO "Settings"."SettingsScans" ("GuildId", "ScannedAt")
                              VALUES (@Guild, @At)
                              ON CONFLICT ("GuildId") DO UPDATE SET "ScannedAt" = EXCLUDED."ScannedAt"
                              """, new { Guild = guild, At = GuildIssueSql.ToMicroseconds(at) });

    /// <summary>A due guild, as <see cref="Due" /> reads it.</summary>
    public sealed record DueGuild(long GuildId)
    {
        public GuildId Id => new(unchecked((ulong)GuildId));
    }
}
