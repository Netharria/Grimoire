// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Data;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>Test reads of the shared tables, for what no production statement reads back.</summary>
internal static class SharedRows
{
    /// <summary>Every stored warning, reported or not, by id.</summary>
    public static Sql Alerts =>
        Sql.Read("Test.AlertOccurrences.All", """
                                              SELECT "Id", "AlertKey", "AlertType", "Discriminator", "ExceptionType", "Count", "FirstSeen",
                                                     "LastSeen", "SampleMessage", "GuildIds", "ReportedAt"
                                              FROM "AlertOccurrences"
                                              ORDER BY "Id"
                                              """);
}
