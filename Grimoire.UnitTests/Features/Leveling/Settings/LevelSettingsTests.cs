// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Leveling.Settings;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Grimoire.Structs;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Leveling.Settings;

/// <summary><c>/LevelSettings View</c> and <c>Set</c> against the fake runtime.</summary>
public sealed class LevelSettingsTests
{
    private static readonly ChannelId _levelUp = new(70);
    private static readonly ChannelId _gone = new(71);

    private readonly TestEnv _env = new();

    private static ModeratorCall TheCall =>
        ModeratorCall.Of(Slash("LevelSettings"), Call()).ShouldSucceed();

    private Task<Fin<Reply>> View() =>
        this._env.Run(ViewLevelSettings<GrimoireRuntime>.Run(TheCall));

    private Task<Fin<Reply>> Set(LevelSettingsOptions setting, int value) =>
        this._env.Run(
            SetLevelSetting<GrimoireRuntime>.Run(
                SetLevelSettingRequest
                    .Validate(
                        Slash("LevelSettings Set"),
                        new SetLevelSettingInput(Call(), setting, value)
                    )
                    .ShouldSucceed()
            )
        );

    [Fact]
    public async Task View_ShowsEachSettingByWhatItDoes_AndALogThatIsOffAsOff()
    {
        this._env.Settings.Has(Guild, new ModuleStates { Leveling = true });

        var reply = await this.View().ShouldSucceed();

        reply.Embed.Author!.Name.ShouldBe(LevelSettingsEmbeds.SettingsTitle);
        reply.Embed.Description.ShouldBe(
            "**Module Enabled:** True\n**XP per message:** 5\n**XP cooldown:** 3 minutes\n**Level base:** 15\n"
                + "**Level modifier:** 50\n**Level-up log:** Off\n**Reward log:** Off"
        );
    }

    [Fact]
    public async Task View_ShowsALogChannel_AndOneThatWasDeleted_WithItsId()
    {
        this._env.Discord.Has(
            new ChannelSnapshot(_levelUp, Guild, "levels", DiscordChannelType.Text, None)
        );
        this._env.Settings.Has(
            Guild,
            new LevelingConfig { LogChannel = _levelUp, RewardLogChannel = _gone }
        );

        var reply = await this.View().ShouldSucceed();

        reply.Embed.Description!.ShouldContain($"**Level-up log:** <#{_levelUp}>");
        reply.Embed.Description!.ShouldContain($"**Reward log:** deleted channel (`{_gone}`)");
    }

    [Fact]
    public async Task View_WithTheModuleOff_StillShowsTheSettings()
    {
        this._env.Settings.Has(
            Guild,
            new LevelingConfig { XpGainAmount = XpGainAmount.Create(9).ShouldSucceed() }
        );

        var reply = await this.View().ShouldSucceed();

        reply.Embed.Description!.ShouldStartWith(
            "**Module Enabled:** False\n**XP per message:** 9"
        );
    }

    [Fact]
    public async Task View_WhenAChannelLookupFails_Fails()
    {
        this._env.Settings.Has(Guild, new LevelingConfig { LogChannel = _levelUp });
        this._env.Discord.Fails("Discord.GetChannel", FakeDiscord.Outage());

        (await this.View()).ShouldFail().ShouldBeOfType<Unavailable>();
    }

    [Fact]
    public async Task Set_ANewValue_SaysSo_AndLogsWhoSetIt()
    {
        var reply = await this.Set(LevelSettingsOptions.TextTime, 10).ShouldSucceed();

        reply.Embed.Description.ShouldBe("The XP cooldown is now 10 minutes.");
        reply
            .Log.Map(log => log.Message.Embeds.Single().Description ?? "")
            .ShouldBe(Some($"<@{Moderator}> set the XP cooldown to 10 minutes."));
        this._env.Settings.Versions<LevelingConfig>(Guild)
            .Single()
            .Document.XpTimeout!.Value.Value.ShouldBe(TimeSpan.FromMinutes(10));
    }

    [Theory]
    [InlineData(LevelSettingsOptions.Amount, 12, "XP per message is now 12.")]
    [InlineData(LevelSettingsOptions.Base, 30, "The level base is now 30.")]
    [InlineData(LevelSettingsOptions.Modifier, 75, "The level modifier is now 75.")]
    [InlineData(LevelSettingsOptions.TextTime, 1, "The XP cooldown is now 1 minute.")]
    public async Task Set_NamesEachSetting_AsViewDoes(
        LevelSettingsOptions setting,
        int value,
        string expected
    ) => (await this.Set(setting, value).ShouldSucceed()).Embed.Description.ShouldBe(expected);

    [Fact]
    public async Task Set_TheValueItAlreadyHas_SaysSo_AndIsNotLogged()
    {
        this._env.Settings.Has(
            Guild,
            new LevelingConfig { XpGainAmount = XpGainAmount.Create(5).ShouldSucceed() }
        );

        var reply = await this.Set(LevelSettingsOptions.Amount, 5).ShouldSucceed();

        reply.Embed.Description.ShouldBe("XP per message is already 5.");
        reply.Embed.Color.ShouldBe(GrimoireColor.Yellow);
        reply.Log.IsNone.ShouldBeTrue();
        this._env.Settings.Versions<LevelingConfig>(Guild).Count.ShouldBe(1);
    }

    [Fact]
    public void Set_OutOfRange_IsRefusedBeforeAnything() =>
        SetLevelSettingRequest
            .Validate(
                Slash("LevelSettings Set"),
                new SetLevelSettingInput(Call(), LevelSettingsOptions.Base, 501)
            )
            .ShouldFail()
            .Message.ShouldBe("Level scaling base must be a value between 1 and 500.");
}
