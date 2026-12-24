// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Migrations.Model;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Grimoire.Migrations.Configuration;

internal sealed class AvatarConfiguration : IEntityTypeConfiguration<Avatar>
{
    public void Configure(EntityTypeBuilder<Avatar> builder)
    {
        builder.HasKey(x => new
        {
            x.UserId,
            x.GuildId,
            x.Timestamp,
        });
        builder
            .Property(e => e.FileName)
            .HasMaxLength(2048)
            .HasConversion(
                avatarFileName => avatarFileName.ToString(),
                value => AvatarUrl.FromDatabase(value)
            )
            .IsRequired();

        builder.Property(x => x.Timestamp).HasDefaultValueSql("now()");
    }
}
