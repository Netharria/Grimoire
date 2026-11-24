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

namespace Grimoire.Features.Moderation;


/// <summary>The telemetry every moderation action adds (spec 3.2, section 7). Both tags are bounded.</summary>
public static class ModerationTelemetry<RT> where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>Tags the command's root span and counts the action, with what happened to its DM.</summary>
    public static Eff<RT, Unit> Acted(string action, DirectMessageOutcome dm)
    {
        var tags = Tags.Of((TelemetryNames.ModerationAction, action), (TelemetryNames.ModerationDm, ModerationTags.Of(dm)));
        return Telemetry<RT>.Tag(tags).Bind(_ => Telemetry<RT>.Count(Counter.ModerationActions, tags));
    }

    /// <summary>An action that sends no DM, such as an unban: the <c>dm</c> tag is <c>none</c> (spec 3.3).</summary>
    public static Eff<RT, Unit> Acted(string action)
    {
        var tags = Tags.Of((TelemetryNames.ModerationAction, action), (TelemetryNames.ModerationDm, "none"));
        return Telemetry<RT>.Tag(tags).Bind(_ => Telemetry<RT>.Count(Counter.ModerationActions, tags));
    }
}

public static class ModerationTags
{
    /// <summary>The <c>grimoire.moderation.dm</c> value. Pure.</summary>
    [Pure]
    public static string Of(DirectMessageOutcome dm) => dm switch
    {
        DirectMessageOutcome.Sent => "sent",
        DirectMessageOutcome.NotInServer => "not_in_server",
        DirectMessageOutcome.Bot => "bot",
        DirectMessageOutcome.Refused => "refused",
        DirectMessageOutcome.Failed => "failed",
        // C# 15 can't prove this switch complete without closed (spec 4.1 Part B).
        _ => throw new UnreachableException($"Unhandled DM outcome {dm}.")
    };
}
