// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Diagnostics.Metrics;
using Grimoire.Features.Leveling.Gain;
using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.Features.Shared.Gateway;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.PluralKit;
using LanguageExt;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ILogger = Microsoft.Extensions.Logging.ILogger;

namespace Grimoire.Functional.Telemetry;

/// <summary>
///     The observable gauges, registered once the host starts. Their sources (the guild log queue, the PluralKit
///     bucket, the gateway) are singletons resolved on first use. Also says once, at startup, when nothing is
///     exported.
/// </summary>
internal sealed partial class TelemetryGauges(
    GrimoireMetrics metrics,
    IServiceProvider services,
    IConfiguration configuration,
    ILogger<TelemetryGauges> logger
) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        metrics.Meter.CreateObservableGauge(
            TelemetryNames.GuildLogQueueDepth,
            () => services.GetService<GuildLog>()?.QueuedCount ?? 0,
            "{message}",
            "Guild log posts waiting"
        );
        metrics.Meter.CreateObservableGauge(
            TelemetryNames.PluralKitQueueDepth,
            () =>
                (services.GetService<IPluralKitIO>() as LivePluralKitIO)
                    ?.Statistics
                    ?.CurrentQueuedCount
                ?? 0,
            "{lookup}",
            "PluralKit lookups waiting for the rate limiter"
        );
        metrics.Meter.CreateObservableGauge(
            TelemetryNames.OutboxDue,
            () =>
                (services.GetService<OutboxBacklog>()?.Due ?? []).Select(
                    due => new Measurement<int>(
                        due.Count,
                        new KeyValuePair<string, object?>(TelemetryNames.OutboxKind, due.Kind),
                        new KeyValuePair<string, object?>(TelemetryNames.OutboxPhase, due.Phase)
                    )
                ),
            "{item}",
            "Due outbox items the last tick of each worker found, by phase"
        );
        metrics.Meter.CreateObservableGauge(
            TelemetryNames.SpamTracked,
            () => (services.GetService<ISpamTrackerIO>() as LiveSpamTrackerIO)?.Tracked ?? 0,
            "{member}",
            "Members the spam filter holds points for (spec 3.7)"
        );
        metrics.Meter.CreateObservableGauge(
            TelemetryNames.XpCooling,
            () => (services.GetService<IXpCooldownIO>() as LiveXpCooldownIO)?.Cooling ?? 0,
            "{member}",
            "Members in the XP cooldown map"
        );
        metrics.Meter.CreateObservableGauge(
            TelemetryNames.GatewayDisconnected,
            () => services.GetService<LiveGatewayHealthIO>()?.SilentFor().TotalSeconds ?? 0,
            "s",
            "How long the Discord gateway has sent nothing, once it's a minute or more; 0 before"
        );

        if (TelemetryServiceRegistration.Endpoint(configuration).IsNone)
            LogExportOff(logger, TelemetryServiceRegistration.EndpointVariable);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(LogLevel.Information, "Telemetry export is off: {Variable} is not set")]
    private static partial void LogExportOff(ILogger logger, string variable);
}
