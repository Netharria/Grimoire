// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.IntegrationTests;
using JetBrains.Annotations;
using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(TestPostgres))]

namespace Grimoire.IntegrationTests;

/// <summary>
///     The one Postgres server of a test run, started by the first fixture that asks for a database and stopped when
///     the run ends. It holds a template database with the whole migration chain applied, and every fixture gets its
///     own copy of it.
/// </summary>
[UsedImplicitly]
public sealed class TestPostgres : IAsyncLifetime
{
    private const string Template = "grimoire_template";

    private static readonly PostgreSqlContainer _container = new PostgreSqlBuilder(
        "postgres:18-alpine"
    )
        .WithCommand("-c", "max_connections=500")
        .Build();

    private static readonly SemaphoreSlim _creating = new(1, 1);
    private static readonly Lock _startLock = new();
    private static Task? _started;
    private static int _databaseCount;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    /// <summary>Creates a new database from the migrated template and returns its connection string.</summary>
    public static async Task<string> CreateDatabaseAsync()
    {
        await StartOnceAsync();
        var name = $"grimoire_{Interlocked.Increment(ref _databaseCount)}";
        await _creating.WaitAsync();
        try
        {
            await ExecuteAsync(
                Unpooled(_container.GetConnectionString()),
                $"""CREATE DATABASE "{name}" TEMPLATE "{Template}" """
            );
        }
        finally
        {
            _creating.Release();
        }

        return ConnectionStringFor(name);
    }

    private static Task StartOnceAsync()
    {
        lock (_startLock)
            return _started ??= StartAsync();
    }

    private static async Task StartAsync()
    {
        await _container.StartAsync();
        await ExecuteAsync(
            Unpooled(_container.GetConnectionString()),
            $"""CREATE DATABASE "{Template}" """
        );
        await MigrationChain.ApplyAsync(Unpooled(ConnectionStringFor(Template)));
    }

    private static string ConnectionStringFor(string database) =>
        new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Database = database,
        }.ToString();

    private static string Unpooled(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ToString();

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
