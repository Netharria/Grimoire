// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text.Json.Nodes;
using Grimoire.Features.Leveling;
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
    private GuildId GuildId => new(this.Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        await this.StartAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    private async Task StartAsync(Action<FakeGuild>? configureGuild = null)
    {
        if (this._bot is not null)
            await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, configureGuild);
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Leveling, true);
    }

    [Fact]
    public async Task View_ShowsTheModuleTimeoutAndLogChannel()
    {
        var reply = await this.LevelSettingsAsync("view");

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
        (await this.SetAsync(option, value)).Description.ShouldBe(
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
            == $"{this.Guild.Admin.Mention} set {subject} to {said}."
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
        (await this.SetAsync(option, value)).Description.ShouldBe(error);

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
        var embed = await this.TextAsync("!levelsettings set TextTime 10");

        embed["description"]!.GetValue<string>().ShouldBe("The XP cooldown is now 10 minutes.");
        (await this._bot.LevelSettingsAsync()).XpTimeoutPeriod.Value.TotalMinutes.ShouldBe(10);
    }

    [Fact]
    public async Task LogSet_StoresTheChannel_ViewShowsIt_AndOffClearsIt()
    {
        (
            await this.LogSetAsync(ChannelOption.SelectChannel, this.Guild.General)
        ).Description.ShouldBe($"Updated the level-up log to {this.Guild.General.Mention}");
        (await this.LogChannelAsync()).ShouldBe(this.Guild.General.Id);
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} updated the level-up log to {this.Guild.General.Mention}."
        );
        (await this.LevelSettingsAsync("view"))
            .Description.ShouldNotBeNull()
            .ShouldEndWith($"**Level-up log:** {this.Guild.General.Mention}\n**Reward log:** Off");

        (await this.LogSetAsync(ChannelOption.Off)).Description.ShouldBe(
            "Disabled the level-up log."
        );
        (await this.LogChannelAsync()).ShouldBeNull();
    }

    /// <summary>The reward log is its own setting; the level-up log is left as it was.</summary>
    [Fact]
    public async Task RewardLogSet_SetsTheRewardLog_AndLogsIt()
    {
        (
            await this.LevelSettingsAsync(
                "reward_log_set",
                SlashOption.Enum("option", ChannelOption.SelectChannel),
                SlashOption.Channel("channel", this.Guild.General)
            )
        ).Description.ShouldBe($"Updated the reward log to {this.Guild.General.Mention}");
        (await this._bot.Settings.LogChannelAsync(GuildLogType.LevelRewards, this.GuildId))
            .Map(channel => channel.Value)
            .ToNullable()
            .ShouldBe(this.Guild.General.Id);
        (await this.LogChannelAsync()).ShouldBeNull();
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} updated the reward log to {this.Guild.General.Mention}."
        );
        (await this.LevelSettingsAsync("view"))
            .Description.ShouldNotBeNull()
            .ShouldEndWith($"**Level-up log:** Off\n**Reward log:** {this.Guild.General.Mention}");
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

        (
            await this.LogSetAsync(ChannelOption.SelectChannel, this.Guild.Private)
        ).Description.ShouldBe(
            $"{this.Guild.Bot.Mention} doesn't have permission to send messages in that channel."
        );
        (await this.LogChannelAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task LevelSettings_NeedManageGuild() =>
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "level_settings",
                this.Guild.Moderator,
                SlashOption.Subcommand("view")
            )
        ).Description.ShouldBe("You do not have the required permissions to use this command.");

    /// <summary>View still runs, so it can say the module is off; changing a setting is refused.</summary>
    [Fact]
    public async Task LevelSettings_WithLevelingDisabled_ViewShowsIt_AndChangesAreRefused()
    {
        await this._bot.SetModuleAsync(Module.Leveling, false);

        (await this.LevelSettingsAsync("view"))
            .Description.ShouldNotBeNull()
            .ShouldStartWith("**Module Enabled:** False\n**XP per message:** 5\n");
        (await this.SetAsync(Option.Base, 30)).Description.ShouldBe(
            "This module is disabled in this server."
        );
        (await this.LogSetAsync(ChannelOption.Off)).Description.ShouldBe(
            "This module is disabled in this server."
        );
    }

    /// <summary>
    ///     A log channel Discord no longer has, deleted while the bot didn't see it, shows its id and says it is gone,
    ///     not a blank line.
    /// </summary>
    [Fact]
    public async Task View_WithADeletedLogChannel_ShowsItsId_AndSaysItIsGone()
    {
        const ulong gone = 1_100_000_000_000_099_999;
        await this._bot.SetLogChannelIdAsync(GuildLogType.Leveling, gone);

        var line = (await this.LevelSettingsAsync("view"))
            .Description.ShouldNotBeNull()
            .Split('\n')
            .Single(text => text.StartsWith("**Level-up log:**", StringComparison.Ordinal));

        line.ShouldBe(
            $"**Level-up log:** deleted channel (`{gone.ToString(CultureInfo.InvariantCulture)}`)"
        );
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Setting the value it already has says so, in yellow, and posts nothing to the mod log.</summary>
    [Fact]
    public async Task Set_TheSameValueAgain_SaysSo_AndDoesNotLog()
    {
        var expectedLog = $"{this.Guild.Admin.Mention} set XP per message to 6.";
        (await this.SetAsync(Option.Amount, 6)).Description.ShouldBe("XP per message is now 6.");
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>() == expectedLog
        );

        (await this.SetAsync(Option.Amount, 6)).Description.ShouldBe(
            "XP per message is already 6."
        );

        await this._bot.SettleAsync();
        this.ModLogPostsWith(expectedLog).ShouldBe(1);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A TextTime of 10 gives a 10-minute timeout, and a second message inside it earns nothing.</summary>
    [Fact]
    public async Task Set_TextTime_GivesThatTimeout()
    {
        await this.SetAsync(Option.TextTime, 10);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "first");
        var earned = (await this.WaitForEarnedAsync(this.Guild.User1, 1)).ShouldHaveSingleItem();
        earned.At.ShouldBe(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(30));

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "second");
        (
            await this._bot.AfterSettlingAsync(() => this.EarnedAsync(this.Guild.User1))
        ).Count.ShouldBe(1);
    }

    /// <summary>With Base 30, a member at 20 XP is level 1 with 20/30 progress.</summary>
    [Fact]
    public async Task Set_Base_ChangesTheLevelCurve()
    {
        await this.SetAsync(Option.Base, 30);
        await database.Rows.EarnAsync(this.GuildId, new UserId(this.Guild.User1.Id), 20);

        var embed = (await this._bot.RunSlashCommandAndWaitAsync("level", this.Guild.User1)).Embed!;

        Field(embed, "Level").ShouldBe("1");
        Field(embed, "Progress").ShouldBe("20/30");
    }

    /// <summary>Current Channel uses the channel the command was run in.</summary>
    [Fact]
    public async Task LogSet_CurrentChannel_UsesTheChannelItRanIn()
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            this.Guild.Announcements,
            "level_settings",
            this.Guild.Admin,
            SlashOption.Subcommand(
                "log_set",
                SlashOption.Enum("option", ChannelOption.CurrentChannel)
            )
        );

        reply.Description.ShouldBe(
            $"Updated the level-up log to {this.Guild.Announcements.Mention}"
        );
        (await this.LogChannelAsync()).ShouldBe(this.Guild.Announcements.Id);
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} updated the level-up log to {this.Guild.Announcements.Mention}."
        );
    }

    /// <summary>Off clears the log and says so in the mod log.</summary>
    [Fact]
    public async Task LogSet_Off_IsLogged()
    {
        await this.LogSetAsync(ChannelOption.SelectChannel, this.Guild.General);

        (await this.LogSetAsync(ChannelOption.Off)).Description.ShouldBe(
            "Disabled the level-up log."
        );

        (await this.LogChannelAsync()).ShouldBeNull();
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} disabled the level-up log."
        );
    }

    /// <summary>Select Channel without a channel is refused.</summary>
    [Fact]
    public async Task LogSet_SelectChannel_WithoutAChannel_IsRefused()
    {
        var reply = await this.LogSetAsync(ChannelOption.SelectChannel);

        reply.Description.ShouldBe("Select a channel when using the Select Channel option.");
        reply.IsEphemeral.ShouldBeTrue();
        (await this.LogChannelAsync()).ShouldBeNull();
    }

    /// <summary>A channel where the bot can send but not embed links is refused.</summary>
    [Fact]
    public async Task LogSet_WhereTheBotCannotEmbedLinks_IsRefused()
    {
        await this.StartAsync(guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission
        );

        (
            await this.LogSetAsync(ChannelOption.SelectChannel, this.Guild.General)
        ).Description.ShouldBe(
            $"{this.Guild.Bot.Mention} also needs **Embed Links** in that channel to post these logs."
        );
        (await this.LogChannelAsync()).ShouldBeNull();
    }

    /// <summary>A category or a forum can't hold messages.</summary>
    [Theory]
    [InlineData("category")]
    [InlineData("forum")]
    public async Task LogSet_ACategoryOrForum_IsRefused(string kind)
    {
        var channel = kind == "category" ? this.Guild.Category : this.Guild.Forum;

        (await this.LogSetAsync(ChannelOption.SelectChannel, channel)).Description.ShouldBe(
            $"{channel.Mention} can't hold messages. Pick a text channel."
        );
        (await this.LogChannelAsync()).ShouldBeNull();
    }

    private Task<FakeReply> LevelSettingsAsync(string subcommand, params SlashOption[] options) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "level_settings",
            this.Guild.Admin,
            SlashOption.Subcommand(subcommand, options)
        );

    private Task<FakeReply> SetAsync(Option option, int value) =>
        this.LevelSettingsAsync(
            "set",
            SlashOption.Enum("setting", option),
            SlashOption.Integer("value", value)
        );

    private Task<FakeReply> LogSetAsync(ChannelOption option, FakeChannel? channel = null) =>
        this.LevelSettingsAsync(
            "log_set",
            [
                SlashOption.Enum("option", option),
                .. channel is null
                    ? Array.Empty<SlashOption>()
                    : [SlashOption.Channel("channel", channel)],
            ]
        );

    private async Task<ulong?> LogChannelAsync() =>
        (await this._bot.Settings.LogChannelAsync(GuildLogType.Leveling, this.GuildId))
            .Map(channel => channel.Value)
            .ToNullable();

    private async Task<JsonNode> TextAsync(string content)
    {
        this._bot.SendMessage(this.Guild.Admin, this.Guild.General, content);
        var post = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post
            && request.Path == $"channels/{this.Guild.General.Id}/messages"
            && request.Json?["embeds"]?[0] is not null
        );
        return post.Json!["embeds"]![0]!;
    }

    private int ModLogPostsWith(string description) =>
        this
            ._bot.Rest.Requests.Where(this._bot.IsModLogPost)
            .Count(request =>
                request.Json?["embeds"]?[0]?["description"]?.GetValue<string>() == description
            );

    private Task<List<LevelingRows.StoredXp>> WaitForEarnedAsync(FakeUser user, int count) =>
        GrimoireTestBot.EventuallyAsync(
            () => this.EarnedAsync(user),
            earned => earned.Count >= count
        );

    private async Task<List<LevelingRows.StoredXp>> EarnedAsync(FakeUser user) =>
        [
            .. await database.Rows.EntriesAsync(
                this.GuildId,
                new UserId(user.Id),
                XpSql.Types.Earned
            ),
        ];

    private static string Field(JsonNode embed, string name) =>
        embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)![
            "value"
        ]!.GetValue<string>();
}
