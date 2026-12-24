// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Threading.Channels;
using Grimoire.Functional.Capabilities;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using Channel = System.Threading.Channels.Channel;

namespace Grimoire.Features.Shared.GuildLog;

/// <summary>
///     The queue features send guild log messages to. <see cref="GuildLogPublisher" /> reads it and posts each message
///     to its log channel. Register this as a singleton and the publisher as a hosted service.
/// </summary>
/// <remarks>
///     <see cref="IsLogged" /> says whether anyone will see a log; <c>GuildLogs&lt;RT&gt;.Post</c> builds one only
///     then.
/// </remarks>
public sealed class GuildLog(ISettingsIO settings)
{
    private const int QueueCapacity = 1024;

    private readonly Channel<QueuedLog> _channel = Channel.CreateBounded<QueuedLog>(
        new BoundedChannelOptions(QueueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        }
    );

    private int _pendingCount;

    internal ChannelReader<QueuedLog> Reader => this._channel.Reader;

    /// <summary>How many posts are waiting, for the <c>grimoire.guildlog.queue.depth</c> gauge.</summary>
    internal int QueuedCount => this._channel.Reader.Count;

    /// <summary>How many posts are queued or being posted: queued and not yet <see cref="Finished" />.</summary>
    internal int PendingCount => Volatile.Read(ref this._pendingCount);

    /// <summary>
    ///     Queues a finished message with the context of the current span, which the publisher's span links to.
    /// </summary>
    public async ValueTask EnqueueAsync(
        GuildLogMessage message,
        CancellationToken cancellationToken = default
    )
    {
        var queued = new QueuedLog(message, Activity.Current?.Context);
        Interlocked.Increment(ref this._pendingCount);
        try
        {
            await this._channel.Writer.WriteAsync(queued, cancellationToken);
        }
        catch
        {
            Interlocked.Decrement(ref this._pendingCount);
            throw;
        }
    }

    /// <summary>The publisher has finished with one post, whatever became of it.</summary>
    internal void Finished() => Interlocked.Decrement(ref this._pendingCount);

    /// <summary>
    ///     Whether a log of this type would be posted: its module is on and it has a channel. Both are cache hits. A
    ///     failed settings lookup counts as no.
    /// </summary>
    public IO<bool> IsLogged(GuildId guildId, GuildLogType type) =>
        this.IsEnabled(guildId, type.GetLogTypeModule())
            .Bind(enabled =>
                enabled
                    ? LogChannelDocument
                        .Read(type, new SettingsReader(settings, guildId))
                        .Map(channel => channel.IsSome)
                    : IO.pure(false)
            )
            .Catch(error => !error.Is(Errors.Cancelled), _ => IO.pure(false))
            .As();

    private IO<bool> IsEnabled(GuildId guild, Module module) =>
        module is Module.General
            ? IO.pure(true)
            : settings.Read<ModuleStates>(guild).Map(modules => modules.IsEnabled(module));

    /// <summary>
    ///     Rejects further messages. The publisher calls this when the host stops. Messages still queued at that
    ///     point are not posted.
    /// </summary>
    internal void Complete() => this._channel.Writer.TryComplete();
}

/// <summary>A queued post and the span context it was queued from, if any.</summary>
internal readonly record struct QueuedLog(GuildLogMessage Message, ActivityContext? Origin);

/// <summary>A log's channel straight from <see cref="ISettingsIO" />, for the queue's gate.</summary>
file readonly struct SettingsReader(ISettingsIO settings, GuildId guild)
    : ILogChannelReader<IO<Option<ChannelId>>>
{
    public IO<Option<ChannelId>> Read<T>(GuildLogType type)
        where T : class, ILogChannelDocument<T> =>
        settings.Read<T>(guild).Map(document => Optional(document.LogChannel(type)));

    public IO<Option<ChannelId>> Fail(Error error) => IO.fail<Option<ChannelId>>(error);
}
