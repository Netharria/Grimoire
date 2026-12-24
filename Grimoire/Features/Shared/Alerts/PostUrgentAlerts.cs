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
using LanguageExt.Traits;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Grimoire.Features.Shared.Alerts;

/// <summary>
///     Posts the queued urgent alerts, one at a time, each in its own root span. A failed post is logged and the next
///     alert still goes.
/// </summary>
public sealed partial class UrgentAlertPoster(
    LiveAlertIO alerts,
    GrimoireEnv env,
    AlertSettings settings,
    ILogger<UrgentAlertPoster> logger
) : BackgroundService
{
    private readonly Atom<UrgentCooldown> _cooldown = Atom(UrgentCooldown.Empty);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var alert in alerts.Urgent.ReadAllAsync(stoppingToken))
            try
            {
                using var linked = LinkedEnvIO.To(stoppingToken);
                await PostUrgent<GrimoireRuntime>
                    .Traced(alert, settings, this._cooldown)
                    .RunAsync(new GrimoireRuntime(env), linked.Env);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogPostError(logger, exception, alert.Type);
            }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        alerts.Complete();
        await base.StopAsync(cancellationToken);
    }

    [LoggerMessage(LogLevel.Error, "Failed to post urgent alert {AlertType}")]
    private static partial void LogPostError(
        ILogger logger,
        Exception exception,
        AlertType alertType
    );
}

/// <summary>
///     Each problem's last urgent post and its repeats since: a problem is posted at most once in five minutes.
///     Immutable.
/// </summary>
public sealed record UrgentCooldown(HashMap<AlertKey, CooldownEntry> Entries)
{
    public const int PruneThreshold = 1000;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    public static UrgentCooldown Empty { get; } = new(HashMap<AlertKey, CooldownEntry>());

    /// <summary>Hold within five minutes of the problem's last post; otherwise post with its repeats.</summary>
    [Pure]
    public UrgentDecision Decide(AlertKey key, DateTimeOffset now) =>
        this
            .Entries.Find(key)
            .Match(
                entry =>
                    now - entry.LastPosted < Window
                        ? new UrgentDecision.Hold().As()
                        : new UrgentDecision.Post(entry.Repeats).As(),
                () => new UrgentDecision.Post(0).As()
            );

    /// <summary>One more repeat that wasn't posted: held, or a post that failed. The window doesn't move.</summary>
    [Pure]
    public UrgentCooldown Held(AlertKey key) =>
        new(
            this.Entries.AddOrUpdate(
                key,
                entry => entry with { Repeats = entry.Repeats + 1 },
                new CooldownEntry(DateTimeOffset.MinValue, 1)
            )
        );

    /// <summary>The problem was posted: its window starts and its repeats are shown. Past 1,000 problems, idle ones go.</summary>
    [Pure]
    public UrgentCooldown Posted(AlertKey key, DateTimeOffset now)
    {
        var kept =
            this.Entries.Count >= PruneThreshold
                ? this.Entries.Filter(entry => now - entry.LastPosted < Window)
                : this.Entries;
        return new UrgentCooldown(kept.AddOrUpdate(key, new CooldownEntry(now, 0)));
    }
}

/// <summary>Whether an urgent alert is posted now, and how many repeats it reports.</summary>
public closed record UrgentDecision
{
    public sealed record Post(int Repeats) : UrgentDecision;

    public sealed record Hold : UrgentDecision;

    /// <summary>This case as a <see cref="UrgentDecision" />.</summary>
    public UrgentDecision As() => this;
}

/// <summary>When a problem was last posted, and how many of its repeats weren't.</summary>
public readonly record struct CooldownEntry(DateTimeOffset LastPosted, int Repeats);

/// <summary>
///     Posts one urgent alert to the urgent channel, unless the same problem was posted in the last five minutes. The
///     cooldown is taken only when the post went out; a failed post is logged, never alerted.
/// </summary>
public static class PostUrgent<RT>
    where RT : Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>The post inside its root span, counted by its outcome.</summary>
    public static Eff<RT, UrgentOutcome> Traced(
        Alert alert,
        AlertSettings settings,
        Atom<UrgentCooldown> cooldown
    ) =>
        Telemetry<RT>.Span(
            Operation.AlertPost(alert.Type.ToString()),
            from outcome in Post(alert, settings, cooldown)
            from _ in Telemetry<RT>.Tag(AlertTelemetry.Post(outcome))
            from __ in Telemetry<RT>.Count(Counter.AlertPosts, AlertTelemetry.Post(outcome))
            select outcome,
            AlertTelemetry.Label
        );

    public static Eff<RT, UrgentOutcome> Post(
        Alert alert,
        AlertSettings settings,
        Atom<UrgentCooldown> cooldown
    ) =>
        from now in Clock<RT>.UtcNow
        from outcome in Decided(
            alert,
            settings,
            cooldown,
            cooldown.Value.Decide(alert.Key, now),
            now
        )
        select outcome;

    private static Eff<RT, UrgentOutcome> Decided(
        Alert alert,
        AlertSettings settings,
        Atom<UrgentCooldown> cooldown,
        UrgentDecision decision,
        DateTimeOffset now
    ) =>
        decision switch
        {
            UrgentDecision.Post(var repeats) => settings.UrgentChannel.Match(
                channel => Send(alert, channel, repeats, settings.TraceUrl, cooldown, now),
                () => Eff<RT, UrgentOutcome>.Pure(UrgentOutcome.NoChannel)
            ),
            UrgentDecision.Hold => Swap(cooldown, current => current.Held(alert.Key))
                .Map(_ => UrgentOutcome.Held),
        };

    private static Eff<RT, UrgentOutcome> Send(
        Alert alert,
        ChannelId channel,
        int repeats,
        Option<string> traceUrl,
        Atom<UrgentCooldown> cooldown,
        DateTimeOffset now
    ) =>
        from result in Boundary<RT>.Attempt(
            Discord<RT>.SendMessage(
                channel,
                new DiscordMessageBuilder()
                    .WithContent(AlertMessages.Urgent(alert, repeats, traceUrl))
                    .AddMentions([])
            )
        )
        from outcome in result.Match(
            _ =>
                Swap(cooldown, current => current.Posted(alert.Key, now))
                    .Map(_ => UrgentOutcome.Posted),
            error => Failed(alert, channel, cooldown, error)
        )
        select outcome;

    private static Eff<RT, UrgentCooldown> Swap(
        Atom<UrgentCooldown> cooldown,
        Func<UrgentCooldown, UrgentCooldown> change
    ) => Eff<RT, UrgentCooldown>.Lift(() => cooldown.Swap(change));

    private static Eff<RT, UrgentOutcome> Failed(
        Alert alert,
        ChannelId channel,
        Atom<UrgentCooldown> cooldown,
        Error error
    ) =>
        from _ in Swap(cooldown, current => current.Held(alert.Key))
        from outcome in Lost(alert, channel, error)
        select outcome;

    private static Eff<RT, UrgentOutcome> Lost(Alert alert, ChannelId channel, Error error) =>
        error switch
        {
            NotFound => Log<RT>
                .Warning(
                    Category,
                    None,
                    "Urgent alert channel {Channel} not found; {AlertType} lost",
                    channel,
                    alert.Type
                )
                .Map(_ => UrgentOutcome.NotFound),
            Forbidden => Log<RT>
                .Warning(
                    Category,
                    None,
                    "Urgent alert channel {Channel} refused the post: {Reason}; {AlertType} lost",
                    channel,
                    error.Message,
                    alert.Type
                )
                .Map(_ => UrgentOutcome.Refused),
            _ => Log<RT>
                .Warning(
                    Category,
                    Boundary<RT>.ExceptionOf(error),
                    "Urgent alert {AlertType} could not be posted to {Channel}: {Reason}",
                    alert.Type,
                    channel,
                    error.Message
                )
                .Map(_ => UrgentOutcome.Failed),
        };

    private const string Category = "Grimoire.Features.Shared.Alerts.PostUrgent";
}
