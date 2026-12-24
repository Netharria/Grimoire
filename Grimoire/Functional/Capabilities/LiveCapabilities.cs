// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Collections.Concurrent;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Settings.Enums;
using LanguageExt;
using Microsoft.Extensions.Logging;
using Unit = LanguageExt.Unit;

namespace Grimoire.Functional.Capabilities;

internal sealed class LiveTimeIO(TimeProvider timeProvider) : ITimeIO
{
    public IO<DateTimeOffset> UtcNow => IO.lift(timeProvider.GetUtcNow);
    public IO<long> Timestamp => IO.lift(timeProvider.GetTimestamp);

    public IO<TimeSpan> ElapsedSince(long timestamp) =>
        IO.lift(() => timeProvider.GetElapsedTime(timestamp));
}

internal sealed class LiveLogIO(ILoggerFactory loggerFactory) : ILogIO
{
    private readonly ConcurrentDictionary<string, ILogger> _loggers = new();

    public IO<Unit> Write(LogEntry entry) =>
        IO.lift(() =>
        {
            var logger = this._loggers.GetOrAdd(entry.Category, loggerFactory.CreateLogger);
            if (!logger.IsEnabled(entry.Level))
                return unit;
#pragma warning disable CA2254, CA1848
            logger.Log(entry.Level, entry.Exception.OrNull(), entry.Template, [.. entry.Args]);
#pragma warning restore CA2254, CA1848
            return unit;
        });
}

internal sealed class LiveGuildLogIO(GuildLog guildLog) : IGuildLogIO
{
    public IO<bool> IsLogged(GuildId guild, GuildLogType type) => guildLog.IsLogged(guild, type);

    public IO<Unit> Enqueue(GuildLogMessage message) =>
        IO.liftAsync(async env =>
        {
            await guildLog.EnqueueAsync(message, env.Token);
            return unit;
        });
}
