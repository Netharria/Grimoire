// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Domain;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Helpers;
using Grimoire.Settings.Services;
using LanguageExt;
using Microsoft.Extensions.Logging;
using ZiggyCreatures.Caching.Fusion;
using Unit = LanguageExt.Unit;

namespace Grimoire.Functional.Settings;

/// <summary>
///     The live settings capability (spec 3.1): the <c>Settings</c> cache over Dapper statements. Statements run through
///     <see cref="DbCalls" />, so they get 1.3's error cases, read retry and database spans. It tags the current span
///     (the <c>settings …</c> span <c>Settings&lt;RT&gt;</c> opens) with what the cache did; through the bridge there is
///     no span and the tags are dropped.
/// </summary>
internal sealed partial class LiveSettingsIO(
    IDatabaseIO database,
    ITelemetryIO telemetry,
    IFusionCacheProvider caches,
    ILogger<LiveSettingsIO> logger) : ISettingsIO
{
    /// <summary>How many times a write re-reads and re-applies after losing a race (spec 2.2, section 2.3).</summary>
    internal const int WriteAttempts = 3;

    private readonly IFusionCache _cache = caches.GetCache(SettingsCache.Name);

    public IO<T> Read<T>(GuildId guild) where T : class, ISettingsDocument<T> =>
        IO.liftAsync(env => this.ReadCached<T>(guild, env.Token)).Bind(read => read.Match(
            Succ: value => this.Describe<T>(value.Outcome, value.Failure).Map(_ => value.Document),
            Fail: IO.fail<T>));

    public IO<Write<R>> Update<T, R>(GuildId guild, ModeratorId by, DateTimeOffset at,
        Func<T, Fin<(T Document, R Result)>> change)
        where T : class, ISettingsDocument<T> =>
        this.Attempt(guild, by, at, change, 1);

    public IO<SettingsHistory<T>> History<T>(GuildId guild, int limit) where T : class, ISettingsDocument<T>
    {
        var sql = SettingsSql.History(guild, T.Kind, limit);
        return DbCalls.Run(database, telemetry, sql, db => db.Query<SettingsSql.HistoryRow<T>>(sql))
            .Map(SettingsSql.ToHistory);
    }

    /// <summary>The latest version from the database, never the cache: a stale value must not be a write's base.</summary>
    private IO<Option<StoredDocument<T>>> Latest<T>(GuildId guild) where T : class, ISettingsDocument<T>
    {
        var sql = SettingsSql.LatestDocument(guild, T.Kind);
        return DbCalls.Run(database, telemetry, sql, db => db.QueryOptional<SettingsSql.DocumentRow<T>>(sql))
            .Map(row => row.Map(found => found.ToStored()));
    }

    private IO<Write<R>> Attempt<T, R>(GuildId guild, ModeratorId by, DateTimeOffset at,
        Func<T, Fin<(T Document, R Result)>> change, int attempt)
        where T : class, ISettingsDocument<T> =>
        this.Latest<T>(guild)
            .Bind(latest => Lift(DocumentWrite.Plan(latest, change)))
            .Bind(plan => plan switch
            {
                WritePlan<T, R>.Keep(var current) => this.Store(guild, current)
                    .Bind(_ => this.Written<R>(new Write<R>.Unchanged(), "unchanged", attempt)),
                WritePlan<T, R>.Insert(var version, var document, var result) => this.Insert(guild, by, at, version,
                        document)
                    .Bind(stored => stored
                        ? this.Store(guild, document)
                            .Bind(_ => this.Written<R>(new Write<R>.Saved(result), "saved", attempt))
                        : this.LostRace(guild, by, at, change, attempt)),
                _ => throw new InvariantViolationException()
            });

    private IO<bool> Insert<T>(GuildId guild, ModeratorId by, DateTimeOffset at, int version, T document)
        where T : class, ISettingsDocument<T>
    {
        var sql = SettingsSql.InsertNextVersion(guild, T.Kind, version - 1, document, by, at);
        return DbCalls.Run(database, telemetry, sql, db => db.Execute(sql)).Map(rows => rows == 1);
    }

    private IO<Write<R>> LostRace<T, R>(GuildId guild, ModeratorId by, DateTimeOffset at,
        Func<T, Fin<(T Document, R Result)>> change, int attempt)
        where T : class, ISettingsDocument<T> =>
        attempt < WriteAttempts
            ? telemetry.Event(TelemetryNames.ConflictEvent, Tags.Of((TelemetryNames.Attempt, attempt)))
                .Bind(_ => this.Attempt(guild, by, at, change, attempt + 1))
            : IO.fail<Write<R>>(new Unavailable($"The {T.Kind} settings kept changing while they were being saved."));

    private IO<Write<R>> Written<R>(Write<R> write, string outcome, int attempts) =>
        telemetry.Tag(Tags.Of((TelemetryNames.SettingsWrite, outcome), (TelemetryNames.SettingsAttempts, attempts)))
            .Map(_ => write);

    /// <summary>Write-through (OQ-1): the next read is a hit, and fail-safe has the new value to fall back on.</summary>
    private IO<Unit> Store<T>(GuildId guild, T document) where T : class, ISettingsDocument<T> =>
        IO.liftAsync(async env =>
        {
            await this._cache.SetAsync(SettingsCache.Document(T.Kind, guild), document, token: env.Token);
            return unit;
        });

    /// <summary>
    ///     Reads through the cache. The load runs inside FusionCache's factory as a task, so its error is thrown out as
    ///     its <c>ErrorException</c> and turned back here: a cold-cache outage stays <c>Unavailable</c>. When the load
    ///     fails or is slow and a stale value exists, FusionCache's fail-safe returns that value instead.
    /// </summary>
    private async Task<Fin<CachedRead<T>>> ReadCached<T>(GuildId guild, CancellationToken token)
        where T : class, ISettingsDocument<T>
    {
        var load = new LoadState();
        try
        {
            var document = await this._cache.GetOrSetAsync<T>(SettingsCache.Document(T.Kind, guild),
                async (_, factoryToken) =>
                {
                    load.Started();
                    using var linkedEnvIO = LinkedEnvIO.To(factoryToken);
                    var envIO = linkedEnvIO.Env;
                    try
                    {
                        var loaded = await this.Latest<T>(guild).RunAsync(envIO);
                        load.Completed();
                        return loaded.Map(stored => stored.Document).IfNone(T.Empty);
                    }
                    catch (Exception ex)
                    {
                        load.Failed(ToError(ex, factoryToken));
                        throw;
                    }
                }, token: token);
            return new CachedRead<T>(document, load.Outcome, load.Failure);
        }
        catch (Exception ex)
        {
            return ToError(ex, token);
        }
    }

    /// <summary>Tags the span with what the cache did; a stale read is also an event, a count and a log line.</summary>
    private IO<Unit> Describe<T>(CacheOutcome outcome, Option<Error> failure) where T : class, ISettingsDocument<T>
    {
        var tagged = telemetry.Tag(Tags.Of((TelemetryNames.SettingsCache, outcome.ToString().ToLowerInvariant())));
        if (outcome is not CacheOutcome.Stale)
            return tagged;
        // A load cut short by the soft timeout has no error: it was slow, and it finishes in the background.
        var failed = failure.Map(error => TelemetryTags.Of(error)).IfNone(Tags.Of((TelemetryNames.ErrorType, "slow")));
        // Bounded: a typed exception's error type when there is one, otherwise the outcome case (Unavailable, Defect).
        var errorType = failed.Find(TelemetryNames.ErrorType)
            .IfNone(() => failed.Find(TelemetryNames.Outcome).IfNone(nameof(Unavailable)));
        return tagged
            .Bind(_ => telemetry.Event(TelemetryNames.FailSafeEvent, failed))
            .Bind(_ => telemetry.Count(Counter.SettingsStale, Tags.Of(
                (TelemetryNames.SettingsDocument, T.Kind.ToString()),
                (TelemetryNames.ErrorType, errorType))))
            .Bind(_ => IO.lift(() =>
            {
                failure.Iter(error => LogStale(logger, error.IsExceptional ? LogLevel.Error : LogLevel.Warning,
                    T.Kind, error.ToException()));
                return unit;
            }));
    }

    internal static Error ToError(Exception exception, CancellationToken token) => exception switch
    {
        ErrorException error => error.ToError(),
        OperationCanceledException when token.IsCancellationRequested => Errors.Cancelled,
        _ => Error.New(exception)
    };

    private static IO<A> Lift<A>(Fin<A> result) => result.Match(Succ: IO.pure, Fail: IO.fail<A>);

    [LoggerMessage("The {Document} settings could not be loaded, so the last good version was used")]
    private static partial void LogStale(ILogger logger, LogLevel level, SettingsDocument document, Exception exception);

    private sealed record CachedRead<T>(T Document, CacheOutcome Outcome, Option<Error> Failure);

    /// <summary>
    ///     What the factory did during one read. A factory that started and didn't finish, while a value was still
    ///     returned, was cut short by the soft timeout: the value is stale and the load goes on in the background.
    /// </summary>
    private sealed class LoadState
    {
        private int _state;
        private Error? _failure;

        public CacheOutcome Outcome => Volatile.Read(ref this._state) switch
        {
            0 => CacheOutcome.Hit,
            2 => CacheOutcome.Miss,
            _ => CacheOutcome.Stale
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
    Stale
}
