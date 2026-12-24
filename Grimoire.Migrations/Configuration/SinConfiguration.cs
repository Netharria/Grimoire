// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Diagnostics.CodeAnalysis;
using Grimoire.Migrations.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sin = Grimoire.Migrations.Model.Sin;

namespace Grimoire.Migrations.Configuration;

[ExcludeFromCodeCoverage]
internal sealed class SinConfiguration : IEntityTypeConfiguration<Sin>
{
    public void Configure(EntityTypeBuilder<Sin> builder)
    {
        builder.HasKey(sin => sin.Id);
        builder
            .Property(sin => sin.Id)
            .UseIdentityAlwaysColumn()
            .UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Property(sin => sin.SinOn).HasDefaultValueSql("now()");

        builder
            .HasIndex(sin => new
            {
                sin.UserId,
                sin.GuildId,
                sin.SinOn,
            })
            .HasDatabaseName("IX_Sin_UserId_GuildId_SinOn");

        builder
            .HasIndex(sin => new
            {
                sin.Actor,
                sin.GuildId,
                sin.SinType,
            })
            .HasDatabaseName("IX_Sin_ModeratorId_GuildId_SinType");

        builder
            .Property(e => e.Actor)
            .HasConversion<ModerationActorConverter>()
            .HasColumnName("ModeratorId")
            .IsRequired(false);
    }
}
