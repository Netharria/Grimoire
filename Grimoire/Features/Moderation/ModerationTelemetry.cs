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

/// <summary>The telemetry every moderation action adds. Both tags are bounded.</summary>
public static class ModerationTelemetry<RT>
    where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>Tags the command's root span and counts the action, with what happened to its DM.</summary>
    public static Eff<RT, Unit> Acted(string action, DirectMessageOutcome dm)
    {
        var tags = Tags.Of(
            (ModerationTelemetry.ModerationAction, action),
            (ModerationTelemetry.ModerationDm, ModerationTags.Of(dm))
        );
        return Telemetry<RT>
            .Tag(tags)
            .Bind(_ => Telemetry<RT>.Count(Counter.ModerationActions, tags));
    }

    /// <summary>An action that sends no DM, such as an unban: the <c>dm</c> tag is <c>none</c>.</summary>
    public static Eff<RT, Unit> Acted(string action)
    {
        var tags = Tags.Of(
            (ModerationTelemetry.ModerationAction, action),
            (ModerationTelemetry.ModerationDm, "none")
        );
        return Telemetry<RT>
            .Tag(tags)
            .Bind(_ => Telemetry<RT>.Count(Counter.ModerationActions, tags));
    }
}

file static class ModerationTags
{
    /// <summary>The <c>grimoire.moderation.dm</c> value. Pure.</summary>
    [Pure]
    public static string Of(DirectMessageOutcome dm) =>
        dm switch
        {
            DirectMessageOutcome.Sent => "sent",
            DirectMessageOutcome.NotInServer => "not_in_server",
            DirectMessageOutcome.Bot => "bot",
            DirectMessageOutcome.Refused => "refused",
            DirectMessageOutcome.Failed => "failed",
        };
}

public static class ModerationTelemetry
{
    public const string ModerationAction = "grimoire.moderation.action";
    public const string ModerationDm = "grimoire.moderation.dm";
    public const string BanSource = "grimoire.ban.source";
    public const string HandoffResult = "grimoire.handoff.result";
    public const string PardonFirst = "grimoire.pardon.first";
    public const string PublishPostTag = "grimoire.publish.post";
    public const string SinLogQueryTag = "grimoire.sinlog.query";
    public const string SinLogLines = "grimoire.sinlog.lines";
    public const string SinLogShow = "grimoire.sinlog.show";
    public const string DiagnosticsSetup = "grimoire.diagnostics.setup";
    public const string DiagnosticsMuteChannels = "grimoire.diagnostics.mute_channels";
    public const string DiagnosticsLockChannels = "grimoire.diagnostics.lock_channels";
    public const string PurgeScanned = "grimoire.purge.scanned";
    public const string PurgeDeleted = "grimoire.purge.deleted";
    public const string PurgeStopTag = "grimoire.purge.stop";
    public const string StrandedExpired = "grimoire.moderation.stranded.expired";
    public const string OutboxFailure = "grimoire.outbox.failure";
    public const string BanClaimedEvent = "grimoire.ban.claimed";
    public const string OutboxFailedEvent = "outbox.failed";
}
