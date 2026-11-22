// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings;
using Grimoire.Settings.Services;
using Grimoire.UnitTests.Functional.Fakes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Grimoire.UnitTests.SettingsLayer.Services;

/// <summary>
///     <see cref="SettingsModule" /> over <see cref="FakeSettings" />, for tests of the rules its document methods
///     apply. The mute methods need the database, so they aren't reachable here.
/// </summary>
internal static class BridgeModules
{
    public static SettingsModule Create() => Create(new FakeSettings(new Journal()));

    public static SettingsModule Create(FakeSettings settings) =>
        new(settings, new NoDatabase(), NullLogger<SettingsModule>.Instance);

    /// <summary>The document methods never open a context.</summary>
    internal sealed class NoDatabase : IDbContextFactory<SettingsDbContext>
    {
        public SettingsDbContext CreateDbContext() =>
            throw new InvalidOperationException("The bridge's document methods must not use EF.");
    }
}
