// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Data.Conventions;
using Grimoire.Settings;
using Microsoft.EntityFrameworkCore;

namespace Grimoire.Migrations;

/// <summary>
///     The one context that migrates the database: the <c>public</c> and <c>Settings</c> schemas as one ordered
///     chain. Its model is the runtime context's model and the <c>Settings</c> model, built by the same code. Never
///     queried.
/// </summary>
public sealed class GrimoireMigrationsDbContext(DbContextOptions<GrimoireMigrationsDbContext> options)
    : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        => configurationBuilder.ConfigureStronglyTypedIds();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        GrimoireModel.Configure(modelBuilder);
        SettingsModel.Configure(modelBuilder);
    }
}
