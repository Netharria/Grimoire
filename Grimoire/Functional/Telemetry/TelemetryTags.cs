// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Data;
using Grimoire.Functional.Discord;
using Grimoire.Functional.PluralKit;
using Grimoire.Functional.Runtime;

namespace Grimoire.Functional.Telemetry;

/// <summary>
///     The tags a failure adds to its span. Reads typed fields only, never a message. Pure.
/// </summary>
public static class TelemetryTags
{
    public static Tags Of(Error error, bool shuttingDown = false)
    {
        var worst = Outcome.WorstOf(error, shuttingDown);
        var outcome = Outcome.Classify(error, shuttingDown);
        var tags = Tags.Of((TelemetryNames.Outcome, outcome.ToString()));

        if (worst is Forbidden forbidden)
            tags = tags.Add(
                TelemetryNames.Permission,
                forbidden.Refusal.Map(refusal => refusal.Permission).OrNull()
            );

        return Boundary<GrimoireRuntime>
            .ExceptionOf(worst)
            .Match(exception => tags.Add(FromException(exception)), () => tags);
    }

    private static Tags FromException(Exception exception) =>
        exception switch
        {
            DatabaseException database => Tags.Of(
                (TelemetryNames.DbStatus, database.SqlState),
                (TelemetryNames.DbTable, database.Table),
                (TelemetryNames.DbConstraint, database.Constraint),
                (TelemetryNames.Transient, database.IsTransient)
            ),
            DiscordCallException discord => Tags.Of(
                (TelemetryNames.HttpStatus, discord.Status),
                (TelemetryNames.DiscordCode, discord.Code),
                (TelemetryNames.Transient, discord.IsTransient)
            ),
            PluralKitCallException pluralKit => Tags.Of(
                (TelemetryNames.PluralKitProblem, pluralKit.Problem.ToString()),
                (TelemetryNames.HttpStatus, pluralKit.Status),
                (TelemetryNames.Transient, pluralKit.IsTransient)
            ),
            _ => Tags.Empty,
        };
}
