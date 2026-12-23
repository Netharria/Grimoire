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

/// <summary>The schema the settings tables are in.</summary>
internal static class SettingsSchema
{
    public const string Name = "Settings";
}

/// <summary>Guild settings as versioned documents.</summary>
[ExcludeFromCodeCoverage]
internal sealed class GuildSettingRowConfiguration : IEntityTypeConfiguration<GuildSettingRow>
{
    public void Configure(EntityTypeBuilder<GuildSettingRow> builder)
    {
        builder.HasKey(row => new
        {
            row.GuildId,
            row.Document,
            row.Version,
        });
        builder.Property(row => row.GuildId).ValueGeneratedNever();
        builder.Property(row => row.Document).HasConversion<string>().HasMaxLength(32);
        builder.Property(row => row.Version).ValueGeneratedNever();
        builder.Property(row => row.Value).HasColumnType("jsonb");
        builder.Property(row => row.SetBy);

        builder.ToTable("GuildSettings", SettingsSchema.Name, table =>
        {
            table.HasCheckConstraint("CK_GuildSettings_Version", "\"Version\" >= 1");
            table.HasCheckConstraint(
                "CK_GuildSettings_Value",
                "jsonb_typeof(\"Value\") = 'object'"
            );
        });
    }
}

/// <summary>The columns and rules the three state tables share.</summary>
internal static class ItemRowConfiguration
{
    public const string InForce = "\"State\" IN ('Pending', 'Active')";

    /// <summary>Which fields each state requires, as <see cref="ItemState" /> holds them.</summary>
    private const string StateRule = """
        ("State" = 'Pending' AND "ActivatedAt" IS NULL AND "EndedAt" IS NULL AND "RemovedBy" IS NULL AND "RemoveReason" IS NULL)
        OR ("State" = 'Active' AND "ActivatedAt" IS NOT NULL AND "EndedAt" IS NULL AND "RemovedBy" IS NULL AND "RemoveReason" IS NULL)
        OR ("State" = 'Expired' AND "EndedAt" IS NOT NULL AND "RemovedBy" IS NULL AND "RemoveReason" IS NULL)
        OR ("State" = 'Removed' AND "EndedAt" IS NOT NULL AND "RemovedBy" IS NOT NULL)
        """;

    /// <summary>Maps the row to <paramref name="table" /> with the columns, index and state rule every state table has.</summary>
    public static void ConfigureItem<T>(this EntityTypeBuilder<T> builder, string table)
        where T : ItemRow
    {
        builder.Property(row => row.GuildId);
        builder.Property(row => row.State).HasMaxLength(16);
        builder.Property(row => row.RemovedBy);
        builder
            .Property(row => row.RemoveReason)
            .HasConversion(
                reason => reason == null ? null : reason.Value.Value,
                value => value == null ? null : ModerationReason.FromDatabase(value)
            )
            .HasMaxLength(1000);

        builder
            .HasIndex(row => row.EndTime)
            .HasDatabaseName($"IX_{table}_EndTime")
            .HasFilter(InForce);

        builder.ToTable(table, SettingsSchema.Name, t =>
            t.HasCheckConstraint($"CK_{table}_State", StateRule)
        );
    }

    /// <summary>
    ///     The outbox's retry columns, on every state table. <paramref name="failures" /> is the
    ///     <see cref="ItemFailure" /> names the table may hold. <c>Attempts</c> defaults to 0.
    /// </summary>
    public static void ConfigureRetry<T>(
        this EntityTypeBuilder<T> builder,
        string table,
        params ItemFailure[] failures
    )
        where T : ItemRow
    {
        builder.Property(row => row.Attempts).HasDefaultValue(0);
        builder.Property(row => row.LastFailure).HasMaxLength(16);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint($"CK_{table}_Attempts", "\"Attempts\" >= 0");
            t.HasCheckConstraint(
                $"CK_{table}_LastFailure",
                $"\"LastFailure\" IN ({string.Join(", ", failures.Select(failure => $"'{failure}'"))})"
            );
        });
    }

    public static PropertyBuilder<ModerationReason?> ConfigureReason<T>(
        this EntityTypeBuilder<T> builder
    )
        where T : class =>
        builder
            .Property<ModerationReason?>("Reason")
            .HasConversion(
                reason => reason == null ? null : reason.Value.Value,
                value => value == null ? null : ModerationReason.FromDatabase(value)
            )
            .HasMaxLength(1000);
}

[ExcludeFromCodeCoverage]
internal sealed class MuteRowConfiguration : IEntityTypeConfiguration<MuteRow>
{
    public void Configure(EntityTypeBuilder<MuteRow> builder)
    {
        builder.HasKey(row => row.SinId);
        builder.Property(row => row.SinId).ValueGeneratedNever();
        builder.Property(row => row.UserId);
        builder.Property(row => row.MuteRoleId);
        builder.ConfigureItem("Mutes");

        builder.ConfigureRetry(
            "Mutes",
            ItemFailure.TargetGone,
            ItemFailure.RoleGone,
            ItemFailure.Refused,
            ItemFailure.Defect,
            ItemFailure.BotRemoved
        );

        builder
            .HasIndex(row => new { row.GuildId, row.UserId })
            .HasDatabaseName("IX_Mutes_InForce")
            .IsUnique()
            .HasFilter(ItemRowConfiguration.InForce);
    }
}

[ExcludeFromCodeCoverage]
internal sealed class ChannelLockRowConfiguration : IEntityTypeConfiguration<ChannelLockRow>
{
    public void Configure(EntityTypeBuilder<ChannelLockRow> builder)
    {
        builder.HasKey(row => new
        {
            row.GuildId,
            row.ChannelId,
            row.SetAt,
        });
        builder.Property(row => row.ChannelId).ValueGeneratedNever();
        builder.ConfigureReason();
        builder
            .Property(row => row.PreviouslyAllowed)
            .HasConversion(
                value => value.Permissions,
                value => new PreviouslyAllowedPermissions(value)
            );
        builder
            .Property(row => row.PreviouslyDenied)
            .HasConversion(
                value => value.Permissions,
                value => new PreviouslyDeniedPermissions(value)
            );
        builder.ConfigureItem("ChannelLocks");

        builder.ConfigureRetry(
            "ChannelLocks",
            ItemFailure.TargetGone,
            ItemFailure.Refused,
            ItemFailure.Defect,
            ItemFailure.BotRemoved
        );

        builder
            .HasIndex(row => new { row.GuildId, row.ChannelId })
            .HasDatabaseName("IX_ChannelLocks_InForce")
            .IsUnique()
            .HasFilter(ItemRowConfiguration.InForce);
    }
}

[ExcludeFromCodeCoverage]
internal sealed class ThreadLockRowConfiguration : IEntityTypeConfiguration<ThreadLockRow>
{
    public void Configure(EntityTypeBuilder<ThreadLockRow> builder)
    {
        builder.HasKey(row => new
        {
            row.GuildId,
            row.ChannelId,
            row.SetAt,
        });
        builder.Property(row => row.ChannelId).ValueGeneratedNever();
        builder.ConfigureReason();
        builder.ConfigureItem("ThreadLocks");

        builder.ConfigureRetry("ThreadLocks", ItemFailure.TargetGone);

        builder
            .HasIndex(row => new { row.GuildId, row.ChannelId })
            .HasDatabaseName("IX_ThreadLocks_InForce")
            .IsUnique()
            .HasFilter(ItemRowConfiguration.InForce);
    }
}

[ExcludeFromCodeCoverage]
internal sealed class SettingsScanRowConfiguration : IEntityTypeConfiguration<SettingsScanRow>
{
    public void Configure(EntityTypeBuilder<SettingsScanRow> builder)
    {
        builder.ToTable("SettingsScans", SettingsSchema.Name);
        builder.HasKey(row => row.GuildId);
        builder.Property(row => row.GuildId).ValueGeneratedNever();
    }
}
