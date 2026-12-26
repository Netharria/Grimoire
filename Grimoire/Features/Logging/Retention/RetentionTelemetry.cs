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

namespace Grimoire.Features.Logging.Retention;

public static class RetentionTelemetry<RT>
    where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>Adds the deleted rows to <c>grimoire.retention.rows</c>; nothing when none were deleted.</summary>
    public static Eff<RT, Unit> Deleted(RetainedTable table, int rows) =>
        Effect.When(
            rows > 0,
            Telemetry<RT>.Add(
                Counter.RetentionRows,
                rows,
                Tags.Of((RetentionTelemetry.RetentionTable, RetentionTelemetry.TagOf(table)))
            )
        );
}

public static class RetentionTelemetry
{
    public const string RetentionTable = "grimoire.retention.table";

    /// <summary>The table as the counter tags it.</summary>
    [Pure]
    public static string TagOf(RetainedTable table) =>
        table switch
        {
            RetainedTable.Messages => "messages",
            RetainedTable.Avatars => "avatars",
            RetainedTable.DisplayNames => "display_names",
            RetainedTable.Usernames => "usernames",
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
        };
}

/// <summary>A table the retention worker deletes from.</summary>
public enum RetainedTable
{
    Messages,
    Avatars,
    DisplayNames,
    Usernames,
}
