// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Reflection;
using LanguageExt;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Sinks.OpenTelemetry;

namespace Grimoire.Functional.Telemetry;

/// <summary>
///     OpenTelemetry for the bot. Spans and metrics always run in process, so the error id is a trace id even in
///     development. They're exported only when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set, straight to that endpoint.
///     The exporters send from background threads with bounded queues and never block the bot; a full queue drops the
///     newest data.
/// </summary>
internal static class TelemetryServiceRegistration
{
    /// <summary>Spans the trace exporter holds while home is slow or down: a few minutes of a busy bot.</summary>
    private const int TraceQueue = 16_384;

    /// <summary>
    ///     Adds the OTLP log sink when export is on. The endpoint, headers and protocol come from the same
    ///     <c>OTEL_EXPORTER_OTLP_*</c> variables the trace and metric exporters read.
    /// </summary>
    public static LoggerConfiguration WithTelemetry(
        this LoggerConfiguration logger,
        IConfiguration configuration
    ) =>
        Endpoint(configuration).IsNone
            ? logger
            : logger.WriteTo.OpenTelemetry(options =>
            {
                options.Protocol = OtlpProtocol.HttpProtobuf;
                options.ResourceAttributes = new Dictionary<string, object>
                {
                    ["service.name"] = ServiceName,
                };
                options.BatchingOptions.QueueLimit = LogQueue;
                options.OnBeginSuppressInstrumentation = SuppressInstrumentationScope.Begin;
            });

    /// <summary>The endpoint, when export is on. Read from the configuration, which includes the environment.</summary>
    public static Option<string> Endpoint(IConfiguration configuration) =>
        Optional(configuration[EndpointVariable])
            .Filter(value => !string.IsNullOrWhiteSpace(value));

    /// <summary>
    ///     The sources whose spans are recorded: ours, and HttpClient's, which nests under them. Npgsql's spans aren't:
    ///     each <c>db</c> span already names its statement.
    /// </summary>
    internal static readonly string[] _sources =
    [
        TelemetryNames.Source,
        RedactingProcessor.HttpSource,
    ];

    internal static readonly string[] _meters =
    [
        TelemetryNames.Source,
        "Npgsql",
        "System.Net.Http",
        "System.Runtime",
    ];

    public const string EndpointVariable = "OTEL_EXPORTER_OTLP_ENDPOINT";
    public const string ServiceName = "grimoire";

    extension(IServiceCollection services)
    {
        public IServiceCollection AddTelemetry(IConfiguration configuration)
        {
            var exporting = Endpoint(configuration).IsSome;
            var version = Assembly
                .GetEntryAssembly()
                ?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion
                ?? "unknown";

            services
                .AddSingleton(_ => new ActivitySource(TelemetryNames.Source, version))
                .AddSingleton(_ => new GrimoireMetrics())
                .AddHostedService<TelemetryGauges>();
            if (exporting)
                services.AddHostedService<ExportHealth>();

            services
                .AddOpenTelemetry()
                .ConfigureResource(resource =>
                    resource
                        .AddService(
                            ServiceName,
                            serviceVersion: version,
                            autoGenerateServiceInstanceId: true
                        )
                        .AddAttributes([
                            new KeyValuePair<string, object>(
                                "deployment.environment.name",
                                configuration["DOTNET_ENVIRONMENT"] ?? Environments.Production
                            ),
                        ])
                )
                .WithTracing(tracing =>
                {
                    tracing
                        .SetSampler(new GrimoireSampler())
                        .AddSource(_sources)
                        .AddProcessor(new RedactingProcessor());
                    if (exporting)
                        tracing.AddOtlpExporter(Configure);
                })
                .WithMetrics(metrics =>
                {
                    metrics.AddMeter(_meters).AddFusionCacheInstrumentation();
                    if (exporting)
                        metrics.AddOtlpExporter(
                            (exporter, reader) =>
                            {
                                Configure(exporter);
                                reader
                                    .PeriodicExportingMetricReaderOptions
                                    .ExportIntervalMilliseconds = 30_000;
                            }
                        );
                });
            return services;
        }
    }

    /// <summary>Log events Serilog's sink holds, to match.</summary>
    private const int LogQueue = 20_000;

    /// <summary>
    ///     HTTP with protobuf and gzip, at the standard /v1/traces path under the endpoint. The endpoint and the auth
    ///     header come from the environment.
    /// </summary>
    private static void Configure(OtlpExporterOptions exporter)
    {
        exporter.Protocol = OtlpExportProtocol.HttpProtobuf;
        exporter.Compression = OtlpExportCompression.GZip;
        exporter.BatchExportProcessorOptions.MaxQueueSize = TraceQueue;
        exporter.BatchExportProcessorOptions.MaxExportBatchSize = 512;
        exporter.BatchExportProcessorOptions.ScheduledDelayMilliseconds = 5_000;
    }
}
