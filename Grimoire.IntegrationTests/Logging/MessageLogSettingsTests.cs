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
using LogSetting = Grimoire.Features.Logging.Settings.LogSettingsCommands.Message.MessageLogSetting;
using OverrideSetting = Grimoire.Features.Logging.Settings.LogSettingsCommands.Message.MessageLogOverrideSetting;

namespace Grimoire.IntegrationTests.Logging;

/// <summary>
///     <c>/Log Message</c> Set, View, Override and ViewOverrides. Overrides are checked by their effect:
///     whether the message log saves a message sent in that channel.
/// </summary>
[Collection(TestCollections.Logging)]
public sealed class MessageLogSettingsTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        await this._bot.ConfigureMessageLogAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    [Fact]
    public async Task View_OnAFreshGuild_ShowsNoLogChannels_Ephemerally()
    {
        var reply = await MessageAsync(SlashOption.Subcommand("view"));

        reply.IsEphemeral.ShouldBeTrue();
        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Current Logging System Settings");
        reply.Description.ShouldBe("**Delete Log:** None\n**Bulk Delete Log:** None\n**Edit Log:** None\n");
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Each log can be pointed at a channel, which is stored, logged and shown by View.</summary>
    [Theory]
    [InlineData(LogSetting.DeleteLog, GuildLogType.MessageDeleted, "Delete Log")]
    [InlineData(LogSetting.BulkDeleteLog, GuildLogType.BulkMessageDeleted, "Bulk Delete Log")]
    [InlineData(LogSetting.EditLog, GuildLogType.MessageEdited, "Edit Log")]
    public async Task Set_StoresTheChannel_LogsIt_AndViewShowsIt(LogSetting setting, GuildLogType logType, string label)
    {
        (await SetAsync(setting, ChannelOption.SelectChannel, Guild.General)).Description
            .ShouldBe($"Updated {setting} to {Guild.General.Mention}");

        (await LogChannelAsync(logType)).ShouldBe(Guild.General.Id);
        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                     ==
                                                     $"{Guild.Admin.MemberMention} updated {setting} to {Guild.General.Mention}.");
        (await MessageAsync(SlashOption.Subcommand("view"))).Description.ShouldNotBeNull()
            .ShouldContain($"**{label}:** {Guild.General.Mention}");
    }

    [Fact]
    public async Task Set_Off_ClearsTheChannel()
    {
        await SetAsync(LogSetting.EditLog, ChannelOption.SelectChannel, Guild.General);

        (await SetAsync(LogSetting.EditLog, ChannelOption.Off, Guild.General)).Description
            .ShouldBe("Disabled EditLog.");

        (await LogChannelAsync(GuildLogType.MessageEdited)).ShouldBeNull();
    }

    [Fact]
    public async Task Set_CurrentChannel_UsesTheChannelTheCommandRanIn()
    {
        await this._bot.RunSlashCommandAndWaitAsync(Guild.ModLog, "log", Guild.Admin,
            SlashOption.Group("message", SlashOption.Subcommand("set",
                SlashOption.Enum("setting", LogSetting.DeleteLog),
                SlashOption.Enum("option", ChannelOption.CurrentChannel))));

        (await LogChannelAsync(GuildLogType.MessageDeleted)).ShouldBe(Guild.ModLog.Id);
    }

    [Fact]
    public async Task Set_WhereTheBotCannotSend_IsRefused()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild => guild.BotPermissions =
            FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission | FakeGuild.EmbedLinksPermission);
        await this._bot.ConfigureMessageLogAsync();

        (await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.Private)).Description
            .ShouldBe($"{Guild.Bot.MemberMention} doesn't have permission to send messages in that channel.");
        (await LogChannelAsync(GuildLogType.MessageDeleted)).ShouldBeNull();
    }

    [Fact]
    public async Task Set_SelectChannelWithoutAChannel_IsRejected()
        => (await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel)).Description
            .ShouldBe("Select a channel when using the Select Channel option.");

    [Fact]
    public async Task View_WithADeletedChannel_SaysSo()
    {
        await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.Announcements);
        await this._bot.DeleteChannelWhileOffAsync(Guild.Announcements, Module.MessageLog);

        (await MessageAsync(SlashOption.Subcommand("view"))).Description.ShouldNotBeNull()
            .ShouldContain("**Delete Log:** Deleted Channel");
    }

    /// <summary>Never stops a channel being logged, ViewOverrides lists it, and Inherit puts logging back.</summary>
    [Fact]
    public async Task NeverOverride_StopsLogging_AndInheritRestoresIt()
    {
        (await OverrideAsync(OverrideSetting.Never, Guild.General)).Description
            .ShouldBe($"Will now never log messages from {Guild.General.Mention} and its sub channels/threads.");
        var hidden = this._bot.SendMessage(Guild.User1, Guild.General, "hidden");
        (await this._bot.AfterSettlingAsync(() => MessageSavedAsync(hidden))).ShouldBeFalse();
        (await MessageAsync(SlashOption.Subcommand("view_overrides"))).Description.ShouldNotBeNull()
            .ShouldContain($"{Guild.General.Mention} - Never Log");

        (await OverrideAsync(OverrideSetting.Inherit, Guild.General)).Description
            .ShouldBe("Override was successfully removed from the channel.");
        (await WaitForMessageSavedAsync(this._bot.SendMessage(Guild.User1, Guild.General, "shown")))
            .ShouldBeTrue();
    }

    /// <summary>A thread's Always override wins over its parent's Never.</summary>
    [Fact]
    public async Task AlwaysOverrideOnAThread_WinsOverItsParent()
    {
        await OverrideAsync(OverrideSetting.Never, Guild.Forum);
        var hidden = this._bot.SendMessage(Guild.User1, Guild.ForumPost, "hidden");
        (await this._bot.AfterSettlingAsync(() => MessageSavedAsync(hidden)))
            .ShouldBeFalse("the parent's Never applies to its threads");

        await OverrideAsync(OverrideSetting.Always, Guild.ForumPost);

        (await WaitForMessageSavedAsync(this._bot.SendMessage(Guild.User1, Guild.ForumPost, "shown")))
            .ShouldBeTrue();
    }

    [Fact]
    public async Task Override_IsLoggedToTheModLog()
    {
        await OverrideAsync(OverrideSetting.Never, Guild.General);

        var logged = await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                                  ==
                                                                  $"Will now never log messages from {Guild.General.Mention} and its sub channels/threads.");
        logged["author"]!["name"]!.GetValue<string>().ShouldBe("admin updated the channel overrides");
    }

    /// <summary>A forum can't hold messages, and can't be a log channel.</summary>
    [Fact]
    public async Task Set_ToAForum_IsRefused()
    {
        (await SetAsync(LogSetting.EditLog, ChannelOption.SelectChannel, Guild.Forum)).Description
            .ShouldBe($"{Guild.Forum.Mention} can't hold messages. Pick a text channel.");
        (await LogChannelAsync(GuildLogType.MessageEdited)).ShouldBeNull();
    }

    /// <summary>The bot needs Attach Files for the delete log, and Embed Links for every log.</summary>
    [Fact]
    public async Task Set_WhereTheBotCannotAttachFiles_IsRefusedForTheDeleteLog_ButNotTheEditLog()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild => guild.BotPermissions =
            FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission | FakeGuild.EmbedLinksPermission);
        await this._bot.ConfigureMessageLogAsync();

        (await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.General)).Description
            .ShouldBe($"{Guild.Bot.MemberMention} also needs **Attach Files** in that channel to post these logs.");
        (await LogChannelAsync(GuildLogType.MessageDeleted)).ShouldBeNull();
        (await SetAsync(LogSetting.EditLog, ChannelOption.SelectChannel, Guild.General)).Description
            .ShouldBe($"Updated EditLog to {Guild.General.Mention}");
    }

    [Theory]
    [InlineData("permission")]
    [InlineData("module")]
    public async Task LogMessage_NeedsManageGuildAndTheModule(string missing)
    {
        if (missing == "module")
            await this._bot.SetModuleAsync(Module.MessageLog, false);

        var reply = await this._bot.RunSlashCommandAndWaitAsync("log",
            missing == "module" ? Guild.Admin : Guild.Moderator,
            SlashOption.Group("message", SlashOption.Subcommand("view")));

        reply.Description.ShouldBe(missing == "module"
            ? "This module is disabled in this server."
            : "You do not have the required permissions to use this command.");
    }

    private Task<FakeReply> MessageAsync(SlashOption subcommand)
        => this._bot.RunSlashCommandAndWaitAsync("log", Guild.Admin, SlashOption.Group("message", subcommand));

    private Task<FakeReply> SetAsync(LogSetting setting, ChannelOption option, FakeChannel? channel = null)
        => MessageAsync(SlashOption.Subcommand("set",
        [
            SlashOption.Enum("setting", setting), SlashOption.Enum("option", option),
            .. channel is null ? Array.Empty<SlashOption>() : [SlashOption.Channel("value", channel)]
        ]));

    private Task<FakeReply> OverrideAsync(OverrideSetting setting, FakeChannel channel)
        => MessageAsync(SlashOption.Subcommand("override", SlashOption.Enum("option", setting),
            SlashOption.Channel("channel", channel)));

    private async Task<ulong?> LogChannelAsync(GuildLogType logType)
        => (await Settings.GetLogChannelSetting(logType, GuildId)).ShouldSucceed().ToNullable()?.Value;

    private Task<bool> WaitForMessageSavedAsync(ulong messageId)
        => GrimoireTestBot.EventuallyAsync(() => MessageSavedAsync(messageId), saved => saved);

    private async Task<bool> MessageSavedAsync(ulong messageId)
    {
        await using var dbContext = database.CreateDbContext();
        return await dbContext.Messages.AnyAsync(message => message.Id == new MessageId(messageId));
    }
}
