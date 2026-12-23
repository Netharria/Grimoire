// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Security.Cryptography;
using Grimoire.Functional.Capabilities;
using LanguageExt;
using Unit = LanguageExt.Unit;

namespace Grimoire.Functional.Telemetry;

/// <summary>
///     The live telemetry capability: the only code that starts activities and records measurements for the effects.
///     A span runs its body inside one async method: <c>Activity.Current</c> is current for everything that method
///     awaits, and gone for the caller once it returns. A root operation starts a trace of its own, whatever is
///     current.
/// </summary>
internal sealed class LiveTelemetryIO(
    ActivitySource source,
    GrimoireMetrics metrics,
    TimeProvider time
) : ITelemetryIO
{
    public IO<string> ErrorId => IO.lift(CurrentErrorId);

    /// <summary>The trace id of the current span, or 10 random hex characters outside any span.</summary>
    internal static string CurrentErrorId() =>
        Activity.Current is { TraceId: var traceId } && traceId != default
            ? traceId.ToHexString()
            : RandomNumberGenerator.GetHexString(10, true);

    public IO<A> Span<A>(Operation operation, IO<A> body, Func<A, SpanEnd> ended) =>
        IO.liftAsync(async env =>
            {
                var started = time.GetTimestamp();
                if (operation.IsRoot)
                    Activity.Current = null;
                using var activity = source.StartActivity(
                    operation.SpanName,
                    operation.ActivityKind,
                    parentContext: default,
                    tags: ToPairs(operation.StartTags),
                    links: operation
                        .LinkedTo.Map(context => new[] { new ActivityLink(context) })
                        .IfNone([])
                );

                var result = await body.Try().Run().RunAsync(env);

                var end = SpanResult.Of(result, env.Token.IsCancellationRequested, ended);
                if (activity is not null)
                    Finish(activity, end);
                metrics.Record(operation, end, time.GetElapsedTime(started));
                return result;
            })
            .Bind(result => result.Match(IO.pure, IO.fail<A>));

    internal static IEnumerable<KeyValuePair<string, object?>> ToPairs(Tags tags) =>
        tags.Items.Select(tag => new KeyValuePair<string, object?>(tag.Name, tag.Value)).ToArray();

    public IO<Unit> Event(string name, Tags tags) =>
        IO.lift(() =>
        {
            Activity.Current?.AddEvent(
                new ActivityEvent(name, tags: new ActivityTagsCollection(ToPairs(tags)))
            );
            return unit;
        });

    public IO<Unit> Tag(Tags tags) =>
        IO.lift(() =>
        {
            if (Activity.Current is { } activity)
                foreach (var (name, value) in tags.Items)
                    activity.SetTag(name, value);
            return unit;
        });

    public IO<Unit> Count(Counter counter, Tags tags) =>
        IO.lift(() =>
        {
            metrics.Count(counter, tags);
            return unit;
        });

    private static void Finish(Activity activity, SpanEnd end)
    {
        activity.SetTag(TelemetryNames.Outcome, end.Outcome);
        foreach (var (name, value) in end.Tags.Items)
            activity.SetTag(name, value);
        if (!end.IsError)
            return;

        activity.SetStatus(ActivityStatusCode.Error);
        end.ErrorType.IfSome(type => activity.SetTag(TelemetryNames.ErrorType, type));
        end.Exception.IfSome(exception => activity.AddException(exception));
    }

    public IO<Unit> Add(Counter counter, long amount, Tags tags) =>
        IO.lift(() =>
        {
            metrics.Add(counter, amount, tags);
            return unit;
        });
}
