// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Migrations;

namespace Grimoire.UnitTests.Database;

/// <summary>The migrations context's model matches its snapshot. EF builds both without a connection.</summary>
public sealed class MigrationSnapshotTests
{
    [Fact]
    public void TheMigrationsModel_MatchesTheSnapshot()
    {
        using var context = new GrimoireMigrationsDbContext(
            new DbContextOptionsBuilder<GrimoireMigrationsDbContext>()
                .UseNpgsql("Host=unused")
                .Options
        );

        context.Database.HasPendingModelChanges().ShouldBeFalse();
    }
}
