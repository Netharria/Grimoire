// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Leveling.Gain;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Features.Shared.Gateway;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using Unit = LanguageExt.Unit;

namespace Grimoire.UnitTests.Functional.Fakes;

/// <summary>A clock that only moves when a test moves it.</summary>
public sealed class FakeClock(DateTimeOffset start) : ITimeIO
{
    private readonly Atom<DateTimeOffset> _now = Atom(start);

    public DateTimeOffset Now => this._now.Value;

    /// <summary>How long each tick takes, as measured by <see cref="ElapsedSince" />.</summary>
    public TimeSpan Elapsed { get; set; } = TimeSpan.FromMilliseconds(10);

    public IO<DateTimeOffset> UtcNow => IO.lift(() => this._now.Value);
    public IO<long> Timestamp => IO.lift(() => this._now.Value.UtcTicks);

    public IO<TimeSpan> ElapsedSince(long timestamp) => IO.lift(() => this.Elapsed);

    public void Advance(TimeSpan by) => this._now.Swap(now => now + by);
}

public sealed class FakeLog : ILogIO
{
    private readonly Atom<Seq<LogEntry>> _entries = Atom(Seq<LogEntry>());

    private readonly Atom<Seq<(string Template, Option<string> Span)>> _spans = Atom(
        Seq<(string, Option<string>)>()
    );

    public Seq<LogEntry> Entries => this._entries.Value;

    /// <summary>Each entry's template with the name of the span open when it was written, if any.</summary>
    public Seq<(string Template, Option<string> Span)> Spans => this._spans.Value;

    /// <summary>The span open now; <see cref="TestEnv" /> points it at its <see cref="FakeTelemetry" />.</summary>
    public Func<Option<string>> CurrentSpan { get; set; } = () => None;

    public IO<Unit> Write(LogEntry entry) =>
        IO.lift(() =>
        {
            this._entries.Swap(entries => entries.Add(entry));
            var span = this.CurrentSpan();
            this._spans.Swap(spans => spans.Add((entry.Template, span)));
            return unit;
        });
}

/// <summary>The order of calls across fakes, for tests that check one step comes before another.</summary>
public sealed class Journal
{
    private readonly Atom<Seq<string>> _entries = Atom(Seq<string>());

    public Seq<string> Entries => this._entries.Value;

    public void Add(string entry) => this._entries.Swap(entries => entries.Add(entry));
}

public sealed class FakeAlerts(Journal journal) : IAlertIO
{
    private readonly Atom<Seq<Alert>> _sent = Atom(Seq<Alert>());

    public Seq<Alert> Sent => this._sent.Value;

    public IO<Unit> Send(Alert alert) =>
        IO.lift(() =>
        {
            journal.Add($"alert {alert.Type}");
            this._sent.Swap(sent => sent.Add(alert));
            return unit;
        });
}

/// <summary>The warning batch: what a test puts in is drained; what's restored is kept, in the journal too.</summary>
public sealed class FakeWarnings(Journal journal) : IWarningsIO
{
    private readonly Atom<Seq<PendingWarning>> _pending = Atom(Seq<PendingWarning>());
    private readonly Atom<Seq<PendingWarning>> _restored = Atom(Seq<PendingWarning>());

    public Seq<PendingWarning> Pending => this._pending.Value;
    public Seq<PendingWarning> Restored => this._restored.Value;

    public IO<Seq<PendingWarning>> Drain =>
        IO.lift(() =>
        {
            journal.Add("warnings drain");
            var drained = Seq<PendingWarning>();
            this._pending.Swap(pending =>
            {
                drained = pending;
                return [];
            });
            return drained;
        });

    public IO<Unit> Restore(Seq<PendingWarning> failed) =>
        IO.lift(() =>
        {
            journal.Add("warnings restore");
            this._restored.Swap(restored => restored + failed);
            this._pending.Swap(pending => failed + pending);
            return unit;
        });

    public void Has(params PendingWarning[] warnings) =>
        this._pending.Swap(pending => pending + toSeq(warnings));
}

/// <summary>A <see cref="TimeProvider" /> that reads the fake clock, for live capabilities that take one.</summary>
public sealed class ClockTimeProvider(FakeClock clock) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => clock.Now;
}

public sealed class FakeGuildLog(Journal journal) : IGuildLogIO
{
    private readonly Atom<Seq<GuildLogMessage>> _sent = Atom(Seq<GuildLogMessage>());

    public Seq<GuildLogMessage> Sent => this._sent.Value;

    /// <summary>When set, every post fails with this error.</summary>
    public Option<Error> Fails { get; set; }

    /// <summary>The gate's answer: whether the log's module is on and it has a channel. On by default.</summary>
    public bool Logged { get; set; } = true;

    /// <summary>When set, the gate's settings lookup fails with this error.</summary>
    public Option<Error> GateFails { get; set; }

    public IO<bool> IsLogged(GuildId guild, GuildLogType type) =>
        this.GateFails.Match(IO.fail<bool>, () =>
            IO.lift(() =>
            {
                journal.Add($"guild log gate {type}");
                return this.Logged;
            })
        );

    public IO<Unit> Enqueue(GuildLogMessage message) =>
        this.Fails.Match(IO.fail<Unit>, () =>
            IO.lift(() =>
            {
                journal.Add("guild log");
                this._sent.Swap(sent => sent.Add(message));
                return unit;
            })
        );
}

/// <summary>Records each guild issue reported, in the shared journal too.</summary>
public sealed class FakeGuildIssues(Journal journal) : IGuildIssueIO
{
    private readonly Atom<Seq<GuildIssue>> _reported = Atom(Seq<GuildIssue>());

    public Seq<GuildIssue> Reported => this._reported.Value;

    /// <summary>When set, every report fails with this error.</summary>
    public Option<Error> Fails { get; set; }

    public IO<Unit> Report(GuildIssue issue) =>
        this.Fails.Match(IO.fail<Unit>, () =>
            IO.lift(() =>
            {
                journal.Add($"guild issue {issue.Code}");
                this._reported.Swap(reported => reported.Add(issue));
                return unit;
            })
        );
}

/// <summary>A span the fake recorded: what it was, how it ended, its parent, and its events and late tags.</summary>
public sealed record RecordedSpan(
    Operation Operation,
    SpanEnd End,
    Option<string> Parent,
    Seq<(string Name, Tags Tags)> Events,
    Tags Tagged
)
{
    public string Name => this.Operation.SpanName;
    public string Outcome => this.End.Outcome;
}

/// <summary>
///     Records spans, events and counters in its own lists, not the <see cref="Journal" />, so tests that check the
///     order of calls aren't affected. Nesting is tracked with an <c>AsyncLocal</c>, as <c>Activity.Current</c> is.
/// </summary>
public sealed class FakeTelemetry : ITelemetryIO
{
    public const string Id = "abc123def0";

    private readonly Atom<Seq<(Counter Counter, long Amount, Tags Tags)>> _added = Atom(
        Seq<(Counter, long, Tags)>()
    );

    private readonly Atom<Seq<(Counter Counter, Tags Tags)>> _counts = Atom(Seq<(Counter, Tags)>());

    private readonly AsyncLocal<OpenSpan?> _current = new();
    private readonly Atom<Seq<RecordedSpan>> _spans = Atom(Seq<RecordedSpan>());

    /// <summary>Finished spans, in the order they ended: children before their parent.</summary>
    public Seq<RecordedSpan> Spans => this._spans.Value;

    public Seq<(Counter Counter, Tags Tags)> Counts => this._counts.Value;

    /// <summary>The amounts added with <see cref="Add" />, in order.</summary>
    public Seq<(Counter Counter, long Amount, Tags Tags)> Added => this._added.Value;

    /// <summary>The name of the span open in this flow, if any.</summary>
    public Option<string> Current => Optional(this._current.Value?.Name);

    public IO<string> ErrorId => IO.pure(Id);

    public IO<A> Span<A>(Operation operation, IO<A> body, Func<A, SpanEnd> ended) =>
        IO.liftAsync(async env =>
            {
                var parent = this._current.Value;
                var open = new OpenSpan(operation, operation.IsRoot ? null : parent);
                this._current.Value = open;
                var result = await body.Try().Run().RunAsync(env);
                var end = SpanResult.Of(result, env.Token.IsCancellationRequested, ended);
                this._spans.Swap(spans => spans.Add(open.Finish(end)));
                return result;
            })
            .Bind(result => result.Match(IO.pure, IO.fail<A>));

    public IO<Unit> Event(string name, Tags tags) =>
        IO.lift(() =>
        {
            this._current.Value?.AddEvent(name, tags);
            return unit;
        });

    public IO<Unit> Tag(Tags tags) =>
        IO.lift(() =>
        {
            this._current.Value?.AddTags(tags);
            return unit;
        });

    public IO<Unit> Count(Counter counter, Tags tags) =>
        IO.lift(() =>
        {
            this._counts.Swap(counts => counts.Add((counter, tags)));
            return unit;
        });

    public IO<Unit> Add(Counter counter, long amount, Tags tags) =>
        IO.lift(() =>
        {
            this._added.Swap(added => added.Add((counter, amount, tags)));
            return unit;
        });

    public RecordedSpan Single(string name) =>
        this.Spans.Filter(span => span.Name == name).Single();

    private sealed class OpenSpan(Operation operation, OpenSpan? parent)
    {
        private readonly Lock _lock = new();
        private Seq<(string, Tags)> _events;
        private Tags _tags = Tags.Empty;

        public string Name => operation.SpanName;

        public void AddEvent(string name, Tags tags)
        {
            lock (this._lock)
                this._events = this._events.Add((name, tags));
        }

        public void AddTags(Tags tags)
        {
            lock (this._lock)
                this._tags = this._tags.Add(tags);
        }

        public RecordedSpan Finish(SpanEnd end)
        {
            lock (this._lock)
                return new RecordedSpan(
                    operation,
                    end,
                    Optional(parent?.Name),
                    this._events,
                    this._tags
                );
        }
    }
}

/// <summary>One call on <see cref="FakeCommandIO" />, in the order it happened.</summary>
public abstract record CommandCall
{
    public sealed record Deferred(Delivery Delivery) : CommandCall;

    public sealed record Replied(Delivery Delivery, DiscordEmbed Embed, Seq<DiscordEmbed> FollowUps)
        : CommandCall
    {
        public Option<ReplyFile> File { get; init; }
    }

    /// <summary>A reply with a whole message of the command's own.</summary>
    public sealed record RepliedMessage(Delivery Delivery, ReplyMessage Message) : CommandCall;

    /// <summary>A progress edit, shown or failed.</summary>
    public sealed record Progressed(DiscordEmbed Embed) : CommandCall;

    public sealed record Refused(Delivery Delivery, DiscordEmbed Embed) : CommandCall;

    public sealed record Reacted(string Emoji) : CommandCall;

    /// <summary>A first response that opened a modal or a message with components.</summary>
    public sealed record Opened(Opening Opening) : CommandCall;
}

public sealed class FakeCommandIO(Journal journal) : ICommandIO
{
    private readonly Atom<Seq<CommandCall>> _calls = Atom(Seq<CommandCall>());
    private readonly Atom<Option<long>> _lastProgress = Atom(Option<long>.None);

    public Seq<CommandCall> Calls => this._calls.Value;

    public Option<Error> DeferFails { get; set; }
    public Option<Error> ReplyFails { get; set; }
    public Option<Error> RefuseFails { get; set; }
    public Option<Error> ReactFails { get; set; }
    public Option<Error> ProgressFails { get; set; }

    /// <summary>Every progress edit, in order.</summary>
    public Seq<DiscordEmbed> ProgressEdits =>
        this.Calls.Choose(call => call is CommandCall.Progressed(var embed) ? Some(embed) : None);

    public Option<Error> OpenFails { get; set; }

    public IO<Option<long>> LastProgress => IO.lift(() => this._lastProgress.Value);

    public IO<Unit> Defer(Delivery delivery) =>
        this.Record(new CommandCall.Deferred(delivery), this.DeferFails);

    public IO<Unit> Reply(
        Delivery delivery,
        DiscordEmbed embed,
        Seq<DiscordEmbed> followUps,
        Option<ReplyFile> file
    ) =>
        this.Record(
            new CommandCall.Replied(delivery, embed, followUps) { File = file },
            this.ReplyFails
        );

    /// <summary>Like the live one: records the time, then the edit, which may fail.</summary>
    public IO<Unit> ReplyMessage(Delivery delivery, ReplyMessage message) =>
        this.Record(new CommandCall.RepliedMessage(delivery, message), this.ReplyFails);

    public IO<Unit> Progress(DiscordEmbed embed, long at) =>
        IO.lift(() => this._lastProgress.Swap(_ => Some(at)))
            .Bind(_ => this.Record(new CommandCall.Progressed(embed), this.ProgressFails));

    public IO<Unit> Refuse(Delivery delivery, DiscordEmbed embed) =>
        this.Record(new CommandCall.Refused(delivery, embed), this.RefuseFails);

    public IO<Unit> React(string emoji) =>
        this.Record(new CommandCall.Reacted(emoji), this.ReactFails);

    public IO<Unit> Open(Opening opening) =>
        this.Record(new CommandCall.Opened(opening), this.OpenFails);

    /// <summary>A failed call is recorded too, so a test can see it was attempted.</summary>
    private IO<Unit> Record(CommandCall call, Option<Error> fails) =>
        IO.lift(() =>
            {
                journal.Add(call.GetType().Name.ToLowerInvariant());
                this._calls.Swap(calls => calls.Add(call));
                return unit;
            })
            .Bind(_ => fails.Match(IO.fail<Unit>, () => IO.pure(unit)));
}

/// <summary>A runtime environment built from fakes, with each fake kept for assertions.</summary>
public sealed class TestEnv
{
    /// <summary>Where <see cref="Clock" /> starts; a test invocation created then isn't slow.</summary>
    public static readonly DateTimeOffset Start = new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);

    public TestEnv()
    {
        this.Log.CurrentSpan = () => this.Telemetry.Current;
        this.Alerts = new FakeAlerts(this.Journal);
        this.GuildLog = new FakeGuildLog(this.Journal);
        this.Command = new FakeCommandIO(this.Journal);
        this.Database = new FakeDatabase(this.Journal);
        this.Discord = new FakeDiscord(this.Journal);
        this.GuildIssues = new FakeGuildIssues(this.Journal);
        this.PluralKit = new FakePluralKitIO(this.Journal);
        this.Settings = new FakeSettings(this.Journal);
        this.BanHandoff = new FakeBanHandoff(this.Journal);
        this.ThreadLocks = new FakeThreadLocks(this.Journal);
        this.BotDeletions = new FakeBotDeletions(this.Journal, this.Clock);
        this.SpamTracker = new FakeSpamTracker(this.Journal);
        this.DeleteClaims = new FakeDeleteClaims(this.Journal);
        this.Attachments = new FakeAttachments(this.Journal);
        this.CommandCatalog = new FakeCommandCatalog(this.Journal);
        this.CommandDrafts = new FakeCommandDrafts();
        this.KnownProfiles = new FakeKnownProfiles(this.Journal);
        this.Invites = new FakeInvites(this.Journal);
        this.Warnings = new FakeWarnings(this.Journal);
        this.GatewayHealth = new LiveGatewayHealthIO(new ClockTimeProvider(this.Clock));
    }

    public FakeClock Clock { get; } = new(Start);

    public Journal Journal { get; } = new();
    public FakeLog Log { get; } = new();
    public FakeAlerts Alerts { get; }
    public FakeGuildLog GuildLog { get; }
    public FakeTelemetry Telemetry { get; } = new();
    public FakeCommandIO Command { get; }
    public FakeDatabase Database { get; }
    public FakeDiscord Discord { get; }
    public FakeGuildIssues GuildIssues { get; }
    public FakePluralKitIO PluralKit { get; }
    public FakeSettings Settings { get; }
    public FakeBanHandoff BanHandoff { get; }
    public FakeThreadLocks ThreadLocks { get; }
    public FakeBotDeletions BotDeletions { get; }
    public FakeSpamTracker SpamTracker { get; }
    public FakeDeleteClaims DeleteClaims { get; }
    public FakeAttachments Attachments { get; }
    public FakeKnownProfiles KnownProfiles { get; }
    public FakeInvites Invites { get; }
    public FakeWarnings Warnings { get; }

    /// <summary>The live throttle: in memory and deterministic.</summary>
    public LiveIssueThrottleIO IssueThrottle { get; } = new();

    /// <summary>The live gateway state, watched from <see cref="Start" /> on the fake clock.</summary>
    public LiveGatewayHealthIO GatewayHealth { get; }

    public FakeCommandCatalog CommandCatalog { get; }

    /// <summary>The live session map, with tokens handed out in order: <c>token001</c>, <c>token002</c>, …</summary>
    public FakeCommandDrafts CommandDrafts { get; }

    /// <summary>The live cooldown map: in memory and deterministic under the fake clock.</summary>
    public LiveXpCooldownIO XpCooldowns { get; } = new();

    public GrimoireEnv Env =>
        new(
            this.Clock,
            this.Log,
            this.Alerts,
            this.GuildLog,
            this.Telemetry,
            this.Database,
            this.Discord,
            this.GuildIssues,
            this.PluralKit,
            this.Settings,
            this.BanHandoff,
            this.ThreadLocks,
            this.BotDeletions,
            this.SpamTracker,
            this.DeleteClaims,
            this.Attachments,
            this.KnownProfiles,
            this.Invites,
            this.XpCooldowns,
            this.CommandCatalog,
            this.CommandDrafts,
            this.Warnings,
            this.IssueThrottle,
            this.GatewayHealth
        );

    public GrimoireRuntime Runtime => new(this.Env);
    public CommandRuntime CommandRuntime => new(this.Env, this.Command);

    public async Task<Fin<A>> Run<A>(Eff<CommandRuntime, A> effect)
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        return await effect.RunAsync(this.CommandRuntime, linked.Env);
    }

    public async Task<Fin<A>> Run<A>(Eff<GrimoireRuntime, A> effect)
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        return await effect.RunAsync(this.Runtime, linked.Env);
    }
}
