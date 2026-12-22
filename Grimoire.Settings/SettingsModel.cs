// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Data.Conventions;
using Microsoft.EntityFrameworkCore;

namespace Grimoire.Settings;

/// <summary>The <c>Settings</c> schema's model, which the migrations context builds.</summary>
public static class SettingsModel
{
    public const string Schema = "Settings";

    /// <summary>
    ///     Builds the settings entities, each table named in its configuration, and puts each table in
    ///     <see cref="Schema" /> explicitly, whatever the context's default schema.
    /// </summary>
    public static void Configure(ModelBuilder modelBuilder)
    {
        var assembly = typeof(SettingsModel).Assembly;
        modelBuilder.ApplyConfigurationsFromAssembly(assembly);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            if (entityType.ClrType.Assembly == assembly && entityType.GetTableName() is not null)
                entityType.SetSchema(Schema);

        modelBuilder.FixConstraintNames(type => type.Assembly == assembly);
    }
}
