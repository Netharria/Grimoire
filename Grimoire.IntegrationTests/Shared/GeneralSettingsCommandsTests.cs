// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Enums;
using Grimoire.IntegrationTests.FakeDiscord;
using LanguageExt;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     <c>/GeneralSettings</c> View, ModLogChannel and UserCommands.
/// </summary>
[Collection("Test collection")]
public sealed class GeneralSettingsCommandsTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string SelectChannelError = "Select a channel when using the Select Channel option.";
    private static readonly TimeSpan _nothingHappensWindow = TimeSpan.FromSeconds(2);

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(this.Guild.Id);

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
        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("General Settings");
        reply.Description.ShouldBe("**Moderation Log:** None\n**User Command Channel:** None");
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task View_ShowsConfiguredChannelsAsMentions()
    {
        await this.Settings.SetLogChannelSetting(GuildLogType.Moderation, this.GuildId, this.OwnerId, new ChannelId(this.Guild.ModLog.Id), TestContext.Current.CancellationToken);
        await this.Settings.SetUserCommandChannelSetting(this.GuildId, this.OwnerId, new ChannelId(this.Guild.General.Id), TestContext.Current.CancellationToken);

        (await this.ViewAsync()).Description.ShouldBe(
            $"**Moderation Log:** {this.Guild.ModLog.Mention}\n**User Command Channel:** {this.Guild.General.Mention}");
    }

    /// <summary>A channel deleted after being set still shows as its mention, without an error.</summary>
    [Fact]
    public async Task View_WithADeletedChannel_ShowsItsMentionWithoutFailing()
    {
        const ulong deletedChannelId = 1_100_000_000_000_000_299;
        await this.Settings.SetLogChannelSetting(GuildLogType.Moderation, this.GuildId, this.OwnerId, new ChannelId(deletedChannelId), TestContext.Current.CancellationToken);

        (await this.ViewAsync()).Description.ShouldBe($"**Moderation Log:** <#{deletedChannelId}>\n**User Command Channel:** None");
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
        await this._bot.WaitForModLogEmbedAsync(embed => embed["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.MemberMention} updated the moderation log to {this.Guild.ModLog.Mention}.");
    }

    /// <summary>Current Channel uses the channel the command ran in, a thread included.</summary>
    [Theory]
    [InlineData("general")]
    [InlineData("thread")]
    public async Task ModLogChannel_CurrentChannel_UsesTheChannelTheCommandRanIn(string where)
    {
        var channel = where == "general" ? this.Guild.General : this.Guild.PublicThread;

        var reply = await this._bot.RunSlashCommandAndWaitAsync(channel, "general_settings", this.Guild.Admin,
            SlashOption.Subcommand("mod_log_channel", SlashOption.Enum("option", ChannelOption.CurrentChannel)));

        reply.Description.ShouldBe($"Updated the moderation log to {channel.Mention}");
        (await this.ModLogSettingAsync()).ShouldBe(channel.Id);
    }

    /// <summary>Once changed, the announcement goes to the new channel, not the old one.</summary>
    [Fact]
    public async Task ModLogChannel_Changing_AnnouncesInTheNewChannel()
    {
        await this.Settings.SetLogChannelSetting(GuildLogType.Moderation, this.GuildId, this.OwnerId, new ChannelId(this.Guild.ModLog.Id), TestContext.Current.CancellationToken);

        await this.ModLogChannelAsync(ChannelOption.SelectChannel, this.Guild.General);

        var announcement = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post && request.Path == $"channels/{this.Guild.General.Id}/messages");
        announcement.Json!["embeds"]![0]!["description"]!.GetValue<string>()
            .ShouldBe($"{this.Guild.Admin.MemberMention} updated the moderation log to {this.Guild.General.Mention}.");
        (await this._bot.Rest.ReceivesRequestWithinAsync(this._bot.IsModLogPost, _nothingHappensWindow)).ShouldBeFalse();
    }

    /// <summary>Off clears the setting even with a channel given, and posts no log.</summary>
    [Fact]
    public async Task ModLogChannel_Off_ClearsTheSetting_IgnoresAnyChannel_AndPostsNothing()
    {
        await this.Settings.SetLogChannelSetting(GuildLogType.Moderation, this.GuildId, this.OwnerId, new ChannelId(this.Guild.ModLog.Id), TestContext.Current.CancellationToken);

        var reply = await this.ModLogChannelAsync(ChannelOption.Off, this.Guild.General);

        reply.Description.ShouldBe("Disabled the moderation log.");
        (await this.ModLogSettingAsync()).ShouldBeNull();
        (await this._bot.Rest.ReceivesRequestWithinAsync(
            request => request.Method == HttpMethod.Post && request.Path.EndsWith("/messages", StringComparison.Ordinal),
            _nothingHappensWindow)).ShouldBeFalse();
    }

    /// <summary>The bot must be able to send in the channel. Administrator would ignore the overwrite.</summary>
    [Fact]
    public async Task ModLogChannel_WhereTheBotCannotSend_IsRefused_AndChangesNothing()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild => guild.BotPermissions =
            FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission | FakeGuild.EmbedLinksPermission);

        var reply = await this.ModLogChannelAsync(ChannelOption.SelectChannel, this.Guild.Private);

        reply.Description.ShouldBe($"{this.Guild.Bot.MemberMention} doesn't have permission to send messages in that channel.");
        (await this.ModLogSettingAsync()).ShouldBeNull();
    }

    /// <summary>Select Channel without a channel is rejected and changes nothing.</summary>
    [Theory]
    [InlineData("mod_log_channel")]
    [InlineData("user_commands")]
    public async Task SelectChannelWithoutAChannel_IsRejected(string subcommand)
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync("general_settings", this.Guild.Admin,
            SlashOption.Subcommand(subcommand, SlashOption.Enum("option", ChannelOption.SelectChannel)));

        reply.Description.ShouldBe(SelectChannelError);
        (await this.ModLogSettingAsync()).ShouldBeNull();
        (await this.Settings.GetUserCommandChannel(this.GuildId, TestContext.Current.CancellationToken)).ShouldSucceed().IsNone.ShouldBeTrue();
    }

    /// <summary>Errors sent after a public defer can't be ephemeral, so everyone in the channel sees them.</summary>
    [Fact]
    public async Task SelectChannelWithoutAChannel_ErrorIsEphemeral()
        => (await this._bot.RunSlashCommandAndWaitAsync("general_settings", this.Guild.Admin,
                SlashOption.Subcommand("mod_log_channel", SlashOption.Enum("option", ChannelOption.SelectChannel))))
            .IsEphemeral.ShouldBeTrue();

    [Theory]
    [InlineData("mod_log_channel")]
    [InlineData("user_commands")]
    public async Task ChangingASetting_WithoutManageGuild_IsDenied(string subcommand)
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync("general_settings", this.Guild.Moderator,
            SlashOption.Subcommand(subcommand, SlashOption.Enum("option", ChannelOption.SelectChannel),
                SlashOption.Channel("channel", this.Guild.General)));

        reply.Description.ShouldBe("You do not have the required permissions to use this command.");
        (await this.ModLogSettingAsync()).ShouldBeNull();
        (await this.Settings.GetUserCommandChannel(this.GuildId, TestContext.Current.CancellationToken)).ShouldSucceed().IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task UserCommands_SelectChannel_SetsItAndLogsIt()
    {
        await this._bot.ConfigureModerationAsync();

        var reply = await this.UserCommandsAsync(ChannelOption.SelectChannel, this.Guild.General);

        reply.Description.ShouldBe($"Updated the User Command Channel to {this.Guild.General.Mention}");
        (await this.Settings.GetUserCommandChannel(this.GuildId, TestContext.Current.CancellationToken)).ShouldSucceed().ShouldBe(new ChannelId(this.Guild.General.Id));
        await this._bot.WaitForModLogEmbedAsync(embed => embed["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.MemberMention} updated the User Command Channel to {this.Guild.General.Mention}.");
    }

    [Fact]
    public async Task UserCommands_CurrentChannel_UsesTheChannelTheCommandRanIn()
    {
        await this._bot.RunSlashCommandAndWaitAsync(this.Guild.ModLog, "general_settings", this.Guild.Admin,
            SlashOption.Subcommand("user_commands", SlashOption.Enum("option", ChannelOption.CurrentChannel)));

        (await this.Settings.GetUserCommandChannel(this.GuildId, TestContext.Current.CancellationToken)).ShouldSucceed().ShouldBe(new ChannelId(this.Guild.ModLog.Id));
    }

    [Fact]
    public async Task UserCommands_Off_ClearsItAndLogsIt()
    {
        await this._bot.ConfigureModerationAsync();
        await this.Settings.SetUserCommandChannelSetting(this.GuildId, this.OwnerId, new ChannelId(this.Guild.General.Id), TestContext.Current.CancellationToken);

        (await this.UserCommandsAsync(ChannelOption.Off)).Description.ShouldBe("Disabled the User Command Channel.");

        (await this.Settings.GetUserCommandChannel(this.GuildId, TestContext.Current.CancellationToken)).ShouldSucceed().IsNone.ShouldBeTrue();
        await this._bot.WaitForModLogEmbedAsync(embed => embed["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.MemberMention} disabled the User Command Channel.");
    }

    /// <summary>
    ///     Unlike ModLogChannel, there is no check that the bot can send in the channel.
    /// </summary>
    [Fact]
    public async Task UserCommands_AcceptsAChannelTheBotCannotSendIn()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild => guild.BotPermissions =
            FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission | FakeGuild.EmbedLinksPermission);

        (await this.UserCommandsAsync(ChannelOption.SelectChannel, this.Guild.Private)).Description
            .ShouldBe($"Updated the User Command Channel to {this.Guild.Private.Mention}");
        (await this.Settings.GetUserCommandChannel(this.GuildId, TestContext.Current.CancellationToken)).ShouldSucceed().ShouldBe(new ChannelId(this.Guild.Private.Id));
    }

    [Fact]
    public async Task UserCommands_WithNoModLog_WorksQuietly()
    {
        (await this.UserCommandsAsync(ChannelOption.SelectChannel, this.Guild.General)).Description
            .ShouldBe($"Updated the User Command Channel to {this.Guild.General.Mention}");

        (await this._bot.Rest.ReceivesRequestWithinAsync(this._bot.IsModLogPost, _nothingHappensWindow)).ShouldBeFalse();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    private ModeratorId OwnerId => new(this.Guild.Owner.Id);

    private Task<FakeReply> ViewAsync()
        => this._bot.RunSlashCommandAndWaitAsync("general_settings", this.Guild.Admin, SlashOption.Subcommand("view"));

    private Task<FakeReply> ModLogChannelAsync(ChannelOption option, FakeChannel? channel = null)
        => this.SettingAsync("mod_log_channel", option, channel);

    private Task<FakeReply> UserCommandsAsync(ChannelOption option, FakeChannel? channel = null)
        => this.SettingAsync("user_commands", option, channel);

    private Task<FakeReply> SettingAsync(string subcommand, ChannelOption option, FakeChannel? channel)
        => this._bot.RunSlashCommandAndWaitAsync("general_settings", this.Guild.Admin,
            SlashOption.Subcommand(subcommand,
                channel is null
                    ? [SlashOption.Enum("option", option)]
                    : [SlashOption.Enum("option", option), SlashOption.Channel("channel", channel)]));

    private async Task<ulong?> ModLogSettingAsync()
        => (await this.Settings.GetLogChannelSetting(GuildLogType.Moderation, this.GuildId)).ShouldSucceed().ToNullable()?.Value;
}
