// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Commands;
using Grimoire.IntegrationTests.FakeDiscord;
using LanguageExt;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     <c>/GeneralSettings</c> View, ModLogChannel and UserCommands.
/// </summary>
[Collection(TestCollections.SharedSettings)]
public sealed class GeneralSettingsCommandsTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string SelectChannelError =
        "Select a channel when using the Select Channel option.";

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);

    private ModeratorId OwnerId => new(this.Guild.Owner.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    [Fact]
    public async Task View_OnAFreshGuild_ShowsNoneForBoth_Ephemerally()
    {
        var reply = await this.ViewAsync();

        reply.IsEphemeral.ShouldBeTrue();
        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("General settings");
        reply.Description.ShouldBe("**Moderation log:** Off\n**User command channel:** Off");
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task View_ShowsConfiguredChannelsAsMentions()
    {
        await this._bot.SetLogChannelAsync(GuildLogType.Moderation, this.Guild.ModLog);
        await this._bot.SetUserCommandChannelAsync(this.Guild.General);

        (await this.ViewAsync()).Description.ShouldBe(
            $"**Moderation log:** {this.Guild.ModLog.Mention}\n**User command channel:** {this.Guild.General.Mention}"
        );
    }

    /// <summary>A channel deleted after being set shows as a deleted channel with its id, without an error.</summary>
    [Fact]
    public async Task View_WithADeletedChannel_ShowsItAsDeleted()
    {
        const ulong deletedChannelId = 1_100_000_000_000_000_299;
        await this._bot.SetLogChannelIdAsync(GuildLogType.Moderation, deletedChannelId);

        (await this.ViewAsync()).Description.ShouldBe(
            $"**Moderation log:** deleted channel (`{deletedChannelId}`)\n**User command channel:** Off"
        );
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>The reply, the stored setting, and the change announced in the new mod log.</summary>
    [Fact]
    public async Task ModLogChannel_SelectChannel_SetsItAndAnnouncesIt()
    {
        var reply = await this.ModLogChannelAsync(ChannelOption.SelectChannel, this.Guild.ModLog);

        reply.IsEphemeral.ShouldBeFalse();
        reply.Description.ShouldBe($"Updated the moderation log to {this.Guild.ModLog.Mention}");
        (await this.ModLogSettingAsync()).ShouldBe(this.Guild.ModLog.Id);
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} updated the moderation log to {this.Guild.ModLog.Mention}."
        );
    }

    /// <summary>Current Channel uses the channel the command ran in, a thread included.</summary>
    [Theory]
    [InlineData("general")]
    [InlineData("thread")]
    public async Task ModLogChannel_CurrentChannel_UsesTheChannelTheCommandRanIn(string where)
    {
        var channel = where == "general" ? this.Guild.General : this.Guild.PublicThread;

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            channel,
            "general_settings",
            this.Guild.Admin,
            SlashOption.Subcommand(
                "mod_log_channel",
                SlashOption.Enum("option", ChannelOption.CurrentChannel)
            )
        );

        reply.Description.ShouldBe($"Updated the moderation log to {channel.Mention}");
        (await this.ModLogSettingAsync()).ShouldBe(channel.Id);
    }

    /// <summary>Once changed, the announcement goes to the new channel, not the old one.</summary>
    [Fact]
    public async Task ModLogChannel_Changing_AnnouncesInTheNewChannel()
    {
        await this._bot.SetLogChannelAsync(GuildLogType.Moderation, this.Guild.ModLog);

        await this.ModLogChannelAsync(ChannelOption.SelectChannel, this.Guild.General);

        var announcement = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post
            && request.Path == $"channels/{this.Guild.General.Id}/messages"
        );
        announcement.Json!["embeds"]![0]!["description"]!
            .GetValue<string>()
            .ShouldBe(
                $"{this.Guild.Admin.Mention} updated the moderation log to {this.Guild.General.Mention}."
            );
        (await this._bot.SentAfterSettlingAsync(this._bot.IsModLogPost)).ShouldBeFalse();
    }

    /// <summary>Off clears the setting even with a channel given, and posts no log.</summary>
    [Fact]
    public async Task ModLogChannel_Off_ClearsTheSetting_IgnoresAnyChannel_AndPostsNothing()
    {
        await this._bot.SetLogChannelAsync(GuildLogType.Moderation, this.Guild.ModLog);

        var reply = await this.ModLogChannelAsync(ChannelOption.Off, this.Guild.General);

        reply.Description.ShouldBe("Disabled the moderation log.");
        (await this.ModLogSettingAsync()).ShouldBeNull();
        (
            await this._bot.SentAfterSettlingAsync(request =>
                request.Method == HttpMethod.Post
                && request.Path.EndsWith("/messages", StringComparison.Ordinal)
            )
        ).ShouldBeFalse();
    }

    /// <summary>The bot must be able to send in the channel. Administrator would ignore the overwrite.</summary>
    [Fact]
    public async Task ModLogChannel_WhereTheBotCannotSend_IsRefused_AndChangesNothing()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
        );

        var reply = await this.ModLogChannelAsync(ChannelOption.SelectChannel, this.Guild.Private);

        reply.Description.ShouldBe(
            $"{this.Guild.Bot.Mention} doesn't have permission to send messages in that channel."
        );
        (await this.ModLogSettingAsync()).ShouldBeNull();
    }

    /// <summary>Select Channel without a channel is rejected and changes nothing.</summary>
    [Theory]
    [InlineData("mod_log_channel")]
    [InlineData("user_commands")]
    public async Task SelectChannelWithoutAChannel_IsRejected(string subcommand)
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "general_settings",
            this.Guild.Admin,
            SlashOption.Subcommand(
                subcommand,
                SlashOption.Enum("option", ChannelOption.SelectChannel)
            )
        );

        reply.Description.ShouldBe(SelectChannelError);
        (await this.ModLogSettingAsync()).ShouldBeNull();
        (await this._bot.UserCommandChannelAsync()).ShouldBeNull();
    }

    /// <summary>Errors sent after a public defer can't be ephemeral, so everyone in the channel sees them.</summary>
    [Fact]
    public async Task SelectChannelWithoutAChannel_ErrorIsEphemeral() =>
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "general_settings",
                this.Guild.Admin,
                SlashOption.Subcommand(
                    "mod_log_channel",
                    SlashOption.Enum("option", ChannelOption.SelectChannel)
                )
            )
        ).IsEphemeral.ShouldBeTrue();

    [Theory]
    [InlineData("mod_log_channel")]
    [InlineData("user_commands")]
    public async Task ChangingASetting_WithoutManageGuild_IsDenied(string subcommand)
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "general_settings",
            this.Guild.Moderator,
            SlashOption.Subcommand(
                subcommand,
                SlashOption.Enum("option", ChannelOption.SelectChannel),
                SlashOption.Channel("channel", this.Guild.General)
            )
        );

        reply.Description.ShouldBe("You do not have the required permissions to use this command.");
        (await this.ModLogSettingAsync()).ShouldBeNull();
        (await this._bot.UserCommandChannelAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task UserCommands_SelectChannel_SetsItAndLogsIt()
    {
        await this._bot.ConfigureModerationAsync();

        var reply = await this.UserCommandsAsync(ChannelOption.SelectChannel, this.Guild.General);

        reply.Description.ShouldBe(
            $"Updated the user command channel to {this.Guild.General.Mention}"
        );
        (await this._bot.UserCommandChannelAsync()).ShouldBe(new ChannelId(this.Guild.General.Id));
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} updated the user command channel to {this.Guild.General.Mention}."
        );
    }

    [Fact]
    public async Task UserCommands_CurrentChannel_UsesTheChannelTheCommandRanIn()
    {
        await this._bot.RunSlashCommandAndWaitAsync(
            this.Guild.ModLog,
            "general_settings",
            this.Guild.Admin,
            SlashOption.Subcommand(
                "user_commands",
                SlashOption.Enum("option", ChannelOption.CurrentChannel)
            )
        );

        (await this._bot.UserCommandChannelAsync()).ShouldBe(new ChannelId(this.Guild.ModLog.Id));
    }

    [Fact]
    public async Task UserCommands_Off_ClearsItAndLogsIt()
    {
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetUserCommandChannelAsync(this.Guild.General);

        (await this.UserCommandsAsync(ChannelOption.Off)).Description.ShouldBe(
            "Disabled the user command channel."
        );

        (await this._bot.UserCommandChannelAsync()).ShouldBeNull();
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} disabled the user command channel."
        );
    }

    /// <summary>
    ///     Unlike ModLogChannel, there is no check that the bot can send in the channel.
    /// </summary>
    [Fact]
    public async Task UserCommands_AcceptsAChannelTheBotCannotSendIn()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
        );

        (
            await this.UserCommandsAsync(ChannelOption.SelectChannel, this.Guild.Private)
        ).Description.ShouldBe($"Updated the user command channel to {this.Guild.Private.Mention}");
        (await this._bot.UserCommandChannelAsync()).ShouldBe(new ChannelId(this.Guild.Private.Id));
    }

    [Fact]
    public async Task UserCommands_WithNoModLog_WorksQuietly()
    {
        (
            await this.UserCommandsAsync(ChannelOption.SelectChannel, this.Guild.General)
        ).Description.ShouldBe($"Updated the user command channel to {this.Guild.General.Mention}");

        (await this._bot.SentAfterSettlingAsync(this._bot.IsModLogPost)).ShouldBeFalse();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    private Task<FakeReply> ViewAsync() =>
        this._bot.RunSlashCommandAndWaitAsync(
            "general_settings",
            this.Guild.Admin,
            SlashOption.Subcommand("view")
        );

    private Task<FakeReply> ModLogChannelAsync(ChannelOption option, FakeChannel? channel = null) =>
        this.SettingAsync("mod_log_channel", option, channel);

    private Task<FakeReply> UserCommandsAsync(ChannelOption option, FakeChannel? channel = null) =>
        this.SettingAsync("user_commands", option, channel);

    private Task<FakeReply> SettingAsync(
        string subcommand,
        ChannelOption option,
        FakeChannel? channel
    ) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "general_settings",
            this.Guild.Admin,
            SlashOption.Subcommand(
                subcommand,
                channel is null
                    ? [SlashOption.Enum("option", option)]
                    : [SlashOption.Enum("option", option), SlashOption.Channel("channel", channel)]
            )
        );

    private async Task<ulong?> ModLogSettingAsync() =>
        (await this._bot.Settings.LogChannelAsync(GuildLogType.Moderation, this.GuildId))
            .Map(channel => channel.Value)
            .ToNullable();
}
