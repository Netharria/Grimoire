// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.ChannelLocks;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Lock;

public static class LockTelemetry<RT>
    where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>Tags the root span with how the lock went, and counts an activation.</summary>
    public static Eff<RT, Unit> Applied(LockApplication application, string via, string kind) =>
        from _ in Telemetry<RT>.Tag(
            Tags.Of(
                (LockTelemetry.LockApplicationTag, LockTelemetry.Of(application)),
                (LockTelemetry.LockKind, kind)
            )
        )
        from __ in Effect.When(
            application is LockApplication.Applied { Activated: true },
            Transition("activated", via, kind)
        )
        select unit;

    /// <summary>A lock changing state: <c>activated</c>, <c>expired</c>, <c>gave_up</c> or <c>removed</c>.</summary>
    public static Eff<RT, Unit> Transition(string transition, string via, string kind) =>
        Telemetry<RT>.Count(
            Counter.LockTransitions,
            Tags.Of(
                (LockTelemetry.LockTransition, transition),
                (LockTelemetry.LockVia, via),
                (LockTelemetry.LockKind, kind)
            )
        );
}

/// <summary>The telemetry the lock effects add. Every tag is bounded.</summary>
public static class LockTelemetry
{
    public const string LockApplicationTag = "grimoire.lock.application";
    public const string LockKind = "grimoire.lock.kind";
    public const string LockTransition = "grimoire.lock.transition";
    public const string LockVia = "grimoire.lock.via";
    public const string ThreadLockWhat = "grimoire.thread_lock.what";
    public const string ThreadLockAuthor = "grimoire.thread_lock.author";

    [Pure]
    public static string KindOf(LockTarget target) =>
        target is LockTarget.Thread ? Thread : Channel;

    public const string ViaCommand = "command";
    public const string ViaProcessor = "processor";
    public const string ViaLeftServer = "left_server";
    public const string Channel = "channel";
    public const string Thread = "thread";

    [Pure]
    public static string Of(LockApplication application) =>
        application switch
        {
            LockApplication.Applied => "applied",
            LockApplication.Queued => "queued",
            LockApplication.ChannelGone => "channel_gone",
        };
}
