// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Data;
using Grimoire.IntegrationTests.Database.Dapper;
using LanguageExt;

namespace Grimoire.IntegrationTests.CustomCommands;

/// <summary>
///     Test reads and seeds of the custom command tables: through the production statements where one reads or writes
///     them, and as stored where none does.
/// </summary>
internal static class CustomCommandRows
{
    /// <summary>A custom command table.</summary>
    public enum CommandTable
    {
        CustomCommands,
        CustomCommandsRole,
        CustomCommandUsages,
    }

    /// <summary>Every version of the command, oldest first, with its roles, as the version picker reads them.</summary>
    public static async Task<Seq<LearnedCommand>> VersionsAsync(
        this DatabaseTestEnv rows,
        GuildId guild,
        string name
    )
    {
        var command = CustomCommandName.Create(name).ShouldSucceed();
        var versions = await rows.Query<CustomCommandSql.VersionRow>(
            CustomCommandSql.VersionPage(guild, command, Option<int>.None, 1000)
        );
        var loaded = Seq<LearnedCommand>.Empty;
        foreach (var version in versions.OrderBy(version => version.Number))
            loaded = loaded.Add(
                (
                    await rows.Single<CustomCommandSql.CommandRow>(
                        CustomCommandSql.Version(guild, command, version.CreatedAt)
                    )
                ).ToCommand()
            );
        return loaded;
    }

    /// <summary>Saves a plain text version of the command with the production statement.</summary>
    public static async Task SaveCommandAsync(
        this DatabaseTestEnv rows,
        GuildId guild,
        string name,
        string content,
        ModeratorId author,
        DateTimeOffset at,
        params IEnumerable<ulong> allowRoleIds
    ) =>
        (
            await rows.WriteReturning<CustomCommandSql.Saving>(
                CustomCommandSql.Save(
                    guild,
                    new LearnedCommand(
                        CustomCommandName.Create(name).ShouldSucceed(),
                        CommandFormat.PlainText,
                        CustomCommandContent.Create(content, ContentLimit.Plain).ShouldSucceed(),
                        new CommandAccess([.. allowRoleIds.Select(id => new RoleId(id))], []),
                        new ModerationActor.Moderator(author),
                        at
                    ),
                    SaveBasis.Anything
                )
            )
        ).Saved.ShouldBeTrue();

    /// <summary>Records one use of the command with the production statement.</summary>
    public static async Task RecordUseAsync(
        this DatabaseTestEnv rows,
        GuildId guild,
        string name,
        ulong userId,
        DateTimeOffset at
    ) =>
        (
            await rows.Execute(
                CustomCommandSql.RecordUse(
                    new UsageKey(
                        guild,
                        CustomCommandName.Create(name).ShouldSucceed(),
                        new UserId(userId)
                    ),
                    at
                )
            )
        ).ShouldBe(1);

    /// <summary>Every stored use row: who used which command.</summary>
    public static async Task<List<(ulong User, string Name)>> UsesAsync(
        this DatabaseTestEnv rows
    ) =>
        [
            .. (
                await rows.Query<StoredUse>(
                    Sql.Read(
                        "Test.CustomCommandUsages.All",
                        """SELECT "UserId", "Name" FROM "CustomCommandUsages" ORDER BY "UsedAt", "UserId" """
                    )
                )
            ).Map(use => (unchecked((ulong)use.UserId), use.Name)),
        ];

    /// <summary>How many rows a custom command table holds, in every guild.</summary>
    public static Task<long> CountAsync(this DatabaseTestEnv rows, CommandTable table) =>
        rows.Single<long>(
            Sql.Read("Test.CustomCommands.Count", $"""SELECT count(*) FROM "{table}" """)
        );

    /// <summary>Stores a blank embed colour on every version of the command, past the save's checks.</summary>
    public static Task BlankEmbedColour(this DatabaseTestEnv rows, GuildId guild, string name) =>
        rows.Execute(
            Sql.Write(
                "Test.CustomCommands.BlankColour",
                """UPDATE "CustomCommands" SET "EmbedColor" = '   ' WHERE "GuildId" = @Guild AND "Name" = @Name""",
                new { Guild = guild, Name = CustomCommandName.Create(name).ShouldSucceed() }
            )
        );

    /// <summary>A use row, as stored.</summary>
    public sealed record StoredUse(long UserId, string Name);
}
