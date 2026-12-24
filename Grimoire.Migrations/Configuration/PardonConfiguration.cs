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
internal sealed class PardonConfiguration : IEntityTypeConfiguration<Pardon>
{
    public void Configure(EntityTypeBuilder<Pardon> builder)
    {
        builder.HasKey(e => e.SinId);

        builder
            .HasOne(e => e.Sin)
            .WithOne(e => e.Pardon)
            .HasForeignKey<Pardon>(e => e.SinId)
            .OnDelete(DeleteBehavior.Cascade)
            .IsRequired();
    }
}

[ExcludeFromCodeCoverage]
internal sealed class PardonReasonHistoryConfiguration
    : IEntityTypeConfiguration<PardonReasonHistory>
{
    public void Configure(EntityTypeBuilder<PardonReasonHistory> builder)
    {
        builder.HasKey(e => new { e.SinId, e.SetAt });

        builder
            .HasOne(e => e.Pardon)
            .WithMany(e => e.ReasonHistory)
            .HasForeignKey(e => e.SinId)
            .OnDelete(DeleteBehavior.Cascade)
            .IsRequired();

        builder
            .Property(e => e.Reason)
            .HasMaxLength(1000)
            .HasConversion(r => r.Value, v => ModerationReason.FromDatabase(v))
            .IsRequired();
    }
}
