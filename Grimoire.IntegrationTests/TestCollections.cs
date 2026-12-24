// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.IntegrationTests;

/// <summary>
///     The names of the test collections that use <see cref="GrimoireCoreFactory" />. Each collection has its own
///     database and runs beside the others, except <see cref="Serial" />, which runs alone.
/// </summary>
public static class TestCollections
{
    public const string CustomCommands = "Custom commands";
    public const string Database = "Database";
    public const string Leveling = "Leveling";
    public const string Logging = "Logging";
    public const string Moderation = "Moderation";
    public const string Shared = "Shared";
    public const string SharedSettings = "Shared settings";

    /// <summary>
    ///     Tests that run alone: those that measure real time, such as rates and message spacing, and those whose bot
    ///     adds commands of its own.
    /// </summary>
    public const string Serial = "Serial";
}

[CollectionDefinition(TestCollections.CustomCommands)]
public sealed class CustomCommandsCollection : ICollectionFixture<GrimoireCoreFactory>;

[CollectionDefinition(TestCollections.Database)]
public sealed class DatabaseCollection : ICollectionFixture<GrimoireCoreFactory>;

[CollectionDefinition(TestCollections.Leveling)]
public sealed class LevelingCollection : ICollectionFixture<GrimoireCoreFactory>;

[CollectionDefinition(TestCollections.Logging)]
public sealed class LoggingCollection : ICollectionFixture<GrimoireCoreFactory>;

[CollectionDefinition(TestCollections.Moderation)]
public sealed class ModerationCollection : ICollectionFixture<GrimoireCoreFactory>;

[CollectionDefinition(TestCollections.Shared)]
public sealed class SharedCollection : ICollectionFixture<GrimoireCoreFactory>;

[CollectionDefinition(TestCollections.SharedSettings)]
public sealed class SharedSettingsCollection : ICollectionFixture<GrimoireCoreFactory>;

[CollectionDefinition(TestCollections.Serial, DisableParallelization = true)]
public sealed class SerialCollection : ICollectionFixture<GrimoireCoreFactory>;
