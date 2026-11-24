// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Threading.Channels;
using Grimoire.Functional.Telemetry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Grimoire.Features.Shared.Alerts;

public sealed partial class AlertService(
    AlertChannels channels,
    WarningBuffer warningBuffer,
    ILogger<AlertService> logger,
    TimeProvider timeProvider,
    GrimoireMetrics? metrics = null,
    IConfiguration? configuration = null) : BackgroundService, IAlertSender
{
    private const int QueueCapacity = 256;
    private static readonly TimeSpan _urgentCooldown = TimeSpan.FromMinutes(5);

    private readonly AlertCooldown _cooldown = new(_urgentCooldown, timeProvider);

    private readonly Channel<Alert> _channel = Channel.CreateBounded<Alert>(new BoundedChannelOptions(QueueCapacity)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.DropWrite // callers must never wait on alerting
    });

    public void Send(Alert alert)
    {
        var written = this._channel.Writer.TryWrite(alert);
        metrics?.CountAlert(alert.Severity.ToString(), alert.Type, dropped: !written);
        if (!written)
            LogAlertDropped(logger, alert.Type);
    }

    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        await foreach (var alert in this._channel.Reader.ReadAllAsync(cancellationToken))
            try
            {
                await this.ProcessAsync(alert, cancellationToken);
            }
            // A timed-out request also throws OperationCanceledException; only shutdown may end the loop.
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Never raise an alert about alerting; that can loop.
                LogProcessError(logger, ex, alert.Type);
            }
    }

    private async Task ProcessAsync(Alert alert, CancellationToken cancellationToken)
    {
        switch (alert.Severity)
        {
            case AlertSeverity.Warning:
                if (!warningBuffer.Add(alert))
                    LogAlertDropped(logger, alert.Type);
                return;
            case AlertSeverity.Urgent:
                if (this._cooldown.TryAcquire(alert.Key) is not { } suppressed)
                    return;
                if (await channels.GetAsync(AlertSeverity.Urgent) is { } channel)
                    await channel.SendMessageAsync(AlertMessageFormatter.FormatUrgent(alert, suppressed,
                        configuration?[AlertMessageFormatter.TraceUrlSetting]));
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(alert), alert.Severity, null);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        this._channel.Writer.TryComplete();
        await base.StopAsync(cancellationToken);
    }

    [LoggerMessage(LogLevel.Warning, "Dropped alert {AlertType} because the alert queue or warning buffer is full")]
    private static partial void LogAlertDropped(ILogger logger, string alertType);

    [LoggerMessage(LogLevel.Error, "Failed to process alert {AlertType}")]
    private static partial void LogProcessError(ILogger logger, Exception exception, string alertType);
}
