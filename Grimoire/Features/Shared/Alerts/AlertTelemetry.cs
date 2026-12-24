// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Telemetry;

namespace Grimoire.Features.Shared.Alerts;

/// <summary>The alert tags. Pure.</summary>
public static class AlertTelemetry
{
    public const string AlertPost = "grimoire.alert.post";
    public const string AlertFlushed = "grimoire.alert.flushed";
    public const string AlertReport = "grimoire.alert.report";

    [Pure]
    public static string Label(UrgentOutcome outcome) =>
        outcome switch
        {
            UrgentOutcome.Posted => "posted",
            UrgentOutcome.Held => "held",
            UrgentOutcome.NoChannel => "no_channel",
            UrgentOutcome.NotFound => "not_found",
            UrgentOutcome.Refused => "refused",
            _ => "failed",
        };

    [Pure]
    public static string Label(ReportOutcome outcome) =>
        outcome switch
        {
            ReportOutcome.NotDue => "not_due",
            ReportOutcome.DoneBeforeRestart => "done_before_restart",
            ReportOutcome.NoChannel => "no_channel",
            ReportOutcome.Empty => "empty",
            _ => "posted",
        };

    [Pure]
    public static Tags Post(UrgentOutcome outcome) =>
        Tags.Of((AlertTelemetry.AlertPost, Label(outcome)));

    [Pure]
    public static Tags Report(ReportOutcome outcome) =>
        Tags.Of((AlertTelemetry.AlertReport, Label(outcome)));

    [Pure]
    public static Tags Flushed(int kinds) => Tags.Of((AlertTelemetry.AlertFlushed, kinds));
}

/// <summary>What came of an urgent alert, for <c>grimoire.alert.post</c> and <c>grimoire.alerts.posts</c>.</summary>
public enum UrgentOutcome
{
    Posted,
    Held,
    NoChannel,
    NotFound,
    Refused,
    Failed,
}

/// <summary>What the report item did on a tick, for <c>grimoire.alert.report</c>.</summary>
public enum ReportOutcome
{
    NotDue,
    DoneBeforeRestart,
    NoChannel,
    Empty,
    Posted,
}
