// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Data.Common;
using Grimoire.Functional.Data;
using Grimoire.IntegrationTests.Database.Dapper;
using JetBrains.Annotations;
using Npgsql;
using Respawn;
using Respawn.Graph;

namespace Grimoire.IntegrationTests;

[UsedImplicitly]
public sealed class GrimoireCoreFactory : IAsyncLifetime
{
    private DbConnection _dbConnection = null!;
    private Respawner _respawner = null!;

    /// <summary>This fixture's own database on the <see cref="TestPostgres" /> server.</summary>
    internal string ConnectionString { get; private set; } = null!;

    /// <summary>
    ///     The one connection pool shared by every test bot on this container, as one bot has in production.
    /// </summary>
    internal NpgsqlDataSource DataSource { get; private set; } = null!;

    /// <summary>Runs test and production <c>Sql</c> values against this fixture's database.</summary>
    public DatabaseTestEnv Rows { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        this.ConnectionString = await TestPostgres.CreateDatabaseAsync();
        this.DataSource = NpgsqlDataSource.Create(this.ConnectionString);
        this.Rows = new DatabaseTestEnv(this.ConnectionString);

        this._dbConnection = new NpgsqlConnection(this.ConnectionString);
        await this._dbConnection.OpenAsync();
        this._respawner = await Respawner.CreateAsync(
            this._dbConnection,
            new RespawnerOptions
            {
                DbAdapter = DbAdapter.Postgres,
                TablesToIgnore = [new Table("__EFMigrationsHistory")],
            }
        );
    }

    public async ValueTask DisposeAsync()
    {
        await this.Rows.DisposeAsync();
        await this.DataSource.DisposeAsync();
        await this._dbConnection.DisposeAsync();
    }

    public Task ResetDatabase() => this._respawner.ResetAsync(this._dbConnection);

    /// <summary>
    ///     Moves every stored username back by <paramref name="age" />, as if each had been recorded that much earlier.
    /// </summary>
    public Task AgeUsernamesAsync(TimeSpan age) =>
        this.Rows.Execute(
            Sql.Write(
                "Test.AgeUsernames",
                """UPDATE "UsernameHistory" SET "Timestamp" = "Timestamp" - @Age""",
                new { Age = age }
            )
        );

    /// <summary>
    ///     Makes <paramref name="tables" /> refuse every insert until the result is disposed. Reads still work; updates
    ///     are refused too.
    /// </summary>
    public Task<IAsyncDisposable> RefuseSettingsInsertsAsync(params SettingsTable[] tables) =>
        this.AlterAsync(
            tables,
            table =>
                $"""ALTER TABLE {table.Qualified} ADD CONSTRAINT "TestRefusesInserts" CHECK (false) NOT VALID""",
            table => $"""ALTER TABLE {table.Qualified} DROP CONSTRAINT "TestRefusesInserts" """
        );

    /// <summary>Renames <paramref name="tables" />, so every query fails, until the result is disposed.</summary>
    public Task<IAsyncDisposable> MakeSettingsTablesUnreadableAsync(
        params SettingsTable[] tables
    ) =>
        this.AlterAsync(
            tables,
            table => $"""ALTER TABLE {table.Qualified} RENAME TO "{table.Name}_Unreadable" """,
            table =>
                $"""ALTER TABLE "{SettingsTable.Schema}"."{table.Name}_Unreadable" RENAME TO "{table.Name}" """
        );

    private async Task<IAsyncDisposable> AlterAsync(
        SettingsTable[] tables,
        Func<SettingsTable, string> apply,
        Func<SettingsTable, string> undo
    )
    {
        foreach (var table in tables)
            await this.Rows.Execute(Sql.Write("Test.AlterTable", apply(table)));
        return new Undo(this.Rows, [.. tables.Select(undo)]);
    }

    private sealed class Undo(DatabaseTestEnv rows, string[] statements) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            foreach (var statement in statements)
                await rows.Execute(Sql.Write("Test.AlterTable", statement));
        }
    }
}
