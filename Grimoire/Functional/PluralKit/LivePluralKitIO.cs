// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Threading.RateLimiting;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using Microsoft.Extensions.Logging;

namespace Grimoire.Functional.PluralKit;

/// <summary>
///     PluralKit's message lookup over the named <see cref="HttpClient" />. A singleton that owns the one rate
///     limiter: every lookup in the process shares its bucket. No try/catch outside <see cref="Attempt" />.
/// </summary>
internal sealed class LivePluralKitIO(
    IHttpClientFactory httpClientFactory,
    GrimoireMetrics? metrics = null
) : IPluralKitIO, IDisposable
{
    /// <summary>The bucket's queue and tokens, for the "PluralKit queue" gauge.</summary>
    public RateLimiterStatistics? Statistics => this._limiter.GetStatistics();

    private readonly TokenBucketRateLimiter _limiter = new(Limits);

    /// <summary>
    ///     5 a second: one token every 200 ms with a burst of 2, so no second ever sees more than 7. A queue of 50
    ///     keeps the longest wait at about 10 s.
    /// </summary>
    internal static TokenBucketRateLimiterOptions Limits =>
        new()
        {
            TokenLimit = 2,
            TokensPerPeriod = 1,
            ReplenishmentPeriod = TimeSpan.FromMilliseconds(200),
            QueueLimit = 50,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            AutoReplenishment = true,
        };

    public void Dispose() => this._limiter.Dispose();

    public bool IsEnabled => true;

    public Schedule ReadRetry => PluralKitRetry.Reads;

    public TimeSpan Cap => PluralKitRetry.Cap;

    public IO<Option<PluralKitMessage>> GetMessage(MessageId message) =>
        this.Attempt(message)
            .Bind(result => result.Match(IO.pure, IO.fail<Option<PluralKitMessage>>));

    private IO<Fin<Option<PluralKitMessage>>> Attempt(MessageId message) =>
        IO.liftAsync(async env =>
        {
            try
            {
                var waiting = Stopwatch.GetTimestamp();
                using var lease = await this._limiter.AcquireAsync(1, env.Token);
                if (!lease.IsAcquired)
                {
                    metrics?.CountPluralKitQueueFull();
                    return Fin.Fail<Option<PluralKitMessage>>(PluralKitErrors.QueueFull());
                }

                var waited = Stopwatch.GetElapsedTime(waiting);
                metrics?.RecordPluralKitQueueWait(waited);
                Activity.Current?.SetTag(
                    TelemetryNames.PluralKitQueueWaitMs,
                    (long)waited.TotalMilliseconds
                );

                using var response = await httpClientFactory
                    .CreateClient(ClientName)
                    .GetAsync(MessageEndpoint + message.Value, env.Token);
                var body = await response.Content.ReadAsStringAsync(env.Token);
                return PluralKitErrors.FromResponse(response.StatusCode, body);
            }
            catch (Exception exception)
            {
                return Fin.Fail<Option<PluralKitMessage>>(
                    PluralKitErrors.Classify(exception, env.Token)
                );
            }
        });

    public const string ClientName = "Pluralkit";
    private const string MessageEndpoint = "messages/";
}

/// <summary>
///     PluralKit when it isn't configured: every lookup is "not asked". Logs why once, when it's built: once per
///     process, as a singleton.
/// </summary>
internal sealed partial class DisabledPluralKitIO : IPluralKitIO
{
    public DisabledPluralKitIO(Seq<string> problems, ILogger<DisabledPluralKitIO> logger)
    {
        LogDisabled(logger, string.Join("; ", problems));
    }

    public IO<Option<PluralKitMessage>> GetMessage(MessageId message) =>
        IO.fail<Option<PluralKitMessage>>(
            Error.New("PluralKit isn't configured; check IsEnabled before asking.")
        );

    public bool IsEnabled => false;

    public Schedule ReadRetry => Schedule.Never;

    public TimeSpan Cap => TimeSpan.Zero;

    [LoggerMessage(LogLevel.Warning, "PluralKit integration is off: {Problems}")]
    static partial void LogDisabled(ILogger logger, string problems);
}
