// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Mute;

public static class MuteTelemetry<RT>
    where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>Tags the root span with how the role went, and counts an activation.</summary>
    public static Eff<RT, Unit> Applied(MuteApplication application, string via) =>
        from _ in Telemetry<RT>.Tag(
            Tags.Of((MuteTelemetry.MuteApplicationTag, MuteTelemetry.Of(application)))
        )
        from __ in Effect.When(
            application is MuteApplication.Applied { Activated: true },
            Transition("activated", via)
        )
        select unit;

    /// <summary>A mute changing state: <c>activated</c>, <c>expired</c>, <c>gave_up</c> or <c>removed</c>.</summary>
    public static Eff<RT, Unit> Transition(string transition, string via) =>
        Telemetry<RT>.Count(
            Counter.MuteTransitions,
            Tags.Of((MuteTelemetry.MuteTransition, transition), (MuteTelemetry.MuteVia, via))
        );

    /// <summary>A role given back to someone who left during their mute.</summary>
    public static Eff<RT, Unit> Restored(string via) =>
        Telemetry<RT>.Count(Counter.MutesRestored, Tags.Of((MuteTelemetry.MuteVia, via)));
}

/// <summary>The telemetry the mute effects add. Every tag is bounded.</summary>
public static class MuteTelemetry
{
    public const string MuteApplicationTag = "grimoire.mute.application";
    public const string MuteTransition = "grimoire.mute.transition";
    public const string MuteVia = "grimoire.mute.via";
    public const string MutesChecked = "grimoire.mute.checked";
    public const string MutesRestoredCount = "grimoire.mute.restored";
    public const string MutesCreateSaved = "grimoire.mutes.create.saved";
    public const string MutesViewListed = "grimoire.mutes.view.listed";

    public const string ViaCommand = "command";
    public const string ViaProcessor = "processor";
    public const string ViaRejoin = "rejoin";
    public const string ViaStartup = "startup";
    public const string ViaSpam = "spam";
    public const string ViaLeftServer = "left_server";

    [Pure]
    public static string Of(MuteApplication application) =>
        application switch
        {
            MuteApplication.Applied => "applied",
            MuteApplication.AwaitingRejoin => "awaiting_rejoin",
            MuteApplication.Queued => "queued",
        };
}
