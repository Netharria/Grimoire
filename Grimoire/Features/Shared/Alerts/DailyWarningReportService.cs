// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Grimoire.Features.Shared.Alerts;

/// <summary>Posts the open warnings to the warning channel once a day and prunes old rows.</summary>
public sealed class DailyWarningReportService(
    IServiceProvider serviceProvider,
    ILogger<GenericBackgroundService> logger,
    AlertChannels channels,
    IConfiguration configuration,
    TimeProvider timeProvider)
    : GenericBackgroundService(serviceProvider, logger, TimeSpan.FromMinutes(1))
{
    private static readonly TimeOnly _defaultReportTime = new(9, 0);
    private static readonly TimeSpan _retention = TimeSpan.FromDays(30);

    private DateOnly? _lastReportDate;

    protected override async Task RunTask(IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var reportTime = TimeOnly.TryParse(configuration["warningReportTimeUtc"], out var configured)
            ? configured
            : _defaultReportTime;

        if (this._lastReportDate == today || TimeOnly.FromDateTime(now.UtcDateTime) < reportTime) return;

        await using var db = await serviceProvider.GetRequiredService<IDbContextFactory<GrimoireDbContext>>()
            .CreateDbContextAsync(cancellationToken);

        await AlertOccurrenceStore.DeleteOlderThanAsync(db, now - _retention, cancellationToken);
        await PruneGuildIssuesAsync(serviceProvider, now, cancellationToken);

        if (channels.ConfiguredId(AlertSeverity.Warning) is null)
        {
            this._lastReportDate = today;
            return;
        }

        var open = await AlertOccurrenceStore.GetOpenAsync(db, cancellationToken);
        if (open.Count > 0)
        {
            if (await channels.GetAsync(AlertSeverity.Warning) is not { } channel) return;

            await channel.SendMessageAsync(WarningReportFormatter.BuildMessage(open, today));
            await AlertOccurrenceStore.MarkReportedAsync(db, open.Select(x => x.Id).ToList(), now,
                cancellationToken);
        }

        this._lastReportDate = today;
    }

    /// <summary>Deletes the guild issues last seen more than a week ago.</summary>
    private static async Task PruneGuildIssuesAsync(IServiceProvider serviceProvider, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var sql = GuildIssueSql.Prune(now - GuildIssueSql.Kept);
        using var linkedEnvIO = LinkedEnvIO.To(cancellationToken);
        await DbCalls.Run(serviceProvider.GetRequiredService<IDatabaseIO>(),
                serviceProvider.GetRequiredService<ITelemetryIO>(), sql, db => db.Execute(sql))
            .RunAsync(linkedEnvIO.Env);
    }
}
