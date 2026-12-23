// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.Features.Shared.Commands;
using Grimoire.IntegrationTests.FakeDiscord;
using LanguageExt;
using Option = Grimoire.Features.Leveling.Settings.LevelSettingsOptions;

namespace Grimoire.IntegrationTests.Leveling;

/// <summary><c>/LevelSettings</c> View, Set and LogSet.</summary>
[Collection(TestCollections.Leveling)]
public sealed class LevelSettingsTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Leveling, true);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    [Fact]
    public async Task View_ShowsTheModuleTimeoutAndLogChannel()
    {
        var reply = await LevelSettingsAsync("view");

        reply.Embed!["author"]!["name"]!
            .GetValue<string>()
            .ShouldBe("Current Level System Settings");
        reply.Description.ShouldBe(
            "**Module Enabled:** True\n**XP per message:** 5\n**XP cooldown:** 3 minutes\n"
                + "**Level base:** 15\n**Level modifier:** 50\n**Level-up log:** Off\n**Reward log:** Off"
        );
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(Option.TextTime, 10, "the XP cooldown", "10 minutes")]
    [InlineData(Option.Base, 30, "the level base", "30")]
    [InlineData(Option.Modifier, 75, "the level modifier", "75")]
    [InlineData(Option.Amount, 12, "XP per message", "12")]
    public async Task Set_StoresTheValue_AndLogsIt(
        Option option,
        int value,
        string subject,
        string said
    )
    {
        (await SetAsync(option, value)).Description.ShouldBe(
            $"{char.ToUpperInvariant(subject[0])}{subject[1..]} is now {said}."
        );

        var settings = await this._bot.LevelSettingsAsync();
        (
            option switch
            {
                Option.TextTime => (int)settings.XpTimeoutPeriod.Value.TotalMinutes,
                Option.Base => settings.Base.Value,
                Option.Modifier => settings.Modifier.Value,
                _ => settings.Amount.Value,
            }
        ).ShouldBe(value);
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{Guild.Admin.Mention} set {subject} to {said}."
        );
    }

    [Theory]
    [InlineData(
        Option.TextTime,
        61,
        "Xp timeout period must be a value between 1 and 60 in minutes."
    )]
    [InlineData(Option.Base, 501, "Level scaling base must be a value between 1 and 500.")]
    [InlineData(Option.Modifier, 201, "Level scaling modifier must be a value between 1 and 200.")]
    [InlineData(Option.Amount, 101, "Xp gain amount must be a value between 1 and 100.")]
    public async Task Set_OutOfRange_IsRejected_AndNothingChanges(
        Option option,
        int value,
        string error
    )
    {
        (await SetAsync(option, value)).Description.ShouldBe(error);

        var settings = await this._bot.LevelSettingsAsync();
        (
            settings.Base.Value,
            settings.Modifier.Value,
            settings.Amount.Value,
            settings.XpTimeoutPeriod.Value.TotalMinutes
        ).ShouldBe((15, 50, 5, 3d));
    }

    /// <summary>Text <c>!levelsettings set</c> takes the setting by name and the value.</summary>
    [Fact]
    public async Task TextSet_StoresTheValue()
    {
        var embed = await TextAsync("!levelsettings set TextTime 10");

        embed["description"]!.GetValue<string>().ShouldBe("The XP cooldown is now 10 minutes.");
        (await this._bot.LevelSettingsAsync()).XpTimeoutPeriod.Value.TotalMinutes.ShouldBe(10);
    }

    [Fact]
    public async Task LogSet_StoresTheChannel_ViewShowsIt_AndOffClearsIt()
    {
        (await LogSetAsync(ChannelOption.SelectChannel, Guild.General)).Description.ShouldBe(
            $"Updated the level-up log to {Guild.General.Mention}"
        );
        (await LogChannelAsync()).ShouldBe(Guild.General.Id);
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{Guild.Admin.Mention} updated the level-up log to {Guild.General.Mention}."
        );
        (await LevelSettingsAsync("view"))
            .Description.ShouldNotBeNull()
            .ShouldEndWith($"**Level-up log:** {Guild.General.Mention}\n**Reward log:** Off");

        (await LogSetAsync(ChannelOption.Off)).Description.ShouldBe("Disabled the level-up log.");
        (await LogChannelAsync()).ShouldBeNull();
    }

    /// <summary>The reward log is its own setting; the level-up log is left as it was.</summary>
    [Fact]
    public async Task RewardLogSet_SetsTheRewardLog_AndLogsIt()
    {
        (
            await LevelSettingsAsync(
                "reward_log_set",
                SlashOption.Enum("option", ChannelOption.SelectChannel),
                SlashOption.Channel("channel", Guild.General)
            )
        ).Description.ShouldBe($"Updated the reward log to {Guild.General.Mention}");
        (await this._bot.Settings.LogChannelAsync(GuildLogType.LevelRewards, GuildId))
            .Map(channel => channel.Value)
            .ToNullable()
            .ShouldBe(Guild.General.Id);
        (await LogChannelAsync()).ShouldBeNull();
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{Guild.Admin.Mention} updated the reward log to {Guild.General.Mention}."
        );
        (await LevelSettingsAsync("view"))
            .Description.ShouldNotBeNull()
            .ShouldEndWith($"**Level-up log:** Off\n**Reward log:** {Guild.General.Mention}");
    }

    [Fact]
    public async Task LogSet_WhereTheBotCannotSend_IsRefused()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
        );

        (await LogSetAsync(ChannelOption.SelectChannel, Guild.Private)).Description.ShouldBe(
            $"{Guild.Bot.Mention} doesn't have permission to send messages in that channel."
        );
        (await LogChannelAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task LevelSettings_NeedManageGuild() =>
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "level_settings",
                Guild.Moderator,
                SlashOption.Subcommand("view")
            )
        ).Description.ShouldBe("You do not have the required permissions to use this command.");

    /// <summary>View still runs, so it can say the module is off; changing a setting is refused.</summary>
    [Fact]
    public async Task LevelSettings_WithLevelingDisabled_ViewShowsIt_AndChangesAreRefused()
    {
        await this._bot.SetModuleAsync(Module.Leveling, false);

        (await LevelSettingsAsync("view"))
            .Description.ShouldNotBeNull()
            .ShouldStartWith("**Module Enabled:** False\n**XP per message:** 5\n");
        (await SetAsync(Option.Base, 30)).Description.ShouldBe(
            "This module is disabled in this server."
        );
        (await LogSetAsync(ChannelOption.Off)).Description.ShouldBe(
            "This module is disabled in this server."
        );
    }

    private Task<FakeReply> LevelSettingsAsync(string subcommand, params SlashOption[] options) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "level_settings",
            Guild.Admin,
            SlashOption.Subcommand(subcommand, options)
        );

    private Task<FakeReply> SetAsync(Option option, int value) =>
        LevelSettingsAsync(
            "set",
            SlashOption.Enum("setting", option),
            SlashOption.Integer("value", value)
        );

    private Task<FakeReply> LogSetAsync(ChannelOption option, FakeChannel? channel = null) =>
        LevelSettingsAsync(
            "log_set",
            [
                SlashOption.Enum("option", option),
                .. channel is null
                    ? Array.Empty<SlashOption>()
                    : [SlashOption.Channel("channel", channel)],
            ]
        );

    private async Task<ulong?> LogChannelAsync() =>
        (await this._bot.Settings.LogChannelAsync(GuildLogType.Leveling, GuildId))
            .Map(channel => channel.Value)
            .ToNullable();

    private async Task<JsonNode> TextAsync(string content)
    {
        this._bot.SendMessage(Guild.Admin, Guild.General, content);
        var post = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post
            && request.Path == $"channels/{Guild.General.Id}/messages"
            && request.Json?["embeds"]?[0] is not null
        );
        return post.Json!["embeds"]![0]!;
    }
}
