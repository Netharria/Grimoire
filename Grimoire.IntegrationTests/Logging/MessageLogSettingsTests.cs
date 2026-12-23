// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.Settings;
using Grimoire.Features.Shared.Commands;
using Grimoire.IntegrationTests.FakeDiscord;
using LogSetting = Grimoire.Features.Logging.Settings.MessageLogSetting;

namespace Grimoire.IntegrationTests.Logging;

/// <summary>
///     <c>/Log Message</c> Set, View, Channels and ViewChannels. Channel rules are checked by their effect:
///     whether the message log saves a message sent in that channel.
/// </summary>
[Collection(TestCollections.Logging)]
public sealed class MessageLogSettingsTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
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
        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Message log settings");
        reply.Description.ShouldBe(
            "**Module Enabled:** True\n**Delete log:** Off\n**Bulk delete log:** Off\n**Edit log:** Off\n"
                + "**Reaction removal log:** Off\n**Reaction removal window:** 30 seconds"
        );
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Each log can be pointed at a channel, which is stored, logged and shown by View.</summary>
    [Theory]
    [InlineData(LogSetting.DeleteLog, GuildLogType.MessageDeleted, "Delete log")]
    [InlineData(LogSetting.BulkDeleteLog, GuildLogType.BulkMessageDeleted, "Bulk delete log")]
    [InlineData(LogSetting.EditLog, GuildLogType.MessageEdited, "Edit log")]
    [InlineData(LogSetting.ReactionLog, GuildLogType.ReactionRemoved, "Reaction removal log")]
    public async Task Set_StoresTheChannel_LogsIt_AndViewShowsIt(
        LogSetting setting,
        GuildLogType logType,
        string label
    )
    {
        (await SetAsync(setting, ChannelOption.SelectChannel, Guild.General)).Description.ShouldBe(
            $"Updated {MessageLogs.Of(setting).Name} to {Guild.General.Mention}"
        );

        (await LogChannelAsync(logType)).ShouldBe(Guild.General.Id);
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{Guild.Admin.Mention} updated {MessageLogs.Of(setting).Name} to {Guild.General.Mention}."
        );
        (await MessageAsync(SlashOption.Subcommand("view")))
            .Description.ShouldNotBeNull()
            .ShouldContain($"**{label}:** {Guild.General.Mention}");
    }

    /// <summary>The reaction removal window is stored, logged and shown by View.</summary>
    [Fact]
    public async Task ReactionWindow_SetsTheWindow_LogsIt_AndViewShowsIt()
    {
        (
            await MessageAsync(
                SlashOption.Subcommand("reaction_window", SlashOption.Integer("seconds", 45))
            )
        ).Description.ShouldBe(
            "Reactions removed within 45 seconds of being added are now logged."
        );

        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{Guild.Admin.Mention} set the reaction removal window to 45 seconds."
        );
        (await MessageAsync(SlashOption.Subcommand("view")))
            .Description.ShouldNotBeNull()
            .ShouldEndWith("**Reaction removal window:** 45 seconds");
    }

    [Fact]
    public async Task Set_Off_ClearsTheChannel()
    {
        await SetAsync(LogSetting.EditLog, ChannelOption.SelectChannel, Guild.General);

        (await SetAsync(LogSetting.EditLog, ChannelOption.Off, Guild.General)).Description.ShouldBe(
            "Disabled the edit log."
        );

        (await LogChannelAsync(GuildLogType.MessageEdited)).ShouldBeNull();
    }

    [Fact]
    public async Task Set_CurrentChannel_UsesTheChannelTheCommandRanIn()
    {
        await this._bot.RunSlashCommandAndWaitAsync(
            Guild.ModLog,
            "log",
            Guild.Admin,
            SlashOption.Group(
                "message",
                SlashOption.Subcommand(
                    "set",
                    SlashOption.Enum("setting", LogSetting.DeleteLog),
                    SlashOption.Enum("option", ChannelOption.CurrentChannel)
                )
            )
        );

        (await LogChannelAsync(GuildLogType.MessageDeleted)).ShouldBe(Guild.ModLog.Id);
    }

    [Fact]
    public async Task Set_WhereTheBotCannotSend_IsRefused()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
        );
        await this._bot.ConfigureMessageLogAsync();

        (
            await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.Private)
        ).Description.ShouldBe(
            $"{Guild.Bot.Mention} doesn't have permission to send messages in that channel."
        );
        (await LogChannelAsync(GuildLogType.MessageDeleted)).ShouldBeNull();
    }

    [Fact]
    public async Task Set_SelectChannelWithoutAChannel_IsRejected() =>
        (await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel)).Description.ShouldBe(
            "Select a channel when using the Select Channel option."
        );

    [Fact]
    public async Task View_WithADeletedChannel_SaysSo()
    {
        await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.Announcements);
        await this._bot.DeleteChannelWhileOffAsync(Guild.Announcements, Module.MessageLog);

        (await MessageAsync(SlashOption.Subcommand("view")))
            .Description.ShouldNotBeNull()
            .ShouldContain($"**Delete log:** deleted channel (`{Guild.Announcements.Id}`)");
    }

    /// <summary>Never stops a channel being logged, ViewChannels lists it, and removing the rule puts logging back.</summary>
    [Fact]
    public async Task NeverLog_StopsLogging_AndRemovingTheRuleRestoresIt()
    {
        await RuleAsync("never", Guild.General);
        var hidden = this._bot.SendMessage(Guild.User1, Guild.General, "hidden");
        (await this._bot.AfterSettlingAsync(() => MessageSavedAsync(hidden))).ShouldBeFalse();
        (await MessageAsync(SlashOption.Subcommand("view_channels")))
            .Description.ShouldNotBeNull()
            .ShouldContain($"{Guild.General.Mention} · ✖ Never log");

        await RuleAsync("clear", Guild.General);
        (
            await WaitForMessageSavedAsync(
                this._bot.SendMessage(Guild.User1, Guild.General, "shown")
            )
        ).ShouldBeTrue();
    }

    /// <summary>A thread's Always rule wins over its parent's Never.</summary>
    [Fact]
    public async Task AlwaysLogOnAThread_WinsOverItsParent()
    {
        await RuleAsync("never", Guild.Forum);
        var hidden = this._bot.SendMessage(Guild.User1, Guild.ForumPost, "hidden");
        (await this._bot.AfterSettlingAsync(() => MessageSavedAsync(hidden))).ShouldBeFalse(
            "the parent's Never applies to its threads"
        );

        await RuleAsync("always", Guild.ForumPost);

        (
            await WaitForMessageSavedAsync(
                this._bot.SendMessage(Guild.User1, Guild.ForumPost, "shown")
            )
        ).ShouldBeTrue();
    }

    [Fact]
    public async Task ARule_IsLoggedToTheModLog()
    {
        await RuleAsync("never", Guild.General);

        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{Guild.Admin.Mention} set ✖ Never log on {Guild.General.Mention}."
        );
    }

    /// <summary>A forum can't hold messages, and can't be a log channel.</summary>
    [Fact]
    public async Task Set_ToAForum_IsRefused()
    {
        (
            await SetAsync(LogSetting.EditLog, ChannelOption.SelectChannel, Guild.Forum)
        ).Description.ShouldBe($"{Guild.Forum.Mention} can't hold messages. Pick a text channel.");
        (await LogChannelAsync(GuildLogType.MessageEdited)).ShouldBeNull();
    }

    /// <summary>The bot needs Attach Files for the delete log, and Embed Links for every log.</summary>
    [Fact]
    public async Task Set_WhereTheBotCannotAttachFiles_IsRefusedForTheDeleteLog_ButNotTheEditLog()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
        );
        await this._bot.ConfigureMessageLogAsync();

        (
            await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.General)
        ).Description.ShouldBe(
            $"{Guild.Bot.Mention} also needs **Attach Files** in that channel to post these logs."
        );
        (await LogChannelAsync(GuildLogType.MessageDeleted)).ShouldBeNull();
        (
            await SetAsync(LogSetting.EditLog, ChannelOption.SelectChannel, Guild.General)
        ).Description.ShouldBe($"Updated the edit log to {Guild.General.Mention}");
    }

    [Theory]
    [InlineData("permission")]
    [InlineData("module")]
    public async Task LogMessageSet_NeedsManageGuildAndTheModule(string missing)
    {
        if (missing == "module")
            await this._bot.SetModuleAsync(Module.MessageLog, false);

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "log",
            missing == "module" ? Guild.Admin : Guild.Moderator,
            SlashOption.Group(
                "message",
                SlashOption.Subcommand(
                    "set",
                    SlashOption.Enum("setting", LogSetting.DeleteLog),
                    SlashOption.Enum("option", ChannelOption.Off)
                )
            )
        );

        reply.Description.ShouldBe(
            missing == "module"
                ? "This module is disabled in this server."
                : "You do not have the required permissions to use this command."
        );
    }

    private Task<FakeReply> MessageAsync(SlashOption subcommand) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "log",
            Guild.Admin,
            SlashOption.Group("message", subcommand)
        );

    private Task<FakeReply> SetAsync(
        LogSetting setting,
        ChannelOption option,
        FakeChannel? channel = null
    ) =>
        MessageAsync(
            SlashOption.Subcommand(
                "set",
                [
                    SlashOption.Enum("setting", setting),
                    SlashOption.Enum("option", option),
                    .. channel is null
                        ? Array.Empty<SlashOption>()
                        : [SlashOption.Channel("value", channel)],
                ]
            )
        );

    private async Task RuleAsync(string action, params FakeChannel[] channels)
    {
        var editor = await this._bot.OpenEditorAsync(
            Guild.Admin,
            "log",
            SlashOption.Group("message", SlashOption.Subcommand("channels"))
        );
        await this._bot.AnswerOfAsync(
            this._bot.ChooseChannels(
                Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "mlog", action),
                channels
            )
        );
    }

    private async Task<ulong?> LogChannelAsync(GuildLogType logType) =>
        (await this._bot.Settings.LogChannelAsync(logType, GuildId)).Match(
            channel => (ulong?)channel.Value,
            () => null
        );

    private Task<bool> WaitForMessageSavedAsync(ulong messageId) =>
        GrimoireTestBot.EventuallyAsync(() => MessageSavedAsync(messageId), saved => saved);

    private Task<bool> MessageSavedAsync(ulong messageId) => database.Rows.IsSavedAsync(messageId);
}
