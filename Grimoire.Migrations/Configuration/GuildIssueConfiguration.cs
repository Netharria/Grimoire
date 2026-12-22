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
internal sealed class GuildIssueConfiguration : IEntityTypeConfiguration<GuildIssueRow>
{
    public void Configure(EntityTypeBuilder<GuildIssueRow> builder)
    {
        builder.HasKey(e => new { e.GuildId, e.Code });
        builder.HasIndex(e => e.LastSeen);

        builder.Property(e => e.Code).IsRequired();
        builder.Property(e => e.Summary).IsRequired();
        builder.Property(e => e.SuggestedFix).IsRequired();
        builder.Property(e => e.Check).HasColumnType("jsonb").IsRequired();
    }
}
