// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Rows;

using Grimoire.Functional.Data;
using Grimoire.Functional.Settings;
using Grimoire.IntegrationTests.Database.Dapper;
using LanguageExt;

namespace Grimoire.IntegrationTests.Database.SettingsLayer;

/// <summary>
///     Settings documents read and stored past the settings cache, and rows to seed straight into the Settings tables
///     for tests that set up a state the commands can't reach.
/// </summary>
internal static class SettingsRows
{
    public static ChannelLockRow ChannelLock(ModeratorId moderatorId, ModerationReason? reason, ChannelId channelId,
        GuildId guildId, DateTimeOffset setAt, PreviouslyAllowedPermissions previouslyAllowed,
        PreviouslyDeniedPermissions previouslyDenied, DateTimeOffset endTime)
        => new()
        {
            GuildId = guildId,
            ChannelId = channelId,
            Reason = reason,
            ModeratorId = moderatorId,
            SetAt = setAt,
            EndTime = endTime,
            PreviouslyAllowed = previouslyAllowed,
            PreviouslyDenied = previouslyDenied,
            State = nameof(ItemState.Active),
            ActivatedAt = setAt
        };

    public static ThreadLockRow ThreadLock(ModeratorId moderatorId, ModerationReason? reason, ChannelId channelId,
        GuildId guildId, DateTimeOffset setAt, DateTimeOffset endTime)
        => new()
        {
            GuildId = guildId,
            ChannelId = channelId,
            Reason = reason,
            ModeratorId = moderatorId,
            SetAt = setAt,
            EndTime = endTime,
            State = nameof(ItemState.Active),
            ActivatedAt = setAt
        };

    public static MuteRow Mute(UserId userId, GuildId guildId, ModeratorId moderatorId, SinId sinId,
        DateTimeOffset setAt, DateTimeOffset endTime, RoleId? muteRoleId = null)
        => new()
        {
            GuildId = guildId,
            UserId = userId,
            SinId = sinId,
            MuteRoleId = muteRoleId,
            ModeratorId = moderatorId,
            SetAt = setAt,
            EndTime = endTime,
            State = nameof(ItemState.Active),
            ActivatedAt = setAt
        };

    /// <summary>A mute a moderator ended at <paramref name="removedAt" />.</summary>
    public static MuteRow RemovedMute(UserId userId, GuildId guildId, ModeratorId moderatorId, SinId sinId,
        DateTimeOffset setAt, DateTimeOffset removedAt)
        => new()
        {
            GuildId = guildId,
            UserId = userId,
            SinId = sinId,
            ModeratorId = moderatorId,
            SetAt = setAt,
            EndTime = setAt.AddDays(1),
            State = nameof(ItemState.Removed),
            ActivatedAt = setAt,
            EndedAt = removedAt,
            RemovedBy = moderatorId
        };

    /// <summary>One stored version of a guild's settings document.</summary>
    public sealed record StoredDocument(int Version, string Value, ModeratorId SetBy, DateTimeOffset SetAt)
    {
        public T Parse<T>() where T : class, ISettingsDocument<T> => SettingsJson.Parse<T>(Value);
    }

    /// <summary>The latest version of a guild's document, or none.</summary>
    public static Sql Latest(GuildId guild, SettingsDocument document) =>
        Sql.Read("Test.Settings.Latest",
            """
            SELECT "Version", "Value"::text AS "Value", "SetBy", "SetAt"
            FROM "Settings"."GuildSettings"
            WHERE "GuildId" = @Guild AND "Document" = @Document
            ORDER BY "Version" DESC
            LIMIT 1
            """,
            new { Guild = guild, Document = document.ToString() });

    /// <summary>Every stored version of a guild's document, oldest first.</summary>
    public static Sql Versions(GuildId guild, SettingsDocument document) =>
        Sql.Read("Test.Settings.Versions",
            """
            SELECT "Version", "Value"::text AS "Value", "SetBy", "SetAt"
            FROM "Settings"."GuildSettings"
            WHERE "GuildId" = @Guild AND "Document" = @Document
            ORDER BY "Version"
            """,
            new { Guild = guild, Document = document.ToString() });

    /// <summary>How many document versions a guild has, of any kind.</summary>
    public static Sql GuildDocumentCount(GuildId guild) =>
        Sql.Read("Test.Settings.GuildDocumentCount",
            """SELECT count(*) FROM "Settings"."GuildSettings" WHERE "GuildId" = @Guild""", new { Guild = guild });

    /// <summary><paramref name="json" /> as Postgres stores it in a <c>jsonb</c> column, read back as text.</summary>
    public static Sql AsStored(string json) =>
        Sql.Read("Test.Settings.AsStored", """SELECT CAST(CAST(@Json AS jsonb) AS text)""", new { Json = json });

    /// <summary>How many versions of a guild's document are stored.</summary>
    public static Sql VersionCount(GuildId guild, SettingsDocument document) =>
        Sql.Read("Test.Settings.VersionCount",
            """SELECT count(*) FROM "Settings"."GuildSettings" WHERE "GuildId" = @Guild AND "Document" = @Document""",
            new { Guild = guild, Document = document.ToString() });

    /// <summary>The latest version of a guild's document, or none.</summary>
    public static Task<Option<StoredDocument>> LatestDocument(DatabaseTestEnv rows, GuildId guild,
        SettingsDocument document)
        => rows.Optional<StoredDocument>(Latest(guild, document));

    /// <summary>The latest version of a guild's document, parsed, or Empty when it has none.</summary>
    public static async Task<T> LatestParsed<T>(DatabaseTestEnv rows, GuildId guild)
        where T : class, ISettingsDocument<T>
        => (await LatestDocument(rows, guild, T.Kind)).Match(row => row.Parse<T>(), () => T.Empty);

    /// <summary>
    ///     Stores <paramref name="document" /> as the next version of the guild's document with the production
    ///     statement, as a direct database edit would, past the settings cache.
    /// </summary>
    public static async Task AddNextVersion<T>(DatabaseTestEnv rows, GuildId guild, T document,
        ModeratorId? by = null, DateTimeOffset? at = null) where T : class, ISettingsDocument<T>
    {
        var latest = await LatestDocument(rows, guild, T.Kind);
        (await rows.Execute(SettingsSql.InsertNextVersion(guild, T.Kind,
            latest.Match(row => row.Version, () => 0), document, by ?? new ModeratorId(0),
            at ?? DateTimeOffset.UtcNow))).ShouldBe(1);
    }

    /// <summary>A version of a guild's settings document, as a write would store it.</summary>
    public static GuildSettingRow Document<T>(GuildId guildId, T document, int version = 1,
        ModeratorId? setBy = null, DateTimeOffset? setAt = null) where T : class, ISettingsDocument<T>
        => new()
        {
            GuildId = guildId,
            Document = T.Kind,
            Version = version,
            Value = SettingsJson.Serialize(document),
            SetBy = setBy ?? new ModeratorId(0),
            SetAt = setAt ?? DateTimeOffset.UtcNow
        };

    /// <summary>
    ///     Stores <paramref name="document" /> as the next version of the guild's document, as a direct database edit
    ///     would, without the settings module or its cache.
    /// </summary>
    public static async Task AddNextVersion<T>(SettingsDbContext dbContext, GuildId guildId, T document,
        CancellationToken cancellationToken) where T : class, ISettingsDocument<T>
    {
        var latest = await LatestDocument(dbContext, guildId, T.Kind, cancellationToken);
        dbContext.GuildSettings.Add(Document(guildId, document, (latest?.Version ?? 0) + 1));
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The latest version of a guild's document, parsed, or Empty when it has none.</summary>
    public static async Task<T> LatestParsed<T>(SettingsDbContext dbContext, GuildId guildId,
        CancellationToken cancellationToken) where T : class, ISettingsDocument<T>
        => await LatestDocument(dbContext, guildId, T.Kind, cancellationToken) is { } row
            ? SettingsJson.Parse<T>(row.Value)
            : T.Empty;

    /// <summary>The latest version of a guild's document, or null when it has none.</summary>
    public static async Task<GuildSettingRow?> LatestDocument(SettingsDbContext dbContext, GuildId guildId,
        SettingsDocument document, CancellationToken cancellationToken)
        => await dbContext.GuildSettings.AsNoTracking()
            .Where(row => row.GuildId == guildId && row.Document == document)
            .OrderByDescending(row => row.Version)
            .FirstOrDefaultAsync(cancellationToken);
}
