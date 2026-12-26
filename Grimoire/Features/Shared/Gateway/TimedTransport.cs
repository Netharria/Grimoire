// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Net.WebSockets;
using DSharpPlus.Net.Gateway;
using DSharpPlus.Net.Gateway.Compression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Grimoire.Features.Shared.Gateway;

public static class TimedTransportRegistration
{
    extension(IServiceCollection services)
    {
        /// <summary>
        ///     Wraps the registered <see cref="ITransportService" /> in a <see cref="TimedTransport" />, with the same
        ///     lifetime. Call it after anything else registers a transport.
        /// </summary>
        public IServiceCollection AddTimedTransport()
        {
            var original = services.Last(descriptor =>
                descriptor.ServiceType == typeof(ITransportService)
            );
            services.RemoveAll<ITransportService>();
            services.Add(
                new ServiceDescriptor(
                    typeof(ITransportService),
                    provider => new TimedTransport(
                        Build(provider, original),
                        provider.GetRequiredService<LiveGatewayHealthIO>(),
                        provider.GetRequiredService<TimeProvider>()
                    ),
                    original.Lifetime
                )
            );
            return services;
        }
    }

    private static ITransportService Build(
        IServiceProvider provider,
        ServiceDescriptor descriptor
    ) =>
        (ITransportService)(
            descriptor.ImplementationInstance
            ?? descriptor.ImplementationFactory?.Invoke(provider)
            ?? ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType!)
        );
}

/// <summary>
///     The gateway transport DSharpPlus reads, with the time of every frame that isn't a failure told to the gateway's
///     health.
/// </summary>
public sealed class TimedTransport(
    ITransportService inner,
    LiveGatewayHealthIO health,
    TimeProvider timeProvider
) : ITransportService
{
    /// <summary>The transport this one wraps.</summary>
    public ITransportService Inner => inner;

    public void Initialize(string loggerName, IPayloadDecompressor decompressor) =>
        inner.Initialize(loggerName, decompressor);

    public ValueTask ConnectAsync(string url, CancellationToken ct = default) =>
        inner.ConnectAsync(url, ct);

    public async ValueTask<TransportFrame> ReadAsync(CancellationToken ct = default)
    {
        var frame = await inner.ReadAsync(ct);
        if (frame.IsSuccess)
            health.Saw(timeProvider.GetUtcNow());
        return frame;
    }

    public ValueTask WriteAsync(
        ReadOnlyMemory<byte> payload,
        WebSocketMessageType messageType = WebSocketMessageType.Text
    ) => inner.WriteAsync(payload, messageType);

    public ValueTask DisconnectAsync(
        WebSocketCloseStatus closeStatus,
        CancellationToken ct = default
    ) => inner.DisconnectAsync(closeStatus, ct);

    public void Dispose() => inner.Dispose();
}
