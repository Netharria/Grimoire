// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Data.Common;
using Grimoire.IntegrationTests.Database.Dapper;
using JetBrains.Annotations;
using Npgsql;
using Respawn;

namespace Grimoire.IntegrationTests.Database.SettingsLayer;

[UsedImplicitly]
public sealed class SettingsTestsFactory : IAsyncLifetime
{
    private DbConnection _dbConnection = null!;
    private Respawner _respawner = null!;

    /// <summary>This fixture's own database on the <see cref="TestPostgres" /> server.</summary>
    public string ConnectionString { get; private set; } = null!;

    /// <summary>Runs test and production <c>Sql</c> values against this fixture's database.</summary>
    public DatabaseTestEnv Rows { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        this.ConnectionString = await TestPostgres.CreateDatabaseAsync();
        this.Rows = new DatabaseTestEnv(this.ConnectionString);

        this._dbConnection = new NpgsqlConnection(this.ConnectionString);
        await this._dbConnection.OpenAsync();

        this._respawner = await Respawner.CreateAsync(
            this._dbConnection,
            new RespawnerOptions { SchemasToInclude = ["Settings"], DbAdapter = DbAdapter.Postgres }
        );
    }

    public async ValueTask DisposeAsync()
    {
        await this.Rows.DisposeAsync();
        await this._dbConnection.DisposeAsync();
    }

    public Task ResetDatabase() => this._respawner.ResetAsync(this._dbConnection);
}
