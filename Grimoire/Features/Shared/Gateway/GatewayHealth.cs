// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.Gateway;

/// <summary>The gateway's health, as effects.</summary>
public static class GatewayHealth<RT>
    where RT : Has<Eff<RT>, IGatewayHealthIO>
{
    public static Eff<RT, Unit> SessionCreated => Trait.Bind(health => health.SessionCreated());

    private static Eff<RT, IGatewayHealthIO> Trait => Has<Eff<RT>, RT, IGatewayHealthIO>.ask.As();

    public static Eff<RT, GatewayVerdict> Assess(DateTimeOffset now) =>
        Trait.Bind(health => health.Assess(now));
}

/// <summary>The gateway's health, fed by the timed transport and the session events.</summary>
public interface IGatewayHealthIO
{
    IO<Unit> Frame(DateTimeOffset now);
    IO<Unit> SessionCreated();
    IO<GatewayVerdict> Assess(DateTimeOffset now);
}

/// <summary>The gateway's state in an <see cref="Atom{A}" />, watched from when it's built.</summary>
public sealed class LiveGatewayHealthIO(TimeProvider timeProvider) : IGatewayHealthIO
{
    private readonly Atom<GatewayState> _state = Atom(
        GatewayState.Watching(timeProvider.GetUtcNow())
    );

    public IO<Unit> Frame(DateTimeOffset now) =>
        IO.lift(() =>
        {
            this.Saw(now);
            return unit;
        });

    /// <summary>A frame arrived now: one swap, called by the transport for every frame.</summary>
    internal void Saw(DateTimeOffset now) => this._state.Swap(state => state.Frame(now));

    public IO<Unit> SessionCreated() =>
        IO.lift(() =>
        {
            this._state.Swap(state => state.SessionCreated());
            return unit;
        });

    public IO<GatewayVerdict> Assess(DateTimeOffset now) =>
        IO.lift(() =>
        {
            GatewayVerdict verdict = new GatewayVerdict.Healthy();
            this._state.Swap(state =>
            {
                (var next, verdict) = state.Assess(now);
                return next;
            });
            return verdict;
        });

    /// <summary>The silence past a minute, for the <c>grimoire.gateway.disconnected</c> gauge.</summary>
    internal TimeSpan SilentFor() => this._state.Value.SilentFor(timeProvider.GetUtcNow());
}

/// <summary>
///     The gateway's signs of life: a live connection sends a frame, a heartbeat's acknowledgement at least, every 45
///     seconds or less. A minute without one is a gap; two minutes is down. Immutable.
/// </summary>
/// <param name="LastSign">The last frame, or when watching started.</param>
/// <param name="Seen">Whether any frame came yet; the first one never ends a gap.</param>
/// <param name="Unreported">The last gap, until the watchdog reports it.</param>
/// <param name="NewSession">A new session started after the unreported gap.</param>
public sealed record GatewayState(
    DateTimeOffset LastSign,
    bool Seen,
    Option<GatewayGap> Unreported,
    bool NewSession
)
{
    public static readonly TimeSpan GapAfter = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan DownAfter = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan ReportGapAfter = TimeSpan.FromSeconds(10);

    [Pure]
    public static GatewayState Watching(DateTimeOffset now) => new(now, false, None, false);

    /// <summary>A frame arrived. After a minute or more of silence, it ends a gap.</summary>
    [Pure]
    public GatewayState Frame(DateTimeOffset now) =>
        this.Seen && now - this.LastSign >= GapAfter
            ? new GatewayState(now, true, new GatewayGap(this.LastSign, now), false)
            : this with
            {
                LastSign = now,
                Seen = true,
            };

    /// <summary>A new session started: the unreported gap, if any, ended in a new session.</summary>
    [Pure]
    public GatewayState SessionCreated() =>
        this.Unreported.IsSome ? this with { NewSession = true } : this;

    /// <summary>
    ///     A gap that ended at least 10 seconds ago is recovered, once; otherwise two minutes without a frame is
    ///     silent; otherwise healthy.
    /// </summary>
    [Pure]
    public (GatewayState State, GatewayVerdict Verdict) Assess(DateTimeOffset now) =>
        this
            .Unreported.Filter(gap => now - gap.To >= ReportGapAfter)
            .Match(
                gap =>
                    (
                        this with
                        {
                            Unreported = None,
                            NewSession = false,
                        },
                        new GatewayVerdict.Recovered(
                            gap,
                            this.NewSession ? Reconnection.NewSession : Reconnection.Resumed
                        ).As()
                    ),
                () =>
                    now - this.LastSign >= DownAfter
                        ? (this, new GatewayVerdict.Silent(this.LastSign, now - this.LastSign).As())
                        : (this, new GatewayVerdict.Healthy().As())
            );

    /// <summary>The silence, once it's a gap; zero before.</summary>
    [Pure]
    public TimeSpan SilentFor(DateTimeOffset now) =>
        now - this.LastSign >= GapAfter ? now - this.LastSign : TimeSpan.Zero;
}

/// <summary>A time without frames from the gateway.</summary>
public sealed record GatewayGap(DateTimeOffset From, DateTimeOffset To)
{
    public TimeSpan Length => this.To - this.From;
}

/// <summary>What the watchdog makes of the gateway now.</summary>
public closed record GatewayVerdict
{
    public sealed record Healthy : GatewayVerdict;

    public sealed record Silent(DateTimeOffset Since, TimeSpan For) : GatewayVerdict;

    public sealed record Recovered(GatewayGap Gap, Reconnection How) : GatewayVerdict;

    /// <summary>This case as a <see cref="GatewayVerdict" />.</summary>
    public GatewayVerdict As() => this;
}

/// <summary>How the gateway came back after a gap.</summary>
public enum Reconnection
{
    Resumed,
    NewSession,
}
