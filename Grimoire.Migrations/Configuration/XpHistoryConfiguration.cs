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
internal sealed class XpHistoryConfiguration : IEntityTypeConfiguration<XpHistoryEntry>
{
    public void Configure(EntityTypeBuilder<XpHistoryEntry> builder)
    {
        builder.HasKey(x => new
        {
            x.UserId,
            x.GuildId,
            x.At,
        });

        builder
            .HasDiscriminator<string>("Type")
            .HasValue<EarnedXp>("Earned")
            .HasValue<AwardedXp>("Awarded")
            .HasValue<ReclaimedXp>("Reclaimed")
            .HasValue<MigratedXp>("Migrated")
            .HasValue<CompactedXp>("EarnedCompacted");

        builder.Property(x => x.RawXp).HasColumnName("Xp").IsRequired();

        builder.Property(x => x.At).IsRequired();

        builder
            .HasIndex(x => new
            {
                x.UserId,
                x.GuildId,
                x.RawXp,
            })
            .HasDatabaseName("IX_XpHistory_UserId_GuildId_Xp");
    }
}

[ExcludeFromCodeCoverage]
internal sealed class AwardedXpConfiguration : IEntityTypeConfiguration<AwardedXp>
{
    public void Configure(EntityTypeBuilder<AwardedXp> builder)
    {
        builder.Property(x => x.AwarderId).HasColumnName("AwarderId");
    }
}

[ExcludeFromCodeCoverage]
internal sealed class ReclaimedXpConfiguration : IEntityTypeConfiguration<ReclaimedXp>
{
    public void Configure(EntityTypeBuilder<ReclaimedXp> builder) =>
        builder.Property(x => x.ModeratorId).HasColumnName("AwarderId");
}
