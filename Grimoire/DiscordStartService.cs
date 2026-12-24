// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Data;
using Grimoire.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Grimoire;

internal sealed partial class DiscordStartService(
    DiscordClient discordClient,
    DatabaseSettings database,
    IDbContextFactory<GrimoireMigrationsDbContext> migrationsContextFactory,
    ILogger<DiscordStartService> logger
) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (database.WarnUnverified)
            LogServerUnverified(logger, DatabaseTls.Setting);
        await this.ApplyDatabaseMigrations(cancellationToken);
        await discordClient.ConnectAsync();
    }

    /// <summary>Does nothing: the client disconnects when the container disposes it.</summary>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Applies the one migration chain of both schemas before the bot connects.</summary>
    private Task ApplyDatabaseMigrations(CancellationToken cancellationToken) =>
        MigrationRunner.ApplyPendingAsync(migrationsContextFactory, logger, cancellationToken);

    [LoggerMessage(
        LogLevel.Warning,
        "The database server's certificate isn't verified: set {Setting} to the database's CA certificate"
    )]
    private static partial void LogServerUnverified(ILogger logger, string setting);
}
