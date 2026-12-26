// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using DSharpPlus;
using DSharpPlus.Clients;
using DSharpPlus.EventArgs;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Grimoire.IntegrationTests;

/// <summary>
///     The test host's event dispatcher. It runs the registered handlers as DSharpPlus's
///     <see cref="DefaultEventDispatcher" /> does, one scope per event and errors to the client's error handler, and
///     also keeps each event's handlers as a task until they finish, which <see cref="GrimoireTestBot.SettleAsync" />
///     waits for. Event waiters and collectors are served by a <see cref="DefaultEventDispatcher" /> with no
///     handlers. An unknown gateway event named <see cref="MarkerEvent" /> runs no handler: it completes the marker
///     it carries.
/// </summary>
internal sealed class TrackingEventDispatcher : IEventDispatcher, IDisposable
{
    /// <summary>The gateway event name of a settle marker. Its data is <c>{ "id": n }</c>.</summary>
    public const string MarkerEvent = "GRIMOIRE_TEST_SETTLE";

    private readonly IClientErrorHandler _errorHandler;
    private readonly EventHandlerCollection _handlers;
    private readonly ConcurrentDictionary<long, TaskCompletionSource> _markers = new();
    private readonly ConcurrentDictionary<long, Task> _running = new();

    private readonly IServiceProvider _services;
    private readonly DefaultEventDispatcher _waiters;
    private long _dispatchCount;
    private bool _disposed;
    private long _markerCount;

    public TrackingEventDispatcher(
        IServiceProvider services,
        IOptions<EventHandlerCollection> handlers,
        IClientErrorHandler errorHandler,
        ILogger<IEventDispatcher> logger,
        IMemoryCache cache
    )
    {
        this._services = services;
        this._handlers = handlers.Value;
        this._errorHandler = errorHandler;
        this._waiters = new DefaultEventDispatcher(
            services,
            Options.Create(new EventHandlerCollection()),
            errorHandler,
            logger,
            cache
        );
    }

    /// <summary>The handler runs dispatched so far that haven't finished.</summary>
    public Task[] Running => [.. this._running.Values];

    public void Dispose()
    {
        if (this._disposed)
            return;
        this._disposed = true;
        this._waiters.Dispose();
    }

    public ValueTask DispatchAsync<T>(DiscordClient client, T eventArgs)
        where T : DiscordEventArgs
    {
        if (this._disposed)
            return ValueTask.CompletedTask;

        if (eventArgs is UnknownEventArgs { EventName: MarkerEvent } marker)
        {
            var id = JsonNode.Parse(marker.Json)!["id"]!.GetValue<long>();
            if (this._markers.TryRemove(id, out var dispatched))
                dispatched.TrySetResult();
            return ValueTask.CompletedTask;
        }

        _ = this._waiters.DispatchAsync(client, eventArgs).AsTask();

        IReadOnlyList<object> handlers =
        [
            .. this._handlers[typeof(DiscordEventArgs)],
            .. this._handlers[typeof(T)],
        ];
        if (handlers.Count == 0)
            return ValueTask.CompletedTask;

        IServiceScope scope;
        try
        {
            scope = this._services.CreateScope();
        }
        catch (ObjectDisposedException)
        {
            return ValueTask.CompletedTask;
        }

        var run = Interlocked.Increment(ref this._dispatchCount);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        this._running[run] = finished.Task;
        _ = this.RunAsync(client, eventArgs, handlers, scope)
            .ContinueWith(
                _ =>
                {
                    this._running.TryRemove(run, out var _);
                    finished.TrySetResult();
                },
                TaskScheduler.Default
            );

        return ValueTask.CompletedTask;
    }

    public EventWaiter<T> CreateEventWaiter<T>(Func<T, bool> condition, TimeSpan timeout)
        where T : DiscordEventArgs => this._waiters.CreateEventWaiter(condition, timeout);

    public EventCollector<T> CreateEventCollector<T>(Func<T, bool> condition, TimeSpan timeout)
        where T : DiscordEventArgs => this._waiters.CreateEventCollector(condition, timeout);

    /// <summary>
    ///     A new marker id and the task that completes when the marker with that id is dispatched.
    /// </summary>
    public (long Id, Task Dispatched) NewMarker()
    {
        var id = Interlocked.Increment(ref this._markerCount);
        var dispatched = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        this._markers[id] = dispatched;
        return (id, dispatched.Task);
    }

    private async Task RunAsync<T>(
        DiscordClient client,
        T eventArgs,
        IReadOnlyList<object> handlers,
        IServiceScope scope
    )
        where T : DiscordEventArgs
    {
        try
        {
            await Task.WhenAll(
                handlers.Select(async handler =>
                {
                    try
                    {
                        await ((Func<DiscordClient, T, IServiceProvider, Task>)handler)(
                            client,
                            eventArgs,
                            scope.ServiceProvider
                        );
                    }
                    catch (Exception e)
                    {
                        await this._errorHandler.HandleEventHandlerError(
                            typeof(T).ToString(),
                            e,
                            (Delegate)handler,
                            client,
                            eventArgs
                        );
                    }
                })
            );
        }
        finally
        {
            scope.Dispose();
        }
    }
}
