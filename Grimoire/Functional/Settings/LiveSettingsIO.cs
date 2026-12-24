// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Collections.Concurrent;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using Microsoft.Extensions.Logging;
using ZiggyCreatures.Caching.Fusion;
using Unit = LanguageExt.Unit;

namespace Grimoire.Functional.Settings;

/// <summary>
///     The live settings capability: the <c>Settings</c> cache over Dapper statements. Statements run through
///     <see cref="DbCalls" />, with the database's error cases, read retry and spans. It tags the current span
///     (the <c>settings …</c> span <c>Settings&lt;RT&gt;</c> opens) with what the cache did. The cache holds each document
///     with its version, and a read reloads a cached
///     version older than the newest one this process wrote.
/// </summary>
internal sealed partial class LiveSettingsIO(
    IDatabaseIO database,
    ITelemetryIO telemetry,
    IFusionCacheProvider caches,
    ILogger<LiveSettingsIO> logger
) : ISettingsIO
{
    /// <summary>How many times a read reloads a cached version older than the newest one written.</summary>
    internal const int ReadAttempts = 3;

    public IO<T> Read<T>(GuildId guild)
        where T : class, ISettingsDocument<T> =>
        IO.liftAsync(env => this.ReadCached<T>(guild, env.Token))
            .Bind(read =>
                read.Match(
                    value =>
                        this.Describe<T>(value.Outcome, value.Failure)
                            .Map(_ => value.Stored.Document),
                    IO.fail<T>
                )
            );

    private readonly IFusionCache _cache = caches.GetCache(SettingsCache.Name);

    /// <summary>The newest version this process wrote or kept, by cache key.</summary>
    private readonly ConcurrentDictionary<string, int> _newest = new();

    public IO<Write<R>> Update<T, R>(
        GuildId guild,
        ModeratorId by,
        DateTimeOffset at,
        Func<T, Fin<(T Document, R Result)>> change
    )
        where T : class, ISettingsDocument<T> => this.Attempt(guild, by, at, change, 1);

    private IO<Write<R>> Attempt<T, R>(
        GuildId guild,
        ModeratorId by,
        DateTimeOffset at,
        Func<T, Fin<(T Document, R Result)>> change,
        int attempt
    )
        where T : class, ISettingsDocument<T> =>
        this.Latest<T>(guild)
            .Bind(latest =>
                Lift(DocumentWrite.Plan(latest, change))
                    .Bind(plan => this.Carry(guild, by, at, change, attempt, latest, plan))
            );

    /// <summary>A plan carried out: a kept document is cached as it is; an insert is stored, or retried when it lost a race.</summary>
    private IO<Write<R>> Carry<T, R>(
        GuildId guild,
        ModeratorId by,
        DateTimeOffset at,
        Func<T, Fin<(T Document, R Result)>> change,
        int attempt,
        Option<StoredDocument<T>> latest,
        WritePlan<T, R> plan
    )
        where T : class, ISettingsDocument<T> =>
        plan switch
        {
            WritePlan<T, R>.Keep(var current) => this.Store(
                    guild,
                    new StoredDocument<T>(latest.Map(stored => stored.Version).IfNone(0), current)
                )
                .Bind(_ => this.Written(new Write<R>.Unchanged(), "unchanged", attempt)),
            WritePlan<T, R>.Insert(var version, var document, var result) => this.Insert(
                    guild,
                    by,
                    at,
                    version,
                    document
                )
                .Bind(stored =>
                    stored
                        ? this.Store(guild, new StoredDocument<T>(version, document))
                            .Bind(_ => this.Written(new Write<R>.Saved(result), "saved", attempt))
                        : this.LostRace(guild, by, at, change, attempt)
                ),
        };

    public IO<SettingsHistory<T>> History<T>(GuildId guild, int limit)
        where T : class, ISettingsDocument<T>
    {
        var sql = SettingsSql.History(guild, T.Kind, limit);
        return DbCalls
            .Run(database, telemetry, sql, db => db.Query<SettingsSql.HistoryRow<T>>(sql))
            .Map(SettingsSql.ToHistory);
    }

    /// <summary>The latest version from the database, never the cache: a write's base.</summary>
    private IO<Option<StoredDocument<T>>> Latest<T>(GuildId guild)
        where T : class, ISettingsDocument<T>
    {
        var sql = SettingsSql.LatestDocument(guild, T.Kind);
        return DbCalls
            .Run(database, telemetry, sql, db => db.QueryOptional<SettingsSql.DocumentRow<T>>(sql))
            .Map(row => row.Map(found => found.ToStored()));
    }

    private static IO<A> Lift<A>(Fin<A> result) => result.Match(IO.pure, IO.fail<A>);

    private IO<bool> Insert<T>(
        GuildId guild,
        ModeratorId by,
        DateTimeOffset at,
        int version,
        T document
    )
        where T : class, ISettingsDocument<T>
    {
        var sql = SettingsSql.InsertNextVersion(guild, T.Kind, version - 1, document, by, at);
        return DbCalls.Run(database, telemetry, sql, db => db.Execute(sql)).Map(rows => rows == 1);
    }

    /// <summary>
    ///     Write-through: records the version as the newest written, then stores the document in the cache.
    /// </summary>
    private IO<Unit> Store<T>(GuildId guild, StoredDocument<T> stored)
        where T : class, ISettingsDocument<T> =>
        IO.liftAsync(async env =>
        {
            var key = SettingsCache.Document(T.Kind, guild);
            this._newest.AddOrUpdate(key, stored.Version, (_, known) =>
                Math.Max(known, stored.Version)
            );
            await this._cache.SetAsync(key, stored, token: env.Token);
            return unit;
        });

    private IO<Write<R>> Written<R>(Write<R> write, string outcome, int attempts) =>
        telemetry
            .Tag(
                Tags.Of(
                    (TelemetryNames.SettingsWrite, outcome),
                    (TelemetryNames.SettingsAttempts, attempts)
                )
            )
            .Map(_ => write);

    private IO<Write<R>> LostRace<T, R>(
        GuildId guild,
        ModeratorId by,
        DateTimeOffset at,
        Func<T, Fin<(T Document, R Result)>> change,
        int attempt
    )
        where T : class, ISettingsDocument<T> =>
        attempt < WriteAttempts
            ? telemetry
                .Event(TelemetryNames.ConflictEvent, Tags.Of((TelemetryNames.Attempt, attempt)))
                .Bind(_ => this.Attempt(guild, by, at, change, attempt + 1))
            : IO.fail<Write<R>>(
                new Unavailable($"The {T.Kind} settings kept changing while they were being saved.")
            );

    /// <summary>
    ///     Reads through the cache. A failed load returns its own error: a cold-cache outage stays
    ///     <c>Unavailable</c>. When the load fails or is slow and a stale value exists, FusionCache's fail-safe returns
    ///     that value instead. A cached version older than the newest one written is expired and read again, at most
    ///     <see cref="ReadAttempts" /> times in all; the last read is returned whatever its version.
    /// </summary>
    private async Task<Fin<CachedRead<T>>> ReadCached<T>(GuildId guild, CancellationToken token)
        where T : class, ISettingsDocument<T>
    {
        var key = SettingsCache.Document(T.Kind, guild);
        try
        {
            var read = await this.ReadThrough<T>(guild, key, token);
            for (
                var attempt = 1;
                attempt < ReadAttempts && this.IsBehind(key, read.Stored);
                attempt++
            )
            {
                await this._cache.ExpireAsync(key, token: token);
                read = await this.ReadThrough<T>(guild, key, token);
            }

            return read;
        }
        catch (Exception ex)
        {
            return ToError(ex, token);
        }
    }

    /// <summary>How many times a write is attempted in all, re-reading and re-applying after each lost race.</summary>
    internal const int WriteAttempts = 3;

    private async Task<CachedRead<T>> ReadThrough<T>(
        GuildId guild,
        string key,
        CancellationToken token
    )
        where T : class, ISettingsDocument<T>
    {
        var load = new LoadState();
        var stored = await this._cache.GetOrSetAsync<StoredDocument<T>>(
            key,
            async (_, factoryToken) =>
            {
                load.Started();
                using var linkedEnvIO = LinkedEnvIO.To(factoryToken);
                var envIO = linkedEnvIO.Env;
                try
                {
                    var loaded = await telemetry
                        .Span(
                            Operation.Settings(T.Kind, SettingsAction.Read, guild),
                            this.Latest<T>(guild),
                            _ => SpanResult.Succeeded()
                        )
                        .RunAsync(envIO);
                    load.Completed();
                    return loaded.IfNone(() => new StoredDocument<T>(0, T.Empty));
                }
                catch (Exception ex)
                {
                    load.Failed(ToError(ex, factoryToken));
                    throw;
                }
            },
            token: token
        );
        return new CachedRead<T>(stored, load.Outcome, load.Failure);
    }

    /// <summary>
    ///     Counts the read by what the cache did; a stale read is also an event on the current span, a count and a log
    ///     line. A stale read
    ///     with no error was cut short by the soft timeout, and its error type is <c>slow</c>. The count's error type
    ///     is a typed exception's error type when there is one, otherwise the outcome case.
    /// </summary>
    private IO<Unit> Describe<T>(CacheOutcome outcome, Option<Error> failure)
        where T : class, ISettingsDocument<T>
    {
        var tagged = telemetry.Count(
            Counter.SettingsReads,
            Tags.Of(
                (TelemetryNames.SettingsDocument, T.Kind.ToString()),
                (TelemetryNames.SettingsCache, Label(outcome))
            )
        );
        if (outcome is not CacheOutcome.Stale)
            return tagged;
        var failed = failure
            .Map(error => TelemetryTags.Of(error))
            .IfNone(Tags.Of((TelemetryNames.ErrorType, "slow")));
        var errorType = failed
            .Find(TelemetryNames.ErrorType)
            .IfNone(() => failed.Find(TelemetryNames.Outcome).IfNone(nameof(Unavailable)));
        return tagged
            .Bind(_ =>
                telemetry.Event(
                    TelemetryNames.FailSafeEvent,
                    failed.Add(TelemetryNames.SettingsDocument, T.Kind.ToString())
                )
            )
            .Bind(_ =>
                telemetry.Count(
                    Counter.SettingsStale,
                    Tags.Of(
                        (TelemetryNames.SettingsDocument, T.Kind.ToString()),
                        (TelemetryNames.ErrorType, errorType)
                    )
                )
            )
            .Bind(_ =>
                IO.lift(() =>
                {
                    failure.Iter(error => LogStaleRead(logger, T.Kind, error));
                    return unit;
                })
            );
    }

    private static string Label(CacheOutcome outcome) =>
        outcome switch
        {
            CacheOutcome.Hit => "hit",
            CacheOutcome.Miss => "miss",
            CacheOutcome.Stale => "stale",
            _ => "unknown",
        };

    internal static Error ToError(Exception exception, CancellationToken token) =>
        exception switch
        {
            ErrorException error => error.ToError(),
            OperationCanceledException when token.IsCancellationRequested => Errors.Cancelled,
            _ => Error.New(exception),
        };

    private bool IsBehind<T>(string key, StoredDocument<T> stored) =>
        this._newest.TryGetValue(key, out var newest) && stored.Version < newest;

    private static void LogStaleRead(ILogger logger, SettingsDocument document, Error error)
    {
        var level = error.IsExceptional ? LogLevel.Error : LogLevel.Warning;
        if (logger.IsEnabled(level))
#pragma warning disable CA1873
            LogStale(logger, level, document, error.ToException());
#pragma warning restore CA1873
    }

    [LoggerMessage(
        "The {Document} settings could not be loaded, so the last good version was used"
    )]
    private static partial void LogStale(
        ILogger logger,
        LogLevel level,
        SettingsDocument document,
        Exception exception
    );

    private sealed record CachedRead<T>(
        StoredDocument<T> Stored,
        CacheOutcome Outcome,
        Option<Error> Failure
    );

    /// <summary>
    ///     What the factory did during one read. A factory that started and didn't finish, while a value was still
    ///     returned, was cut short by the soft timeout: the value is stale and the load goes on in the background.
    /// </summary>
    private sealed class LoadState
    {
        private Error? _failure;
        private int _state;

        public CacheOutcome Outcome =>
            Volatile.Read(ref this._state) switch
            {
                0 => CacheOutcome.Hit,
                2 => CacheOutcome.Miss,
                _ => CacheOutcome.Stale,
            };

        public Option<Error> Failure => Optional(this._failure);

        public void Started() => Volatile.Write(ref this._state, 1);

        public void Completed() => Interlocked.CompareExchange(ref this._state, 2, 1);

        public void Failed(Error error)
        {
            this._failure = error;
            Volatile.Write(ref this._state, 3);
        }
    }
}

/// <summary>What the cache did for one read: the <c>grimoire.settings.cache</c> tag.</summary>
internal enum CacheOutcome
{
    Hit,
    Miss,
    Stale,
}
