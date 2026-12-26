// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Grimoire.UnitTests.Database;

/// <summary>
///     <c>GrimoireSchema</c> converts main's id columns to bigint, one statement per table. Its list is exactly the
///     snowflake columns of the public tables that came from main, read from the model.
/// </summary>
public sealed class GrimoireSchemaMigrationTests
{
    /// <summary>Tables created after main, with bigint ids from the start: they are not converted.</summary>
    private static readonly string[] _createdAfterMain =
    [
        "SinReasonHistory",
        "CustomCommandUsages",
        "PardonReasonHistory",
        "GuildIssues",
    ];

    /// <summary>Main's tables that are converted, then dropped by a later migration: no longer in the model.</summary>
    private static readonly string[] _droppedLater = ["OldLogMessages"];

    private static readonly Type[] _snowflakes =
    [
        typeof(MessageId),
        typeof(UserId),
        typeof(ModeratorId),
        typeof(GuildId),
        typeof(ChannelId),
        typeof(RoleId),
        typeof(AttachmentId),
        typeof(ModerationActor),
    ];

    [Fact]
    public void TheConvertedColumns_AreExactlyMainsSnowflakeColumns()
    {
        using var merged = new GrimoireMigrationsDbContext(
            new DbContextOptionsBuilder<GrimoireMigrationsDbContext>()
                .UseNpgsql("Host=unused")
                .EnableServiceProviderCaching(false)
                .Options
        );
        var model = merged.GetService<IDesignTimeModel>().Model.GetRelationalModel();

        var expected = model
            .Tables.Where(table => table.Schema is null && !_createdAfterMain.Contains(table.Name))
            .SelectMany(table =>
                table
                    .Columns.Where(column =>
                        column.PropertyMappings.Any(mapping => IsSnowflake(mapping.Property))
                    )
                    .Select(column => $"{ByMainsName(table.Name)}.{column.Name}")
            )
            .Order();

        var converted = GrimoireSchema
            .BigintColumns.Where(entry => !_droppedLater.Contains(entry.Table))
            .SelectMany(entry => entry.Columns.Select(column => $"{entry.Table}.{column}"))
            .Order();

        converted.ShouldBe(expected);
    }

    /// <summary>No id column in either schema is numeric.</summary>
    [Fact]
    public void NoColumnInEitherSchema_IsNumeric()
    {
        using var merged = new GrimoireMigrationsDbContext(
            new DbContextOptionsBuilder<GrimoireMigrationsDbContext>()
                .UseNpgsql("Host=unused")
                .EnableServiceProviderCaching(false)
                .Options
        );
        var model = merged.GetService<IDesignTimeModel>().Model.GetRelationalModel();

        model
            .Tables.SelectMany(table =>
                table
                    .Columns.Where(column =>
                        column.StoreType.StartsWith("numeric", StringComparison.Ordinal)
                    )
                    .Select(column => $"{table.Schema}.{table.Name}.{column.Name}")
            )
            .ShouldBeEmpty();
    }

    private static bool IsSnowflake(IProperty property) =>
        _snowflakes.Contains(Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType);

    /// <summary>The table's name as main had it: the name the migration converts it under.</summary>
    private static string ByMainsName(string table) =>
        table == "ServerDisplayNameHistory" ? "NicknameHistory" : table;
}
