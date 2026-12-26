// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Diagnostics.CodeAnalysis;
using Grimoire.Migrations.Conventions;
using Grimoire.Migrations.Model;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Grimoire.Migrations.Configuration;

[ExcludeFromCodeCoverage]
internal sealed class SinReasonHistoryConfiguration : IEntityTypeConfiguration<SinReasonHistory>
{
    public void Configure(EntityTypeBuilder<SinReasonHistory> builder)
    {
        builder.HasKey(e => new { e.SinId, e.SetAt });

        builder
            .HasOne(e => e.Sin)
            .WithMany(e => e.ReasonHistory)
            .HasForeignKey(e => e.SinId)
            .OnDelete(DeleteBehavior.Cascade)
            .IsRequired();

        builder
            .Property(e => e.Reason)
            .HasConversion(r => r.Value, v => ModerationReason.FromDatabase(v))
            .HasMaxLength(1000)
            .IsRequired();

        builder
            .Property(e => e.Actor)
            .HasConversion<ModerationActorConverter>()
            .HasColumnName("ModeratorId")
            .IsRequired(false);
    }
}
