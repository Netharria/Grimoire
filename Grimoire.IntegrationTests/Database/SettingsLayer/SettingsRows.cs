// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Data;
using Grimoire.Functional.Settings;
using Grimoire.IntegrationTests.Database.Dapper;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;

namespace Grimoire.IntegrationTests.Database.SettingsLayer;

/// <summary>Settings documents read and stored past the settings cache.</summary>
internal static class SettingsRows
{
    /// <summary>The latest version of a guild's document, or none.</summary>
    public static Sql Latest(GuildId guild, SettingsDocument document) =>
        Sql.Read(
            "Test.Settings.Latest",
            """
            SELECT "Version", "Value"::text AS "Value", "SetBy", "SetAt"
            FROM "Settings"."GuildSettings"
            WHERE "GuildId" = @Guild AND "Document" = @Document
            ORDER BY "Version" DESC
            LIMIT 1
            """,
            new { Guild = guild, Document = document.ToString() }
        );

    /// <summary>Every stored version of a guild's document, oldest first.</summary>
    public static Sql Versions(GuildId guild, SettingsDocument document) =>
        Sql.Read(
            "Test.Settings.Versions",
            """
            SELECT "Version", "Value"::text AS "Value", "SetBy", "SetAt"
            FROM "Settings"."GuildSettings"
            WHERE "GuildId" = @Guild AND "Document" = @Document
            ORDER BY "Version"
            """,
            new { Guild = guild, Document = document.ToString() }
        );

    /// <summary>How many document versions a guild has, of any kind.</summary>
    public static Sql GuildDocumentCount(GuildId guild) =>
        Sql.Read(
            "Test.Settings.GuildDocumentCount",
            """SELECT count(*) FROM "Settings"."GuildSettings" WHERE "GuildId" = @Guild""",
            new { Guild = guild }
        );

    /// <summary>Stores <paramref name="json" /> as a version of a guild's document, as given, past the parse.</summary>
    public static Sql AddRawVersion(
        GuildId guild,
        SettingsDocument document,
        int version,
        string json
    ) =>
        Sql.Write(
            "Test.Settings.AddRaw",
            """
            INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
            VALUES (@Guild, @Document, @Version, CAST(@Json AS jsonb), 0, now())
            """,
            new
            {
                Guild = guild,
                Document = document.ToString(),
                Version = version,
                Json = json,
            }
        );

    /// <summary><paramref name="json" /> as Postgres stores it in a <c>jsonb</c> column, read back as text.</summary>
    public static Sql AsStored(string json) =>
        Sql.Read(
            "Test.Settings.AsStored",
            """SELECT CAST(CAST(@Json AS jsonb) AS text)""",
            new { Json = json }
        );

    /// <summary>How many versions of a guild's document are stored.</summary>
    public static Sql VersionCount(GuildId guild, SettingsDocument document) =>
        Sql.Read(
            "Test.Settings.VersionCount",
            """SELECT count(*) FROM "Settings"."GuildSettings" WHERE "GuildId" = @Guild AND "Document" = @Document""",
            new { Guild = guild, Document = document.ToString() }
        );

    /// <summary>The latest version of a guild's document, or none.</summary>
    public static Task<Option<StoredDocument>> LatestDocument(
        DatabaseTestEnv rows,
        GuildId guild,
        SettingsDocument document
    ) => rows.Optional<StoredDocument>(Latest(guild, document));

    /// <summary>The latest version of a guild's document, parsed, or Empty when it has none.</summary>
    public static async Task<T> LatestParsed<T>(DatabaseTestEnv rows, GuildId guild)
        where T : class, ISettingsDocument<T> =>
        (await LatestDocument(rows, guild, T.Kind)).Match(row => row.Parse<T>(), () => T.Empty);

    /// <summary>
    ///     Stores <paramref name="document" /> as the next version of the guild's document with the production
    ///     statement, as a direct database edit would, past the settings cache.
    /// </summary>
    public static async Task AddNextVersion<T>(
        DatabaseTestEnv rows,
        GuildId guild,
        T document,
        ModeratorId? by = null,
        DateTimeOffset? at = null
    )
        where T : class, ISettingsDocument<T>
    {
        var latest = await LatestDocument(rows, guild, T.Kind);
        (
            await rows.Execute(
                SettingsSql.InsertNextVersion(
                    guild,
                    T.Kind,
                    latest.Match(row => row.Version, () => 0),
                    document,
                    by ?? new ModeratorId(0),
                    at ?? DateTimeOffset.UtcNow
                )
            )
        ).ShouldBe(1);
    }

    /// <summary>One stored version of a guild's settings document.</summary>
    public sealed record StoredDocument(
        int Version,
        string Value,
        ModeratorId SetBy,
        DateTimeOffset SetAt
    )
    {
        public T Parse<T>()
            where T : class, ISettingsDocument<T> => SettingsJson.Parse<T>(this.Value);
    }
}
