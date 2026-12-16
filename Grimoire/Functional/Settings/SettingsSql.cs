// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Data.Dapper;
using Grimoire.Functional.Data;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;

namespace Grimoire.Functional.Settings;

/// <summary>
///     The settings statements. Pure: each builds a <see cref="Sql" /> value. All three use the
///     primary key ("GuildId", "Document", "Version").
/// </summary>
public static class SettingsSql
{
    public const string LatestDocumentName = "Settings.LatestDocument";
    public const string InsertNextVersionName = "Settings.InsertNextVersion";
    public const string HistoryName = "Settings.History";

    /// <summary>Every settings document type: every <c>ISettingsDocument</c> in Grimoire.Settings.</summary>
    internal static readonly Type[] _documentTypes =
    [
        typeof(ModuleStates), typeof(GeneralConfig), typeof(LevelingConfig), typeof(MessageLogConfig),
        typeof(ModerationConfig), typeof(UserLogConfig), typeof(LevelRewards), typeof(XpExclusions),
        typeof(MessageLogOverrides), typeof(SpamFilterOverrides), typeof(DiagnosticsIgnoreList)
    ];

    /// <summary>The latest version of one document, or no row.</summary>
    public static Sql LatestDocument(GuildId guild, SettingsDocument document) =>
        Sql.Read(LatestDocumentName, """
                                     SELECT "Version", "Value"
                                     FROM "Settings"."GuildSettings"
                                     WHERE "GuildId" = @Guild AND "Document" = @Document
                                     ORDER BY "Version" DESC
                                     LIMIT 1
                                     """, new { Guild = guild, Document = document.ToString() });

    /// <summary>
    ///     Inserts version <paramref name="expected" /> + 1, only if <paramref name="expected" /> is still the
    ///     latest. One row: stored. None: another write got there first, by the version check or, for two inserts
    ///     that both passed it, the primary key.
    /// </summary>
    public static Sql InsertNextVersion<T>(GuildId guild, SettingsDocument document, int expected, T value,
        ModeratorId setBy, DateTimeOffset setAt) =>
        Sql.Write(InsertNextVersionName, """
                                         INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
                                         SELECT @Guild, @Document, @Expected + 1, @Value, @SetBy, @SetAt
                                         WHERE COALESCE((SELECT max("Version") FROM "Settings"."GuildSettings"
                                                         WHERE "GuildId" = @Guild AND "Document" = @Document), 0) = @Expected
                                         ON CONFLICT DO NOTHING
                                         """,
            new
            {
                Guild = guild,
                Document = document.ToString(),
                Expected = expected,
                Value = new Jsonb<T>(value),
                SetBy = setBy,
                SetAt = setAt
            });

    /// <summary>The newest <paramref name="limit" /> versions, newest first. The window count is the total.</summary>
    public static Sql History(GuildId guild, SettingsDocument document, int limit) =>
        Sql.Read(HistoryName, """
                              SELECT "Version", "Value", "SetBy", "SetAt", count(*) OVER () AS "Total"
                              FROM "Settings"."GuildSettings"
                              WHERE "GuildId" = @Guild AND "Document" = @Document
                              ORDER BY "Version" DESC
                              LIMIT @Limit
                              """, new { Guild = guild, Document = document.ToString(), Limit = limit });

    /// <summary>
    ///     The history and its total. No rows means no versions; otherwise every row carries the same total.
    /// </summary>
    public static SettingsHistory<T> ToHistory<T>(Seq<HistoryRow<T>> rows) =>
        new(rows.Map(row => row.ToVersion()), rows.Head.Map(row => (int)row.Total).IfNone(0));

    /// <summary>
    ///     Registers each document with Dapper's <c>jsonb</c> handler, with the one settings encoding
    ///     (<see cref="SettingsJson.Options" />).
    /// </summary>
    public static void RegisterDocuments()
    {
        var register = typeof(DapperTypeHandlers).GetMethod(nameof(DapperTypeHandlers.RegisterDocument))!;
        foreach (var type in _documentTypes)
            register.MakeGenericMethod(type).Invoke(null, [SettingsJson.Options]);
    }

    /// <summary>A row of <see cref="LatestDocument" />.</summary>
    public sealed record DocumentRow<T>(int Version, Jsonb<T> Value)
    {
        public StoredDocument<T> ToStored() => new(Version, Value.Value);
    }

    /// <summary>A row of <see cref="History" />. <c>SetBy</c> is read as the stored <c>bigint</c>.</summary>
    public sealed record HistoryRow<T>(int Version, Jsonb<T> Value, long SetBy, DateTimeOffset SetAt, long Total)
    {
        public SettingsVersion<T> ToVersion() =>
            new(Version, Value.Value, Provenance.FromDatabase(unchecked((ulong)SetBy), SetAt));
    }
}
