// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Leveling.Settings;
using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared.Commands;

/// <summary>Pointing a log at a channel: the option, the bot's check, the write and the wording.</summary>
public sealed class LogChannelSettingTests
{
    private static readonly ChannelId _here = new(20);
    private static readonly ChannelId _levels = new(70);

    private static readonly DiscordPermissions _canPost = new(
        DiscordPermission.SendMessages,
        DiscordPermission.EmbedLinks
    );

    private readonly TestEnv _env = new();

    public LogChannelSettingTests()
    {
        Seed(this._env.Discord);
        this._env.Discord.Has(Channel(_here))
            .Has(Channel(_levels))
            .HasPermissions(_here, BotId, _canPost)
            .HasPermissions(_levels, BotId, _canPost);
    }

    private ChannelId? Stored =>
        this
            ._env.Settings.Versions<LevelingConfig>(Guild)
            .Last.Map(version => version.Document.LogChannel)
            .IfNone((ChannelId?)null);

    private static ChannelSnapshot Channel(
        ChannelId id,
        DiscordChannelType type = DiscordChannelType.Text
    ) => new(id, Guild, "channel", type, None);

    private Task<Fin<Reply>> Run(
        ChannelOption option,
        ChannelSnapshot? picked = null,
        LogChannelKind? log = null
    ) => this.Run(new ChannelPick(option, None), picked, log);

    private Task<Fin<Reply>> Run(
        ChannelPick pick,
        ChannelSnapshot? picked = null,
        LogChannelKind? log = null
    ) =>
        this._env.Run(
            LogChannelSetting<GrimoireRuntime>.Set<LevelingConfig>(
                LogChannelRequest
                    .Validate(
                        Slash("LevelSettings LogSet"),
                        new LogChannelInput(Call(), pick, Optional(picked)),
                        log ?? LevelLogs.LevelUp
                    )
                    .ShouldSucceed()
            )
        );

    private static ChannelPick Named(ChannelId id) => new(ChannelOption.SelectChannel, Some(id));

    private static string Refusal(ChannelSnapshot channel, DiscordPermissions bot) =>
        LogChannelCheck.Of(channel, bot, LogChannelKind.EmbedNeeds, BotId).ShouldFail().Message;

    [Fact]
    public void SelectChannel_WithoutAChannel_IsRefused() =>
        ChannelChoice
            .Of(ChannelOption.SelectChannel, None, _here)
            .ShouldFail()
            .Message.ShouldBe(ChannelChoice.NoChannel);

    [Fact]
    public void CurrentChannel_IsTheChannelItRanIn() =>
        ChannelChoice
            .Of(ChannelOption.CurrentChannel, None, _here)
            .ShouldSucceed()
            .ShouldBe(new ChannelChoice.ById(_here));

    [Theory]
    [InlineData(DiscordChannelType.Category)]
    [InlineData(DiscordChannelType.GuildForum)]
    [InlineData(DiscordChannelType.GuildMedia)]
    public void AChannelThatHoldsNoMessages_IsRefused(DiscordChannelType type) =>
        Refusal(Channel(_levels, type), _canPost)
            .ShouldBe($"<#{_levels}> can't hold messages. Pick a text channel.");

    [Fact]
    public void WithoutSend_IsRefused() =>
        Refusal(Channel(_levels), new DiscordPermissions(DiscordPermission.EmbedLinks))
            .ShouldBe($"<@{BotId}> doesn't have permission to send messages in that channel.");

    [Fact]
    public void WithoutEmbedLinks_IsRefused() =>
        Refusal(Channel(_levels), new DiscordPermissions(DiscordPermission.SendMessages))
            .ShouldBe($"<@{BotId}> also needs **Embed Links** in that channel to post these logs.");

    [Fact]
    public void AThread_NeedsSendMessagesInThreads()
    {
        var thread = Channel(_levels, DiscordChannelType.PublicThread);

        Refusal(thread, _canPost)
            .ShouldBe($"<@{BotId}> doesn't have permission to send messages in that channel.");
        LogChannelCheck
            .Of(
                thread,
                new DiscordPermissions(
                    DiscordPermission.SendThreadMessages,
                    DiscordPermission.EmbedLinks
                ),
                LogChannelKind.EmbedNeeds,
                BotId
            )
            .IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task APickedChannel_IsStored_AndLogged()
    {
        var reply = await this.Run(ChannelOption.SelectChannel, Channel(_levels)).ShouldSucceed();

        reply.Embed.Description.ShouldBe($"Updated the level-up log to <#{_levels}>");
        reply
            .Log.Map(log => log.Message.Embeds.Single().Description ?? "")
            .ShouldBe(Some($"<@{Moderator}> updated the level-up log to <#{_levels}>."));
        this.Stored.ShouldBe(_levels);
    }

    [Fact]
    public async Task TheCurrentChannel_IsLookedUp_AndStored()
    {
        await this.Run(ChannelOption.CurrentChannel).ShouldSucceed();

        this.Stored.ShouldBe(_here);
    }

    [Fact]
    public async Task Off_ClearsIt_WithoutALookup()
    {
        this._env.Settings.Has(Guild, new LevelingConfig { LogChannel = _levels });
        this._env.Discord.Fails("Discord.GetChannel", FakeDiscord.Outage());

        var reply = await this.Run(ChannelOption.Off).ShouldSucceed();

        reply.Embed.Description.ShouldBe("Disabled the level-up log.");
        this.Stored.ShouldBeNull();
    }

    [Fact]
    public async Task TheChannelItIsAlreadySetTo_SaysSo_AndIsNotLogged()
    {
        this._env.Settings.Has(Guild, new LevelingConfig { LogChannel = _levels });

        var reply = await this.Run(ChannelOption.SelectChannel, Channel(_levels)).ShouldSucceed();

        reply.Embed.Description.ShouldBe($"The level-up log is already <#{_levels}>.");
        reply.Log.IsNone.ShouldBeTrue();
        this._env.Settings.Versions<LevelingConfig>(Guild).Count.ShouldBe(1);
    }

    [Fact]
    public async Task OffWhenAlreadyOff_SaysSo() =>
        (await this.Run(ChannelOption.Off).ShouldSucceed()).Embed.Description.ShouldBe(
            "The level-up log is already off."
        );

    [Fact]
    public async Task ARefusedChannel_WritesNothing()
    {
        this._env.Discord.HasPermissions(_levels, BotId, DiscordPermissions.None);

        (await this.Run(ChannelOption.SelectChannel, Channel(_levels)))
            .ShouldFail()
            .ShouldBeOfType<Invalid>();
        this._env.Settings.Versions<LevelingConfig>(Guild).ShouldBeEmpty();
    }

    [Fact]
    public async Task AnOutage_WritesNothing()
    {
        this._env.Discord.Fails("Discord.PermissionsIn", FakeDiscord.Outage());

        (await this.Run(ChannelOption.SelectChannel, Channel(_levels)))
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();
        this._env.Settings.Versions<LevelingConfig>(Guild).ShouldBeEmpty();
    }

    [Fact]
    public async Task TheRewardLog_IsItsOwnSetting_AndNamedAsSuch()
    {
        var reply = await this.Run(ChannelOption.SelectChannel, Channel(_levels), LevelLogs.Rewards)
            .ShouldSucceed();

        reply.Embed.Description.ShouldBe($"Updated the reward log to <#{_levels}>");
        this._env.Settings.Versions<LevelingConfig>(Guild)
            .Single()
            .Document.RewardLogChannel.ShouldBe(_levels);
        this.Stored.ShouldBeNull();
    }

    [Fact]
    public async Task Off_IsLogged_WithWhoTurnedItOff()
    {
        this._env.Settings.Has(Guild, new LevelingConfig { LogChannel = _levels });

        var reply = await this.Run(ChannelOption.Off).ShouldSucceed();

        reply
            .Log.Map(log => log.Message.Embeds.Single().Description ?? "")
            .ShouldBe(Some($"<@{Moderator}> disabled the level-up log."));
    }

    [Fact]
    public async Task AChannelNamedInText_IsLookedUp_AndStored()
    {
        await this.Run(Named(_levels)).ShouldSucceed();

        this.Stored.ShouldBe(_levels);
    }

    [Fact]
    public async Task AChannelNamedInText_ThatIsNotInTheServer_IsNotFound()
    {
        var elsewhere = new ChannelId(71);
        this._env.Discord.Has(
            new ChannelSnapshot(
                elsewhere,
                new GuildId(11),
                "elsewhere",
                DiscordChannelType.Text,
                None
            )
        );

        (await this.Run(Named(elsewhere))).ShouldFail().Message.ShouldBe(ChannelChoice.NotFound);
        (await this.Run(Named(new ChannelId(72))))
            .ShouldFail()
            .Message.ShouldBe(ChannelChoice.NotFound);
        this._env.Settings.Versions<LevelingConfig>(Guild).ShouldBeEmpty();
    }

    [Fact]
    public async Task AChannelNamedInText_ThatHoldsNoMessages_IsRefused()
    {
        var category = new ChannelId(73);
        this._env.Discord.Has(Channel(category, DiscordChannelType.Category));

        (await this.Run(Named(category)))
            .ShouldFail()
            .Message.ShouldBe($"<#{category}> can't hold messages. Pick a text channel.");
    }
}
