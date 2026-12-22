// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Data.Dapper;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.MemberNames;
using Grimoire.Functional.Data;
using LanguageExt;

namespace Grimoire.Features.CustomCommands;

/// <summary>One server's command and member: the key of a usage row, apart from its time.</summary>
public readonly record struct UsageKey(GuildId Guild, CustomCommandName Name, UserId User);

public static class CustomCommandSql
{
    public const string CurrentName = "CustomCommands.Current";
    public const string SaveName = "CustomCommands.Save";
    public const string ForgetName = "CustomCommands.Forget";
    public const string VersionName = "CustomCommands.Version";
    public const string VersionPageName = "CustomCommands.VersionPage";
    public const string RecordUseName = "CustomCommands.RecordUse";
    public const string StatsName = "CustomCommands.Stats";
    public const string RankingName = "CustomCommands.Ranking";
    public const string OverallName = "CustomCommands.Overall";
    public const string CompactionCandidatesName = "CustomCommands.CompactionCandidates";
    public const string UseTotalsName = "CustomCommands.UseTotals";
    public const string FoldUsesName = "CustomCommands.FoldUses";

    private const string TextType = "Text";
    private const string EmbedType = "Embed";
    private const string AllowType = "Allow";
    private const string DenyType = "Deny";

    /// <summary>The newest version of each of the server's commands, with its allow and deny roles.</summary>
    public static Sql Current(GuildId guild) =>
        Sql.Read(CurrentName, """
                              SELECT DISTINCT ON (c."Name")
                                     c."Name", c."CommandType", c."Content", c."EmbedColor", c."ModeratorId",
                                     c."CreatedAt",
                                     coalesce(array_agg(r."RoleId") FILTER (WHERE r."RoleType" = @Allow), '{}') AS "Allow",
                                     coalesce(array_agg(r."RoleId") FILTER (WHERE r."RoleType" = @Deny), '{}') AS "Deny"
                              FROM "CustomCommands" c
                              LEFT JOIN "CustomCommandsRole" r
                                  ON r."Name" = c."Name" AND r."GuildId" = c."GuildId" AND r."CreatedAt" = c."CreatedAt"
                              WHERE c."GuildId" = @Guild
                              GROUP BY c."Name", c."GuildId", c."CreatedAt"
                              ORDER BY c."Name", c."CreatedAt" DESC
                              """, new { Guild = guild, Allow = AllowType, Deny = DenyType });

    /// <summary>One version of the command, the one saved at <paramref name="at" />, with its roles.</summary>
    public static Sql Version(GuildId guild, CustomCommandName name, DateTimeOffset at) =>
        Sql.Read(VersionName, """
                              SELECT c."Name", c."CommandType", c."Content", c."EmbedColor", c."ModeratorId",
                                     c."CreatedAt",
                                     coalesce(array_agg(r."RoleId") FILTER (WHERE r."RoleType" = @Allow), '{}') AS "Allow",
                                     coalesce(array_agg(r."RoleId") FILTER (WHERE r."RoleType" = @Deny), '{}') AS "Deny"
                              FROM "CustomCommands" c
                              LEFT JOIN "CustomCommandsRole" r
                                  ON r."Name" = c."Name" AND r."GuildId" = c."GuildId" AND r."CreatedAt" = c."CreatedAt"
                              WHERE c."GuildId" = @Guild AND c."Name" = @Name AND c."CreatedAt" = @At
                              GROUP BY c."Name", c."GuildId", c."CreatedAt"
                              LIMIT 1
                              """, new
        {
            Guild = guild,
            Name = name,
            At = at,
            Allow = AllowType,
            Deny = DenyType
        });

    /// <summary>
    ///     Up to <paramref name="count" /> versions of the command, newest first, numbered from 1, the oldest, among
    ///     all of them: those numbered <paramref name="upTo" /> or lower, or the newest when None. Each carries the
    ///     command's number of versions and its author's newest stored names.
    /// </summary>
    public static Sql VersionPage(GuildId guild, CustomCommandName name, Option<int> upTo, int count) =>
        Sql.Read(VersionPageName, $"""
                                   SELECT p."CreatedAt", p."ModeratorId", p."Number", p."Total", {MemberNameSql.Columns}
                                   FROM (SELECT v.*
                                         FROM (SELECT "CreatedAt", "ModeratorId",
                                                      row_number() OVER (ORDER BY "CreatedAt")::int AS "Number",
                                                      count(*) OVER ()::int AS "Total"
                                               FROM "CustomCommands"
                                               WHERE "GuildId" = @Guild AND "Name" = @Name) v
                                         WHERE @UpTo::int IS NULL OR v."Number" <= @UpTo
                                         ORDER BY v."Number" DESC
                                         LIMIT @Count) p
                                   {MemberNameSql.Joins("p.\"ModeratorId\"", "@Guild")}
                                   ORDER BY p."Number" DESC
                                   """,
            new { Guild = guild, Name = name, UpTo = upTo.Match(value => (int?)value, () => null), Count = count });

    /// <summary>
    ///     Adds <paramref name="command" /> as the newest version of its name, with its roles. When
    ///     <paramref name="basedOn" /> is given, only if the newest version is still the one at that time (None: there
    ///     must be none). Returns whether it saved, whether the name had a version before, and the newest version's
    ///     time before the save: run it with <c>WriteReturning</c>.
    /// </summary>
    public static Sql Save(GuildId guild, LearnedCommand command, SaveBasis basedOn) =>
        Sql.Write(SaveName, """
                            WITH newest AS (
                                SELECT max("CreatedAt") AS "At"
                                FROM "CustomCommands"
                                WHERE "GuildId" = @Guild AND "Name" = @Name),
                            inserted AS (
                                INSERT INTO "CustomCommands"
                                    ("Name", "GuildId", "CreatedAt", "CommandType", "Content", "EmbedColor", "ModeratorId")
                                SELECT @Name, @Guild, @At, @Type, @Content, @Colour, @Author
                                FROM newest
                                WHERE @Any OR newest."At" IS NOT DISTINCT FROM @BasedOn
                                RETURNING 1),
                            roles AS (
                                INSERT INTO "CustomCommandsRole" ("Name", "GuildId", "CreatedAt", "RoleId", "RoleType")
                                SELECT @Name, @Guild, @At, role, @AllowType FROM unnest(@Allow::bigint[]) AS role
                                WHERE EXISTS (SELECT 1 FROM inserted)
                                UNION ALL
                                SELECT @Name, @Guild, @At, role, @DenyType FROM unnest(@Deny::bigint[]) AS role
                                WHERE EXISTS (SELECT 1 FROM inserted)
                                RETURNING 1)
                            SELECT EXISTS (SELECT 1 FROM inserted) AS "Saved",
                                   (SELECT "At" FROM newest) AS "Newest",
                                   (SELECT count(*) FROM roles)::int AS "Roles"
                            """, new
        {
            Guild = guild,
            command.Name,
            At = command.CreatedAt,
            Type = command.Format is CommandFormat.Embed ? EmbedType : TextType,
            command.Content,
            Colour = Colour(command.Format),
            Author = DatabaseColumns.ActorColumn(command.Author),
            Any = basedOn is SaveBasis.Any,
            BasedOn = basedOn is SaveBasis.Newest(var at)
                ? at.Map(time => (DateTimeOffset?)time).IfNone((DateTimeOffset?)null)
                : null,
            AllowType,
            DenyType,
            Allow = DatabaseColumns.Ids(command.Access.Allow),
            Deny = DatabaseColumns.Ids(command.Access.Deny)
        });

    /// <summary>
    ///     Deletes every version of the command, their roles and its uses. Returns how many versions were deleted: run
    ///     it with <c>WriteReturning</c>.
    /// </summary>
    public static Sql Forget(GuildId guild, CustomCommandName name) =>
        Sql.Write(ForgetName, """
                              WITH uses AS (
                                  DELETE FROM "CustomCommandUsages" WHERE "GuildId" = @Guild AND "Name" = @Name),
                              versions AS (
                                  DELETE FROM "CustomCommands" WHERE "GuildId" = @Guild AND "Name" = @Name
                                  RETURNING 1)
                              SELECT count(*)::int FROM versions
                              """, new { Guild = guild, Name = name });

    /// <summary>
    ///     One use, at <paramref name="at" /> in UTC to the microsecond. A second use by the same member in the same
    ///     microsecond is the same row.
    /// </summary>
    public static Sql RecordUse(UsageKey key, DateTimeOffset at) =>
        Sql.Write(RecordUseName, """
                                 INSERT INTO "CustomCommandUsages" ("Name", "GuildId", "UserId", "UsedAt", "Uses")
                                 VALUES (@Name, @Guild, @User, @At, 1)
                                 ON CONFLICT DO NOTHING
                                 """, new { key.Name, key.Guild, key.User, At = GuildIssueSql.ToMicroseconds(at) });

    /// <summary>
    ///     The command's uses in all, in the 30 days and the year before <paramref name="now" />, and its last use
    ///     (<c>null</c> when never used).
    /// </summary>
    public static Sql Stats(GuildId guild, CustomCommandName name, DateTimeOffset now) =>
        Sql.Read(StatsName, """
                            SELECT coalesce(sum("Uses"), 0)::bigint AS "Total",
                                   coalesce(sum("Uses") FILTER (WHERE "UsedAt" > @Month), 0)::bigint AS "LastMonth",
                                   coalesce(sum("Uses") FILTER (WHERE "UsedAt" > @Year), 0)::bigint AS "LastYear",
                                   max("UsedAt") AS "LastUsed"
                            FROM "CustomCommandUsages"
                            WHERE "GuildId" = @Guild AND "Name" = @Name
                            """,
            new { Guild = guild, Name = name, Month = now.AddDays(-30), Year = now.AddDays(-365) });

    /// <summary>
    ///     The members who used the command most, at most <paramref name="count" />, most first, with their newest
    ///     stored names, and the command's uses in all.
    /// </summary>
    public static Sql Ranking(GuildId guild, CustomCommandName name, int count) =>
        Sql.Read(RankingName, $"""
                               SELECT u."User", u."Uses", u."AllUses", {MemberNameSql.Columns}
                               FROM (SELECT "UserId" AS "User", sum("Uses")::bigint AS "Uses",
                                            sum(sum("Uses")) OVER ()::bigint AS "AllUses"
                                     FROM "CustomCommandUsages"
                                     WHERE "GuildId" = @Guild AND "Name" = @Name
                                     GROUP BY "UserId"
                                     ORDER BY "Uses" DESC, "UserId"
                                     LIMIT @Count) u
                               {MemberNameSql.Joins("u.\"User\"", "@Guild")}
                               ORDER BY u."Uses" DESC, u."User"
                               """, new { Guild = guild, Name = name, Count = count });

    /// <summary>Every command the server's members used, with its uses in all.</summary>
    public static Sql Overall(GuildId guild) =>
        Sql.Read(OverallName, """
                              SELECT "Name", sum("Uses")::bigint AS "Uses"
                              FROM "CustomCommandUsages"
                              WHERE "GuildId" = @Guild
                              GROUP BY "Name"
                              """, new { Guild = guild });

    /// <summary>
    ///     Up to <paramref name="batch" /> keys with at least two rows before <paramref name="cutoff" />, in key order.
    /// </summary>
    public static Sql CompactionCandidates(DateTimeOffset cutoff, int batch) =>
        Sql.Read(CompactionCandidatesName, """
                                           SELECT "GuildId" AS "Guild", "Name", "UserId" AS "User"
                                           FROM "CustomCommandUsages"
                                           WHERE "UsedAt" < @Cutoff
                                           GROUP BY "GuildId", "Name", "UserId"
                                           HAVING count(*) > 1
                                           ORDER BY "GuildId", "Name", "UserId"
                                           LIMIT @Batch
                                           """, new { Cutoff = cutoff, Batch = batch });

    /// <summary>Each key's uses in all, over every row of any age. A key with no rows isn't returned.</summary>
    public static Sql UseTotals(Seq<UsageKey> keys) =>
        Sql.Read(UseTotalsName, """
                                SELECT u."GuildId" AS "Guild", u."Name", u."UserId" AS "User",
                                       sum(u."Uses")::bigint AS "Total"
                                FROM unnest(@Guilds::bigint[], @Names::text[], @Users::bigint[]) AS k("GuildId", "Name", "UserId")
                                JOIN "CustomCommandUsages" u
                                    ON u."GuildId" = k."GuildId" AND u."Name" = k."Name" AND u."UserId" = k."UserId"
                                GROUP BY u."GuildId", u."Name", u."UserId"
                                """, KeyArrays(keys));

    /// <summary>
    ///     Replaces each key's rows before <paramref name="cutoff" /> with one row holding their uses, at the newest
    ///     one's time. Returns how many keys and rows it folded: run it with <c>WriteReturning</c>.
    /// </summary>
    public static Sql FoldUses(Seq<UsageKey> keys, DateTimeOffset cutoff) =>
        Sql.Write(FoldUsesName, """
                                WITH folded AS (
                                    DELETE FROM "CustomCommandUsages" u
                                    USING unnest(@Guilds::bigint[], @Names::text[], @Users::bigint[]) AS k("GuildId", "Name", "UserId")
                                    WHERE u."GuildId" = k."GuildId" AND u."Name" = k."Name" AND u."UserId" = k."UserId"
                                      AND u."UsedAt" < @Cutoff
                                    RETURNING u."GuildId", u."Name", u."UserId", u."UsedAt", u."Uses"),
                                inserted AS (
                                    INSERT INTO "CustomCommandUsages" ("GuildId", "Name", "UserId", "UsedAt", "Uses")
                                    SELECT "GuildId", "Name", "UserId", max("UsedAt"), sum("Uses")
                                    FROM folded
                                    GROUP BY "GuildId", "Name", "UserId"
                                    RETURNING 1)
                                SELECT (SELECT count(*) FROM inserted)::int AS "Keys",
                                       (SELECT count(*) FROM folded)::int AS "Rows"
                                """, KeyArrays(keys) with { Cutoff = cutoff });

    private static string? Colour(CommandFormat format) =>
        format is CommandFormat.Embed(var colour) ? colour.Match(value => value.Value, () => (string?)null) : null;

    private static KeyParameters KeyArrays(Seq<UsageKey> keys) => new(
        DatabaseColumns.Ids(keys.Map(key => key.Guild)),
        keys.Map(key => key.Name.Value).ToArray(),
        DatabaseColumns.Ids(keys.Map(key => key.User)),
        default);

    internal sealed record KeyParameters(long[] Guilds, string[] Names, long[] Users, DateTimeOffset Cutoff);

    /// <summary>A row of <see cref="Current" />, as Dapper reads it.</summary>
    public sealed record CommandRow
    {
        public CustomCommandName Name { get; init; }
        public string CommandType { get; init; } = TextType;
        public CustomCommandContent Content { get; init; }
        public string? EmbedColor { get; init; }
        public long? ModeratorId { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
        public long[] Allow { get; init; } = [];
        public long[] Deny { get; init; } = [];

        /// <summary>The command this row holds. A colour that isn't valid any more is the default colour.</summary>
        public LearnedCommand ToCommand() =>
            new(Name,
                CommandType == EmbedType
                    ? new CommandFormat.Embed(Optional(EmbedColor).Bind(colour =>
                        CustomCommandEmbedColor.Create(colour).ToOption()))
                    : CommandFormat.PlainText,
                Content,
                new CommandAccess(toHashSet(Allow.Select(id => new RoleId(unchecked((ulong)id)))),
                    toHashSet(Deny.Select(id => new RoleId(unchecked((ulong)id))))),
                DatabaseColumns.Actor(ModeratorId),
                CreatedAt);
    }

    /// <summary>A row of <see cref="VersionPage" />.</summary>
    public sealed record VersionRow(
        DateTimeOffset CreatedAt,
        long? ModeratorId,
        int Number,
        int Total,
        string? DisplayName,
        string? Username)
    {
        /// <summary>The menu's entry: the author named by <see cref="MemberName.Of" />, none for a legacy version.</summary>
        public VersionEntry ToEntry() =>
            new(CreatedAt,
                Optional(ModeratorId).Map(id => MemberName.Of(Optional(DisplayName), Optional(Username),
                    new UserId(unchecked((ulong)id))).Text),
                Number);
    }

    /// <summary>What <see cref="Save" /> returns.</summary>
    /// <param name="Newest">The newest version's time before the save; <c>null</c> for a new name.</param>
    public sealed record Saving(bool Saved, DateTimeOffset? Newest, int Roles)
    {
        public bool Existed => Newest is not null;
    }

    /// <summary>A row of <see cref="Stats" />.</summary>
    public sealed record StatsRow(long Total, long LastMonth, long LastYear, DateTimeOffset? LastUsed);

    /// <summary>A row of <see cref="Ranking" />.</summary>
    public sealed record RankingRow(UserId User, long Uses, long AllUses, string? DisplayName, string? Username);

    /// <summary>A row of <see cref="Overall" />.</summary>
    public sealed record OverallRow(CustomCommandName Name, long Uses);

    /// <summary>A key <see cref="CompactionCandidates" /> returns.</summary>
    public sealed record Candidate(GuildId Guild, CustomCommandName Name, UserId User)
    {
        public UsageKey Key => new(Guild, Name, User);
    }

    /// <summary>A key's uses, as <see cref="UseTotals" /> returns them.</summary>
    public sealed record KeyTotal(GuildId Guild, CustomCommandName Name, UserId User, long Total)
    {
        public UsageKey Key => new(Guild, Name, User);
    }

    /// <summary>What <see cref="FoldUses" /> returns.</summary>
    public sealed record Folded(int Keys, int Rows);
}

/// <summary>What a save must find as the newest version before it adds its own.</summary>
public closed record SaveBasis
{
    public static SaveBasis Anything { get; } = new Any();

    /// <summary>Saves whatever the newest version is.</summary>
    public sealed record Any : SaveBasis;

    /// <summary>Saves only if the newest version is still the one at this time; None means there must be none.</summary>
    public sealed record Newest(Option<DateTimeOffset> At) : SaveBasis;
}
