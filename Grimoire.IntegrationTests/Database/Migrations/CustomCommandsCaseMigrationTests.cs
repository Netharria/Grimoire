// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using Grimoire.IntegrationTests.Database.Dapper;
using Grimoire.Migrations;
using LanguageExt;

namespace Grimoire.IntegrationTests.Database.Migrations;

/// <summary>The custom commands migration's lowercase step, run again over mixed-case rows.</summary>
[Collection(TestCollections.Database)]
public sealed class CustomCommandsCaseMigrationTests(GrimoireCoreFactory factory) : IAsyncLifetime
{
    private static readonly DateTimeOffset _at = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private DatabaseTestEnv _env = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await factory.ResetDatabase();
        this._env = new DatabaseTestEnv(factory.ConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        await factory.ResetDatabase();
        await this._env.DisposeAsync();
    }

    private Task<Fin<int>> Run(string sql, object? parameters = null) =>
        this._env.Run(
            Db<DatabaseRuntime>.Execute(Sql.Write("Test.Migration", sql, parameters ?? new { })),
            Token
        );

    private Task<Seq<string>> Names(string table) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.Query<string>(
                    Sql.Read(
                        "Test.Names",
                        $"""SELECT "Name" FROM "{table}" ORDER BY "Name" """,
                        new { }
                    )
                ),
                Token
            )
            .ShouldSucceed();

    private Task<Fin<int>> Command(string name, long guild = 1) =>
        this.Run(
            """
            INSERT INTO "CustomCommands" ("Name", "GuildId", "CreatedAt", "CommandType", "Content")
            VALUES (@Name, @Guild, @At, 'Text', 'hi')
            """,
            new
            {
                Name = name,
                Guild = guild,
                At = _at,
            }
        );

    [Fact]
    public async Task MixedCaseNames_AreLowered_InEveryTable_AndTheRolesStillCascade()
    {
        (await this.Command("Hello")).ShouldSucceed();
        (await this.Command("HELLO", 2)).ShouldSucceed();
        (
            await this.Run(
                """
                INSERT INTO "CustomCommandsRole" ("Name", "GuildId", "CreatedAt", "RoleId", "RoleType")
                VALUES ('Hello', 1, @At, 70, 'Allow')
                """,
                new { At = _at }
            )
        ).ShouldSucceed();
        (
            await this.Run(
                """
                INSERT INTO "CustomCommandUsages" ("Name", "GuildId", "UserId", "UsedAt")
                VALUES ('Hello', 1, 40, @At)
                """,
                new { At = _at }
            )
        ).ShouldSucceed();

        (await this.Run(CustomCommandsCaseAndUses.LowercaseNames)).ShouldSucceed();

        (await this.Names("CustomCommands")).ShouldBe(["hello", "hello"]);
        (await this.Names("CustomCommandsRole")).ShouldBe(["hello"]);
        (await this.Names("CustomCommandUsages")).ShouldBe(["hello"]);
        (await this.Run("""DELETE FROM "CustomCommands" WHERE "GuildId" = 1""")).ShouldSucceed();
        (await this.Names("CustomCommandsRole")).ShouldBeEmpty();
    }

    [Fact]
    public async Task NamesThatDifferOnlyInCase_InOneServer_StopTheMigration()
    {
        (await this.Command("Hello")).ShouldSucceed();
        (await this.Command("hello")).ShouldSucceed();

        var result = await this.Run(CustomCommandsCaseAndUses.LowercaseNames);

        result.ShouldFail().Message.ShouldContain("1 custom command name(s) differ only in case");
        (await this.Names("CustomCommands")).ShouldBe(["Hello", "hello"]);
    }

    [Fact]
    public async Task UsesDefaultToOne_AndMustBePositive()
    {
        (
            await this.Run(
                """
                INSERT INTO "CustomCommandUsages" ("Name", "GuildId", "UserId", "UsedAt")
                VALUES ('hello', 1, 40, @At)
                """,
                new { At = _at }
            )
        ).ShouldSucceed();
        (
            await this._env.Run(
                Db<DatabaseRuntime>.QuerySingle<int>(
                    Sql.Read("Test.Uses", """SELECT "Uses" FROM "CustomCommandUsages" """, new { })
                ),
                Token
            )
        )
            .ShouldSucceed()
            .ShouldBe(1);

        (
            await this.Run(
                """
                INSERT INTO "CustomCommandUsages" ("Name", "GuildId", "UserId", "UsedAt", "Uses")
                VALUES ('hello', 1, 41, @At, 0)
                """,
                new { At = _at }
            )
        ).ShouldFail();
    }

    [Fact]
    public async Task Fuzzystrmatch_IsGone() =>
        (
            await this._env.Run(
                Db<DatabaseRuntime>.QuerySingle<long>(
                    Sql.Read(
                        "Test.Extension",
                        """SELECT count(*) FROM pg_extension WHERE extname = 'fuzzystrmatch'""",
                        new { }
                    )
                ),
                Token
            )
        )
            .ShouldSucceed()
            .ShouldBe(0);
}
