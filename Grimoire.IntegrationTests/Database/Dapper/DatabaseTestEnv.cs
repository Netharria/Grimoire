// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Data;
using System.Diagnostics;
using Grimoire.Data.Dapper;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Settings;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using LanguageExt.Traits;
using Npgsql;

namespace Grimoire.IntegrationTests.Database.Dapper;

/// <summary>A runtime with only the database, for SQL tests: <c>Db&lt;RT&gt;</c> needs nothing else.</summary>
public sealed record DatabaseRuntime(IDatabaseIO Database)
    : Has<Eff<DatabaseRuntime>, IDatabaseIO>,
        Has<Eff<DatabaseRuntime>, ITelemetryIO>
{
    /// <summary>The live telemetry on a source and meter nothing listens to: Db&lt;RT&gt; opens a span per call.</summary>
    internal static readonly ITelemetryIO _telemetry = new LiveTelemetryIO(
        new ActivitySource("Grimoire.Tests.Database"),
        new GrimoireMetrics("Grimoire.Tests.Database"),
        TimeProvider.System
    );

    static K<Eff<DatabaseRuntime>, IDatabaseIO> Has<Eff<DatabaseRuntime>, IDatabaseIO>.Ask =>
        Eff<DatabaseRuntime, IDatabaseIO>.Lift(runtime => runtime.Database);

    static K<Eff<DatabaseRuntime>, ITelemetryIO> Has<Eff<DatabaseRuntime>, ITelemetryIO>.Ask =>
        Eff<DatabaseRuntime, ITelemetryIO>.Lift(_ => _telemetry);
}

/// <summary>
///     Runs production <c>Sql</c> values against the test container through the live capability. Every
///     <see cref="Sql.IsRead" /> statement goes to a connection whose transactions are read-only, so a statement marked
///     as a read that writes fails its test with <c>25006</c>. Transactions use a normal connection.
/// </summary>
public sealed class DatabaseTestEnv : IAsyncDisposable
{
    private readonly NpgsqlDataSource _readOnly;
    private readonly NpgsqlDataSource _readWrite;

    public DatabaseTestEnv(string connectionString)
    {
        DapperTypeHandlers.Register();
        SettingsSql.RegisterDocuments();
        this._readWrite = NpgsqlDataSource.Create(connectionString);
        this._readOnly = NpgsqlDataSource.Create(
            new NpgsqlConnectionStringBuilder(connectionString)
            {
                Options = "-c default_transaction_read_only=on",
            }.ConnectionString
        );
        this.Database = new ReadOnlyCheckedDatabase(
            new NpgsqlDatabaseIO(this._readOnly),
            new NpgsqlDatabaseIO(this._readWrite)
        );
    }

    public IDatabaseIO Database { get; }

    public async ValueTask DisposeAsync()
    {
        await this._readOnly.DisposeAsync();
        await this._readWrite.DisposeAsync();
    }

    public async Task<Fin<A>> Run<A>(
        Eff<DatabaseRuntime, A> effect,
        CancellationToken token = default
    )
    {
        using var linked = LinkedEnvIO.To(token);
        return await effect.RunAsync(new DatabaseRuntime(this.Database), linked.Env);
    }

    /// <summary>Every row <paramref name="sql" /> returns; fails the test if the statement fails.</summary>
    public async Task<Seq<A>> Query<A>(Sql sql) =>
        (
            await this.Run(Db<DatabaseRuntime>.Query<A>(sql), TestContext.Current.CancellationToken)
        ).ShouldSucceed();

    /// <summary>The one row <paramref name="sql" /> returns; fails the test if there isn't exactly one.</summary>
    public async Task<A> Single<A>(Sql sql) =>
        (
            await this.Run(
                Db<DatabaseRuntime>.QuerySingle<A>(sql),
                TestContext.Current.CancellationToken
            )
        ).ShouldSucceed();

    /// <summary>The row <paramref name="sql" /> returns, if any; fails the test if the statement fails.</summary>
    public async Task<Option<A>> Optional<A>(Sql sql) =>
        (
            await this.Run(
                Db<DatabaseRuntime>.QueryOptional<A>(sql),
                TestContext.Current.CancellationToken
            )
        ).ShouldSucceed();

    /// <summary>Runs a write and returns the rows it affected; fails the test if the statement fails.</summary>
    public async Task<int> Execute(Sql sql) =>
        (
            await this.Run(Db<DatabaseRuntime>.Execute(sql), TestContext.Current.CancellationToken)
        ).ShouldSucceed();

    /// <summary>Runs a write that returns a row; fails the test if the statement fails.</summary>
    public async Task<A> WriteReturning<A>(Sql sql) =>
        (
            await this.Run(
                Db<DatabaseRuntime>.WriteReturning<A>(sql),
                TestContext.Current.CancellationToken
            )
        ).ShouldSucceed();

    /// <summary>Runs <paramref name="effect" /> against the test database; fails the test if it fails.</summary>
    public async Task<A> Succeed<A>(Eff<DatabaseRuntime, A> effect) =>
        (await this.Run(effect, TestContext.Current.CancellationToken)).ShouldSucceed();

    private sealed class ReadOnlyCheckedDatabase(IDatabaseIO readOnly, IDatabaseIO readWrite)
        : IDatabaseIO
    {
        public Schedule ReadRetry => readWrite.ReadRetry;

        public IO<Seq<A>> Query<A>(Sql sql) => this.For(sql).Query<A>(sql);

        public IO<Option<A>> QueryOptional<A>(Sql sql) => this.For(sql).QueryOptional<A>(sql);

        public IO<A> QuerySingle<A>(Sql sql) => this.For(sql).QuerySingle<A>(sql);

        public IO<int> Execute(Sql sql) => this.For(sql).Execute(sql);

        public IO<S> Fold<A, S>(Sql sql, S seed, Func<S, A, S> step) =>
            this.For(sql).Fold(sql, seed, step);

        public IO<A> Transaction<A>(
            Func<IDatabaseSession, IO<A>> body,
            IsolationLevel isolation = IsolationLevel.ReadCommitted
        )
            where A : notnull => readWrite.Transaction(body, isolation);

        private IDatabaseIO For(Sql sql) => sql.IsRead ? readOnly : readWrite;
    }
}
