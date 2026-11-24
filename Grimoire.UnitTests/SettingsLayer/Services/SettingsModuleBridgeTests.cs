// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json;
using Grimoire.Settings;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;

namespace Grimoire.UnitTests.SettingsLayer.Services;

/// <summary>The bridge for unported callers (spec 3.1, section 2.5), over <see cref="FakeSettings" />.</summary>
public sealed class SettingsModuleBridgeTests
{
    private static readonly GuildId _guild = new(10);
    private static readonly ModeratorId _moderator = new(30);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly Journal _journal = new();
    private readonly FakeSettings _settings;
    private readonly SettingsModule _module;
    private readonly RecordingLogger<SettingsModule> _logger = new();

    public SettingsModuleBridgeTests()
    {
        this._settings = new FakeSettings(this._journal);
        this._module = new SettingsModule(this._settings, new NoDatabase(), this._logger);
    }

    [Fact]
    public async Task General_IsOn_WithoutARead()
    {
        (await this._module.IsModuleEnabled(Module.General, _guild, Token)).ShouldSucceed().ShouldBeTrue();
        this._journal.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARead_GoesThroughTheCapability()
    {
        this._settings.Has(_guild, new ModuleStates { MessageLog = true });

        (await this._module.IsModuleEnabled(Module.MessageLog, _guild, Token)).ShouldSucceed().ShouldBeTrue();
        this._journal.Entries.ShouldBe(["settings.read Modules"]);
    }

    [Fact]
    public async Task AnExpectedCase_PassesThrough()
    {
        this._settings.Fails(new Unavailable("down"));

        (await this._module.IsModuleEnabled(Module.Leveling, _guild, Token)).ShouldFail().ShouldBeOfType<Unavailable>()
            .Message.ShouldBe("down");
    }

    [Fact]
    public async Task ADefect_BecomesUnavailable_WithTheBridgesMessage()
    {
        // The old reply helpers show an error's message; a defect's is an exception's.
        this._settings.Fails(Error.New(new JsonException("bad document")));

        var error = (await this._module.GetAutoPardonDuration(_guild, Token)).ShouldFail().ShouldBeOfType<Unavailable>();
        error.Message.ShouldBe($"Failed when retrieving the Moderation settings for guild {_guild}");
        var (level, _, exception) = this._logger.Entries.ShouldHaveSingleItem();
        level.ShouldBe(Microsoft.Extensions.Logging.LogLevel.Error);
        exception.ShouldBeOfType<JsonException>();
    }

    [Fact]
    public async Task AWrite_IsByTheModerator_AndUnchangedCarriesNoWording()
    {
        (await this._module.SetModuleState(Module.Leveling, _guild, _moderator, true, Token)).ShouldBeSaved();
        (await this._module.SetModuleState(Module.Leveling, _guild, _moderator, true, Token)).ShouldBeUnchanged();

        this._settings.Versions<ModuleStates>(_guild).ShouldHaveSingleItem().Provenance
            .ShouldBeOfType<Provenance.SetBy>().Moderator.ShouldBe(_moderator);
    }

    [Fact]
    public async Task IgnoringNothing_IsUnchanged_WithoutAWrite()
    {
        (await this._module.IgnoreXpAsync(_guild, _moderator, new HashSet<XpTarget>(), Token)).ShouldBeUnchanged();
        this._journal.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task RemovingNoDiagnosticsIgnores_IsNotFound()
        => (await this._module.RemoveDiagnosticsIgnoredItemsAsync(_guild, _moderator,
                [new DiagnosticsTarget.Role(new RoleId(1))], Token))
            .ShouldFail().ShouldBeOfType<NotFound>().Message.ShouldBe("None of those roles or members are ignored.");

    [Fact]
    public async Task ShouldLogMessage_InAGuildWithTheMessageLogOff_IsFalse_WithoutReadingTheOverrides()
    {
        (await this._module.ShouldLogMessage(new ChannelId(1), _guild, new Dictionary<ChannelId, ChannelId?>(), Token))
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
