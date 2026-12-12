// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Collections.Concurrent;
using System.Data;
using EntityFramework.Exceptions.PostgreSQL;
using Grimoire.Data.Dapper;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Data;
using Grimoire.Functional.Settings;
using Grimoire.IntegrationTests.Database.Dapper;
using LanguageExt;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NSubstitute;
using ZiggyCreatures.Caching.Fusion;

namespace Grimoire.IntegrationTests.Database.SettingsLayer;

internal static class SettingsModuleFactory
{
    /// <summary>One data source per database, for the life of the test run, as the bot has one pool.</summary>
    private static readonly ConcurrentDictionary<string, NpgsqlDataSource> _sources = new();

    static SettingsModuleFactory()
    {
        DapperTypeHandlers.Register();
        SettingsSql.RegisterDocuments();
    }

    /// <summary>
    ///     The module as production builds it: documents through the live capability (Dapper, the settings cache), its
    ///     mute methods through EF.
    /// </summary>
    /// <param name="isDown">While it returns true, every database call fails, as in an outage.</param>
    internal static SettingsModule Create(string connectionString, Func<bool>? isDown = null)
    {
        var mockFactory = Substitute.For<IDbContextFactory<SettingsDbContext>>();
        mockFactory.CreateDbContextAsync(Arg.Any<CancellationToken>())
            .Returns(_ => isDown?.Invoke() == true
                ? Task.FromException<SettingsDbContext>(new NpgsqlException("The database is down."))
                : Task.FromResult(CreateDbContext(connectionString)));

        return new SettingsModule(CreateSettings(connectionString, isDown), mockFactory,
            NullLogger<SettingsModule>.Instance);
    }

    /// <summary>The live settings capability alone, with a cache of its own, as the bot builds it.</summary>
    internal static LiveSettingsIO CreateSettings(string connectionString, Func<bool>? isDown = null)
    {
        var services = new ServiceCollection();
        services.AddSettingsCache();
        var caches = services.BuildServiceProvider().GetRequiredService<IFusionCacheProvider>();
        var database = new OutageDatabase(
            new NpgsqlDatabaseIO(_sources.GetOrAdd(connectionString, NpgsqlDataSource.Create)), isDown);
        return new LiveSettingsIO(database, DatabaseRuntime._telemetry, caches, NullLogger<LiveSettingsIO>.Instance);
    }

    private static SettingsDbContext CreateDbContext(string connectionString)
        => new(new DbContextOptionsBuilder<SettingsDbContext>()
            .UseNpgsql(connectionString)
            .UseExceptionProcessor()
            .Options);

    /// <summary>The live database, failing every call with <see cref="Unavailable" /> while <c>isDown</c> says so.</summary>
    private sealed class OutageDatabase(IDatabaseIO live, Func<bool>? isDown) : IDatabaseIO
    {
        private static readonly Unavailable _down = new("The database is down.");

        public Schedule ReadRetry => live.ReadRetry;

        public IO<Seq<A>> Query<A>(Sql sql) => this.Guard(() => live.Query<A>(sql));
        public IO<Option<A>> QueryOptional<A>(Sql sql) => this.Guard(() => live.QueryOptional<A>(sql));
        public IO<A> QuerySingle<A>(Sql sql) => this.Guard(() => live.QuerySingle<A>(sql));
        public IO<int> Execute(Sql sql) => this.Guard(() => live.Execute(sql));
        public IO<S> Fold<A, S>(Sql sql, S seed, Func<S, A, S> step) => this.Guard(() => live.Fold(sql, seed, step));

        public IO<A> Transaction<A>(Func<IDatabaseSession, IO<A>> body,
            IsolationLevel isolation = IsolationLevel.ReadCommitted) where A : notnull => this.Guard(() => live.Transaction(body, isolation));

        private IO<A> Guard<A>(Func<IO<A>> call) =>
            IO.lift(() => isDown?.Invoke() == true).Bind(down => down ? IO.fail<A>(_down) : call());
    }
}
