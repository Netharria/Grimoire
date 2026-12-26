// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Diagnostics.CodeAnalysis;
using Grimoire.Migrations.Model;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Grimoire.Migrations.Configuration;

[ExcludeFromCodeCoverage]
internal sealed class LeaderboardRefreshConfiguration : IEntityTypeConfiguration<LeaderboardRefresh>
{
    public void Configure(EntityTypeBuilder<LeaderboardRefresh> builder)
    {
        builder.ToTable("LeaderboardRefresh", table =>
            table.HasCheckConstraint("CK_LeaderboardRefresh_One", "\"Id\"")
        );
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
    }
}
