// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Functional.Settings;

/// <summary><c>Settings&lt;RT&gt;</c> against <see cref="FakeSettings" />.</summary>
public sealed class SettingsEffectsTests
{
    private static readonly GuildId _guild = new(10);
    private static readonly ModeratorId _moderator = new(30);

    private readonly TestEnv _env = new();

    [Fact]
    public async Task General_IsOn_WithoutARead()
    {
        (await this._env.Run(Settings<GrimoireRuntime>.IsEnabled(_guild, Module.General)))
            .ShouldSucceed()
            .ShouldBeTrue();

        this._env.Journal.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task AModule_IsWhatTheModulesDocumentSays()
    {
        this._env.Settings.Has(_guild, new ModuleStates { UserLog = true });

        (await this._env.Run(Settings<GrimoireRuntime>.IsEnabled(_guild, Module.UserLog)))
            .ShouldSucceed()
            .ShouldBeTrue();
        (await this._env.Run(Settings<GrimoireRuntime>.IsEnabled(_guild, Module.Leveling)))
            .ShouldSucceed()
            .ShouldBeFalse();
    }

    [Fact]
    public async Task WhenEnabled_ForAModuleThatIsOff_ReadsOnlyTheModuleStates()
    {
        this._env.Settings.Has(_guild, new LevelingConfig { LogChannel = new ChannelId(5) });

        (await this._env.Run(Settings<GrimoireRuntime>.WhenEnabled<LevelingConfig>(_guild)))
            .ShouldSucceed()
            .IsNone.ShouldBeTrue();

        this._env.Journal.Entries.ShouldBe(["settings.read Modules"]);
    }

    [Fact]
    public async Task WhenEnabled_ForAModuleThatIsOn_ReadsItsDocument()
    {
        this._env.Settings.Has(_guild, new ModuleStates { Leveling = true })
            .Has(_guild, new LevelingConfig { LogChannel = new ChannelId(5) });

        (await this._env.Run(Settings<GrimoireRuntime>.WhenEnabled<LevelingConfig>(_guild)))
            .ShouldSucceed()
            .ShouldBe(Some(new LevelingConfig { LogChannel = new ChannelId(5) }));

        this._env.Journal.Entries.ShouldBe(["settings.read Modules", "settings.read Leveling"]);
    }

    [Fact]
    public async Task AnUpdate_IsAVersionByTheModerator_AtTheClocksTime()
    {
        (
            await this._env.Run(
                Settings<GrimoireRuntime>.Update<GeneralConfig>(_guild, _moderator, general =>
                    general with
                    {
                        UserCommandChannel = new ChannelId(7),
                    }
                )
            )
        )
            .ShouldBeSaved()
            .UserCommandChannel.ShouldBe(new ChannelId(7));

        this._env.Settings.Versions<GeneralConfig>(_guild)
            .ShouldHaveSingleItem()
            .Provenance.ShouldBe(new Provenance.SetBy(_moderator, this._env.Clock.Now));
    }

    /// <summary>A moderator command passes its call, and the version is the call's moderator's.</summary>
    [Fact]
    public async Task AnUpdate_WithACall_IsAVersionByTheCallsModerator()
    {
        var call = ModeratorCall
            .Of(CallFixture.Slash("settings"), CallFixture.Call())
            .ShouldSucceed();

        (
            await this._env.Run(
                Settings<GrimoireRuntime>.Update<GeneralConfig>(call, general =>
                    general with
                    {
                        UserCommandChannel = new ChannelId(7),
                    }
                )
            )
        )
            .ShouldBeSaved()
            .UserCommandChannel.ShouldBe(new ChannelId(7));

        this._env.Settings.Versions<GeneralConfig>(CallFixture.Guild)
            .ShouldHaveSingleItem()
            .Provenance.ShouldBe(
                new Provenance.SetBy(
                    new ModeratorId(CallFixture.Moderator.Value),
                    this._env.Clock.Now
                )
            );
    }

    [Fact]
    public async Task AnUpdate_WithACallAndAResult_IsAVersionByTheCallsModerator()
    {
        var call = ModeratorCall
            .Of(CallFixture.Slash("settings"), CallFixture.Call())
            .ShouldSucceed();

        (
            await this._env.Run(
                Settings<GrimoireRuntime>.Update<ModuleStates, bool>(call, modules =>
                    Fin.Succ((modules.With(ToggleableModule.Leveling, true), true))
                )
            )
        )
            .ShouldBeSaved()
            .ShouldBeTrue();

        this._env.Settings.Versions<ModuleStates>(CallFixture.Guild)
            .ShouldHaveSingleItem()
            .Provenance.ShouldBe(
                new Provenance.SetBy(
                    new ModeratorId(CallFixture.Moderator.Value),
                    this._env.Clock.Now
                )
            );
    }

    [Fact]
    public async Task EachOperation_IsItsOwnSpan_WithTheDocumentAndGuild()
    {
        await this._env.Run(Settings<GrimoireRuntime>.Read<UserLogConfig>(_guild));
        await this._env.Run(
            Settings<GrimoireRuntime>.Update<UserLogConfig>(_guild, _moderator, userLog =>
                userLog with
                {
                    JoinLogChannel = new ChannelId(1),
                }
            )
        );
        await this._env.Run(Settings<GrimoireRuntime>.History<UserLogConfig>(_guild, 11));

        this._env.Telemetry.Spans.Map(span => span.Name)
            .ShouldBe([
                "settings UserLog.Read",
                "settings UserLog.Write",
                "settings UserLog.History",
            ]);
        var read = this._env.Telemetry.Single("settings UserLog.Read");
        read.Operation.Tags.Find("grimoire.settings.document").ShouldBe(Some<object>("UserLog"));
        read.Operation.Tags.Find("grimoire.guild.id").ShouldBe(Some<object>("10"));
    }

    [Fact]
    public async Task AFailedRead_FailsWithItsCase()
    {
        this._env.Settings.Fails<ModuleStates>(new Unavailable("down"));

        (await this._env.Run(Settings<GrimoireRuntime>.IsEnabled(_guild, Module.Moderation)))
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();
    }
}
