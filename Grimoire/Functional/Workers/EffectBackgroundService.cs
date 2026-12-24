// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using Microsoft.Extensions.Hosting;
using Unit = LanguageExt.Unit;

namespace Grimoire.Functional.Workers;

/// <summary>
///     The worker boundary. A worker's work is one <c>Eff</c> tick, repeated on a <see cref="Schedule" />. A failed
///     tick is reported and absorbed so the next one still runs; a failed item never stops the others and is never
///     dropped.
/// </summary>
/// <remarks>
///     All state (consecutive failures, item backoff, the summary counts) is one immutable
///     <see cref="WorkerState" /> in an <see cref="Atom{A}" />. Logs go under the worker's own category. The first
///     tick waits a random delay of up to one interval.
/// </remarks>
public abstract class EffectBackgroundService : BackgroundService
{
    private readonly GrimoireEnv _env;
    private readonly TimeSpan _interval;
    private readonly Atom<WorkerState> _state = Atom(WorkerState.Initial);

    protected EffectBackgroundService(GrimoireEnv env, TimeSpan interval)
    {
        this._env = env;
        this._interval = interval;
        this.Items = new Items(this._state, this.TaskName, this.Category);
    }

    /// <summary>The worker's current state, for tests.</summary>
    internal WorkerState State => this._state.Value;

    protected Items Items { get; }

    /// <summary>
    ///     The tick inside its root span, with any failure reported, inside the span too, and turned into success so
    ///     the schedule keeps going. A failure during shutdown is not reported, and ends the schedule. The span ends
    ///     with the tick's own result and the items it attempted.
    /// </summary>
    private Eff<GrimoireRuntime, Unit> Supervised() =>
        from start in Clock<GrimoireRuntime>.Timestamp
        from traced in Telemetry<GrimoireRuntime>.Span(
            Operation.WorkerTick(this.TaskName),
            this.TracedTick(),
            tick =>
                tick.Result.Match(
                    _ => SpanResult.Succeeded(),
                    error => SpanResult.OfError(error, tick.ShuttingDown)
                )
        )
        from elapsed in Clock<GrimoireRuntime>.ElapsedSince(start)
        from _ in Effect.When(
            traced.Result.IsFail && traced.ShuttingDown,
            Eff<GrimoireRuntime, Unit>.Fail(
                traced.Result.Match(_ => Errors.Cancelled, error => error)
            )
        )
        from now in Clock<GrimoireRuntime>.UtcNow
        from __ in this.RecordRun(elapsed, traced.Result.IsFail, now)
        select unit;

    private string TaskName => this.GetType().Name;
    private string Category => this.GetType().FullName ?? this.TaskName;

    /// <summary>Runs an effect outside the schedule, unsupervised: the caller handles its result.</summary>
    protected async Task<Fin<A>> RunAsync<A>(
        Eff<GrimoireRuntime, A> effect,
        CancellationToken cancellationToken
    )
    {
        using var linkedEnvIO = LinkedEnvIO.To(cancellationToken);
        return await effect.RunAsync(new GrimoireRuntime(this._env), linkedEnvIO.Env);
    }

    /// <summary>Runs one supervised tick now, as the schedule would. The integration tests drive workers this way.</summary>
    internal async Task RunTickAsync(CancellationToken cancellationToken)
    {
        using var linkedEnvIO = LinkedEnvIO.To(cancellationToken);
        var envIO = linkedEnvIO.Env;
        await this.Supervised().RunAsync(new GrimoireRuntime(this._env), envIO);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = TimeSpan.FromTicks(Random.Shared.NextInt64(0, this._interval.Ticks));
        using var linkedEnvIO = LinkedEnvIO.To(stoppingToken);
        var envIO = linkedEnvIO.Env;
        var runtime = new GrimoireRuntime(this._env);
        await Log<GrimoireRuntime>
            .Information(
                this.Category,
                "Starting Background task {TaskName} with delay {TimeSpan}",
                this.TaskName,
                delay
            )
            .RunAsync(runtime, envIO);

        try
        {
            await Task.Delay(delay, stoppingToken);
            await repeat(Schedule.spaced(this._interval), this.Supervised())
                .As()
                .RunAsync(runtime, envIO);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private Eff<GrimoireRuntime, TickResult> TracedTick() =>
        from _ in this.Items.Begin()
        from result in Boundary<GrimoireRuntime>.Attempt(
            Eff<GrimoireRuntime, Unit>.Pure(unit).Bind(_ => this.Tick())
        )
        from shuttingDown in Boundary<GrimoireRuntime>.ShuttingDown
        from __ in result.Match(
            _ => this.Swap(state => state.TickSucceeded()).Map(_ => unit),
            error => shuttingDown ? Effect.Done<GrimoireRuntime>() : this.ReportTickFailure(error)
        )
        from attempted in this.Items.Attempted
        from ___ in Telemetry<GrimoireRuntime>.Tag(Tags.Of((TelemetryNames.WorkerItems, attempted)))
        select new TickResult(result, shuttingDown);

    /// <summary>One run of the work, built fresh each tick. Run each item through <see cref="Items" />.</summary>
    protected abstract Eff<GrimoireRuntime, Unit> Tick();

    private Eff<GrimoireRuntime, WorkerState> Swap(Func<WorkerState, WorkerState> change) =>
        Eff<GrimoireRuntime, WorkerState>.Lift(() => this._state.Swap(change));

    private Eff<GrimoireRuntime, Unit> RecordRun(TimeSpan elapsed, bool failed, DateTimeOffset now)
    {
        var (stats, summary) = this._state.Value.Stats.Record(elapsed, failed, now);
        return from _ in this.Swap(state => state with { Stats = stats })
            from __ in Effect.ForSome(summary, this.LogSummary)
            select unit;
    }

    private Eff<GrimoireRuntime, Unit> ReportTickFailure(Error error) =>
        from errorId in Telemetry<GrimoireRuntime>.ErrorId
        from state in this.Swap(current => current.TickFailed())
        let outcome = Outcome.Classify(error, false)
        from _ in Log<GrimoireRuntime>.Error(
            this.Category,
            Boundary<GrimoireRuntime>.ExceptionOf(error),
            "Exception was thrown when running background task {TaskName} (consecutive failures: "
                + "{ConsecutiveFailures}). Message: ({Message})",
            this.TaskName,
            state.ConsecutiveFailures,
            error.Messages
        )
        from __ in Alerts<GrimoireRuntime>.Send(
            new Alert
            {
                Severity = WorkerState.SeverityFor(state.ConsecutiveFailures, outcome),
                Type = AlertType.BackgroundTaskFailure,
                Discriminator = this.TaskName,
                Message =
                    $"{this.TaskName} failed {state.ConsecutiveFailures} time(s) in a row [Id `{errorId}`]: "
                    + error.Messages,
                Exception = Boundary<GrimoireRuntime>.ExceptionOf(error),
                TraceId = errorId,
            }
        )
        select unit;

    private Eff<GrimoireRuntime, Unit> LogSummary(RunSummary summary) =>
        Log<GrimoireRuntime>.Information(
            this.Category,
            "Background task {TaskName} summary: {Runs} runs, {Failures} failures, avg {AvgMs}ms, max {MaxMs}ms, "
                + "working set {WorkingSetMb}MB, managed heap {HeapMb}MB, gen2 collections {Gen2Collections}",
            this.TaskName,
            summary.Runs,
            summary.Failures,
            (long)summary.Average.TotalMilliseconds,
            (long)summary.Max.TotalMilliseconds,
            Environment.WorkingSet / (1024 * 1024),
            GC.GetTotalMemory(false) / (1024 * 1024),
            GC.CollectionCount(2)
        );

    private sealed record TickResult(Fin<Unit> Result, bool ShuttingDown);
}

/// <summary>Runs a worker's items one by one, each with its own backoff, sharing the worker's state.</summary>
public sealed class Items
{
    private readonly Atom<int> _attempted = Atom(0);
    private readonly string _category;
    private readonly Atom<WorkerState> _state;
    private readonly string _taskName;

    internal Items(Atom<WorkerState> state, string taskName, string category)
    {
        this._state = state;
        this._taskName = taskName;
        this._category = category;
    }

    internal Eff<GrimoireRuntime, int> Attempted =>
        Eff<GrimoireRuntime, int>.Lift(() => this._attempted.Value);

    /// <summary>Starts a tick's count of attempted items, for its span's <c>grimoire.worker.items</c>.</summary>
    internal Eff<GrimoireRuntime, Unit> Begin() =>
        Eff<GrimoireRuntime, Unit>.Lift(() =>
        {
            this._attempted.Swap(_ => 0);
            return unit;
        });

    /// <summary>One more item attempted this tick.</summary>
    private Eff<GrimoireRuntime, int> CountAttempt =>
        Eff<GrimoireRuntime, int>.Lift(() => this._attempted.Swap(count => count + 1));

    /// <summary>
    ///     Runs <paramref name="work" /> for one item unless its backoff says wait. A failure is recorded and reported,
    ///     and the next item still runs, except an outage (<c>Unavailable</c>) or shutdown: those fail the tick, and an
    ///     outage doesn't count against the item. A <c>Forbidden</c> failure is logged but sends no alert.
    ///     <paramref name="key" /> must be the same on every tick.
    /// </summary>
    public Eff<GrimoireRuntime, Unit> Item(string key, Eff<GrimoireRuntime, Unit> work) =>
        from now in Clock<GrimoireRuntime>.UtcNow
        from _ in Effect.When(
            this._state.Value.Backoff.ShouldAttempt(key, now),
            this.Attempt(key, work, now)
        )
        select unit;

    /// <summary>The work inside its item span; the span counts <c>grimoire.worker.items</c> by outcome.</summary>
    private Eff<GrimoireRuntime, Unit> Attempt(
        string key,
        Eff<GrimoireRuntime, Unit> work,
        DateTimeOffset now
    ) =>
        from counted in this.CountAttempt
        from result in Boundary<GrimoireRuntime>.Attempt(
            Telemetry<GrimoireRuntime>.Span(
                Operation.WorkerItem(this._taskName, key),
                Eff<GrimoireRuntime, Unit>.Pure(unit).Bind(_ => work)
            )
        )
        from shuttingDown in Boundary<GrimoireRuntime>.ShuttingDown
        from _ in result.Match(
            _ => this.Swap(state => state with { Backoff = state.Backoff.Succeeded(key) }),
            error =>
                Outcome.Classify(error, shuttingDown) switch
                {
                    CommandOutcome.Unavailable or CommandOutcome.Cancelled => Eff<
                        GrimoireRuntime,
                        Unit
                    >.Fail(error),
                    var outcome => this.ItemFailed(key, error, outcome, now),
                }
        )
        select unit;

    private Eff<GrimoireRuntime, Unit> Swap(Func<WorkerState, WorkerState> change) =>
        Eff<GrimoireRuntime, Unit>.Lift(() =>
        {
            this._state.Swap(change);
            return unit;
        });

    private Eff<GrimoireRuntime, Unit> ItemFailed(
        string key,
        Error error,
        CommandOutcome outcome,
        DateTimeOffset now
    ) =>
        from _ in this.Swap(state => state with { Backoff = state.Backoff.Failed(key, now) })
        from errorId in Telemetry<GrimoireRuntime>.ErrorId
        from __ in Log<GrimoireRuntime>.Warning(
            this._category,
            Boundary<GrimoireRuntime>.ExceptionOf(error),
            "Background task {TaskName} could not process {Item} ({Outcome}): {Reason}",
            this._taskName,
            key,
            outcome,
            error.Messages
        )
        from ___ in Effect.Unless(
            outcome is CommandOutcome.Forbidden,
            Alerts<GrimoireRuntime>.Send(
                new Alert
                {
                    Severity = AlertSeverity.Warning,
                    Type = AlertType.BackgroundTaskItemFailure,
                    Discriminator = this._taskName,
                    Message =
                        $"{this._taskName} could not process {key} [Id `{errorId}`]: {error.Messages}",
                    Exception = Boundary<GrimoireRuntime>.ExceptionOf(error),
                    TraceId = errorId,
                }
            )
        )
        from ____ in BotRefusals<GrimoireRuntime>.Report(error, this._category)
        select unit;
}
