// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json;
using Grimoire.Settings;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Helpers;
using Grimoire.Settings.Services;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ZiggyCreatures.Caching.Fusion;

namespace Grimoire.UnitTests.SettingsLayer.Services;

/// <summary>The bridge for unported callers (spec 3.1, section 2.5), over <see cref="FakeSettings" />.</summary>
public sealed class SettingsModuleBridgeTests : IDisposable
{
    private static readonly GuildId Guild = new(10);
    private static readonly ModeratorId Moderator = new(30);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly Journal _journal = new();
    private readonly ServiceProvider _services;
    private readonly FakeSettings _settings;
    private readonly SettingsModule _module;
    private readonly RecordingLogger<SettingsModule> _logger = new();

    public SettingsModuleBridgeTests()
    {
        this._settings = new FakeSettings(this._journal);
        var services = new ServiceCollection();
        services.AddFusionCache(SettingsCache.Name);
        this._services = services.BuildServiceProvider();
        this._module = new SettingsModule(this._settings, new NoDatabase(),
            this._services.GetRequiredService<IFusionCacheProvider>(), this._logger);
    }

    public void Dispose() => this._services.Dispose();

    [Fact]
    public async Task General_IsOn_WithoutARead()
    {
        (await this._module.IsModuleEnabled(Module.General, Guild, Token)).ShouldSucceed().ShouldBeTrue();
        this._journal.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARead_GoesThroughTheCapability()
    {
        this._settings.Has(Guild, new ModuleStates { MessageLog = true });

        (await this._module.IsModuleEnabled(Module.MessageLog, Guild, Token)).ShouldSucceed().ShouldBeTrue();
        this._journal.Entries.ShouldBe(["settings.read Modules"]);
    }

    [Fact]
    public async Task AnExpectedCase_PassesThrough()
    {
        this._settings.Fails(new Unavailable("down"));

        (await this._module.IsModuleEnabled(Module.Leveling, Guild, Token)).ShouldFail().ShouldBeOfType<Unavailable>()
            .Message.ShouldBe("down");
    }

    [Fact]
    public async Task ADefect_BecomesUnavailable_WithTheBridgesMessage()
    {
        // The old reply helpers show an error's message; a defect's is an exception's.
        this._settings.Fails(Error.New(new JsonException("bad document")));

        var error = (await this._module.GetAutoPardonDuration(Guild, Token)).ShouldFail().ShouldBeOfType<Unavailable>();
        error.Message.ShouldBe($"Failed when retrieving the Moderation settings for guild {Guild}");
        var (level, _, exception) = this._logger.Entries.ShouldHaveSingleItem();
        level.ShouldBe(Microsoft.Extensions.Logging.LogLevel.Error);
        exception.ShouldBeOfType<JsonException>();
    }

    [Fact]
    public async Task AWrite_IsByTheModerator_AndUnchangedCarriesNoWording()
    {
        (await this._module.SetModuleState(Module.Leveling, Guild, Moderator, true, Token)).ShouldBeSaved();
        (await this._module.SetModuleState(Module.Leveling, Guild, Moderator, true, Token)).ShouldBeUnchanged();

        this._settings.Versions<ModuleStates>(Guild).ShouldHaveSingleItem().Provenance
            .ShouldBeOfType<Provenance.SetBy>().Moderator.ShouldBe(Moderator);
    }

    [Fact]
    public async Task IgnoringNothing_IsUnchanged_WithoutAWrite()
    {
        (await this._module.IgnoreXpAsync(Guild, Moderator, new System.Collections.Generic.HashSet<XpTarget>(), Token)).ShouldBeUnchanged();
        this._journal.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task RemovingNoDiagnosticsIgnores_IsNotFound()
        => (await this._module.RemoveDiagnosticsIgnoredItemsAsync(Guild, Moderator,
                [new DiagnosticsTarget.Role(new RoleId(1))], Token))
            .ShouldFail().ShouldBeOfType<NotFound>().Message.ShouldBe("None of those roles or members are ignored.");

    [Fact]
    public async Task ShouldLogMessage_InAGuildWithTheMessageLogOff_IsFalse_WithoutReadingTheOverrides()
    {
        (await this._module.ShouldLogMessage(new ChannelId(1), Guild, new Dictionary<ChannelId, ChannelId?>(), Token))
            .ShouldSucceed().ShouldBeFalse();
        this._journal.Entries.ShouldBe(["settings.read Modules"]);
    }

    /// <summary>The document methods never open a context; mutes and locks aren't tested here.</summary>
    private sealed class NoDatabase : IDbContextFactory<SettingsDbContext>
    {
        public SettingsDbContext CreateDbContext() =>
            throw new InvalidOperationException("The bridge's document methods must not use EF.");
    }
}
