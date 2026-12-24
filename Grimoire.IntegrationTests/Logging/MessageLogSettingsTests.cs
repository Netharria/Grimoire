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
    private GuildId GuildId => new(this.Guild.Id);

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
        var reply = await this.MessageAsync(SlashOption.Subcommand("view"));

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
        (
            await this.SetAsync(setting, ChannelOption.SelectChannel, this.Guild.General)
        ).Description.ShouldBe(
            $"Updated {MessageLogs.Of(setting).Name} to {this.Guild.General.Mention}"
        );

        (await this.LogChannelAsync(logType)).ShouldBe(this.Guild.General.Id);
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} updated {MessageLogs.Of(setting).Name} to {this.Guild.General.Mention}."
        );
        (await this.MessageAsync(SlashOption.Subcommand("view")))
            .Description.ShouldNotBeNull()
            .ShouldContain($"**{label}:** {this.Guild.General.Mention}");
    }

    /// <summary>The reaction removal window is stored, logged and shown by View.</summary>
    [Fact]
    public async Task ReactionWindow_SetsTheWindow_LogsIt_AndViewShowsIt()
    {
        (
            await this.MessageAsync(
                SlashOption.Subcommand("reaction_window", SlashOption.Integer("seconds", 45))
            )
        ).Description.ShouldBe(
            "Reactions removed within 45 seconds of being added are now logged."
        );

        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} set the reaction removal window to 45 seconds."
        );
        (await this.MessageAsync(SlashOption.Subcommand("view")))
            .Description.ShouldNotBeNull()
            .ShouldEndWith("**Reaction removal window:** 45 seconds");
    }

    [Fact]
    public async Task Set_Off_ClearsTheChannel()
    {
        await this.SetAsync(LogSetting.EditLog, ChannelOption.SelectChannel, this.Guild.General);

        (
            await this.SetAsync(LogSetting.EditLog, ChannelOption.Off, this.Guild.General)
        ).Description.ShouldBe("Disabled the edit log.");

        (await this.LogChannelAsync(GuildLogType.MessageEdited)).ShouldBeNull();
    }

    [Fact]
    public async Task Set_CurrentChannel_UsesTheChannelTheCommandRanIn()
    {
        await this._bot.RunSlashCommandAndWaitAsync(
            this.Guild.ModLog,
            "log",
            this.Guild.Admin,
            SlashOption.Group(
                "message",
                SlashOption.Subcommand(
                    "set",
                    SlashOption.Enum("setting", LogSetting.DeleteLog),
                    SlashOption.Enum("option", ChannelOption.CurrentChannel)
                )
            )
        );

        (await this.LogChannelAsync(GuildLogType.MessageDeleted)).ShouldBe(this.Guild.ModLog.Id);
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
            await this.SetAsync(
                LogSetting.DeleteLog,
                ChannelOption.SelectChannel,
                this.Guild.Private
            )
        ).Description.ShouldBe(
            $"{this.Guild.Bot.Mention} doesn't have permission to send messages in that channel."
        );
        (await this.LogChannelAsync(GuildLogType.MessageDeleted)).ShouldBeNull();
    }

    [Fact]
    public async Task Set_SelectChannelWithoutAChannel_IsRejected() =>
        (
            await this.SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel)
        ).Description.ShouldBe("Select a channel when using the Select Channel option.");

    [Fact]
    public async Task View_WithADeletedChannel_SaysSo()
    {
        await this.SetAsync(
            LogSetting.DeleteLog,
            ChannelOption.SelectChannel,
            this.Guild.Announcements
        );
        await this._bot.DeleteChannelWhileOffAsync(this.Guild.Announcements, Module.MessageLog);

        (await this.MessageAsync(SlashOption.Subcommand("view")))
            .Description.ShouldNotBeNull()
            .ShouldContain($"**Delete log:** deleted channel (`{this.Guild.Announcements.Id}`)");
    }

    /// <summary>Never stops a channel being logged, ViewChannels lists it, and removing the rule puts logging back.</summary>
    [Fact]
    public async Task NeverLog_StopsLogging_AndRemovingTheRuleRestoresIt()
    {
        await this.RuleAsync("never", this.Guild.General);
        var hidden = this._bot.SendMessage(this.Guild.User1, this.Guild.General, "hidden");
        (await this._bot.AfterSettlingAsync(() => this.MessageSavedAsync(hidden))).ShouldBeFalse();
        (await this.MessageAsync(SlashOption.Subcommand("view_channels")))
            .Description.ShouldNotBeNull()
            .ShouldContain($"{this.Guild.General.Mention} · ✖ Never log");

        await this.RuleAsync("clear", this.Guild.General);
        (
            await this.WaitForMessageSavedAsync(
                this._bot.SendMessage(this.Guild.User1, this.Guild.General, "shown")
            )
        ).ShouldBeTrue();
    }

    /// <summary>A thread's Always rule wins over its parent's Never.</summary>
    [Fact]
    public async Task AlwaysLogOnAThread_WinsOverItsParent()
    {
        await this.RuleAsync("never", this.Guild.Forum);
        var hidden = this._bot.SendMessage(this.Guild.User1, this.Guild.ForumPost, "hidden");
        (await this._bot.AfterSettlingAsync(() => this.MessageSavedAsync(hidden))).ShouldBeFalse(
            "the parent's Never applies to its threads"
        );

        await this.RuleAsync("always", this.Guild.ForumPost);

        (
            await this.WaitForMessageSavedAsync(
                this._bot.SendMessage(this.Guild.User1, this.Guild.ForumPost, "shown")
            )
        ).ShouldBeTrue();
    }

    [Fact]
    public async Task ARule_IsLoggedToTheModLog()
    {
        await this.RuleAsync("never", this.Guild.General);

        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} set ✖ Never log on {this.Guild.General.Mention}."
        );
    }

    /// <summary>A forum can't hold messages, and can't be a log channel.</summary>
    [Fact]
    public async Task Set_ToAForum_IsRefused()
    {
        (
            await this.SetAsync(LogSetting.EditLog, ChannelOption.SelectChannel, this.Guild.Forum)
        ).Description.ShouldBe(
            $"{this.Guild.Forum.Mention} can't hold messages. Pick a text channel."
        );
        (await this.LogChannelAsync(GuildLogType.MessageEdited)).ShouldBeNull();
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
            await this.SetAsync(
                LogSetting.DeleteLog,
                ChannelOption.SelectChannel,
                this.Guild.General
            )
        ).Description.ShouldBe(
            $"{this.Guild.Bot.Mention} also needs **Attach Files** in that channel to post these logs."
        );
        (await this.LogChannelAsync(GuildLogType.MessageDeleted)).ShouldBeNull();
        (
            await this.SetAsync(LogSetting.EditLog, ChannelOption.SelectChannel, this.Guild.General)
        ).Description.ShouldBe($"Updated the edit log to {this.Guild.General.Mention}");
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
            missing == "module" ? this.Guild.Admin : this.Guild.Moderator,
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
        this._bot.LogCommandAsync("message", subcommand);

    private Task<FakeReply> SetAsync(
        LogSetting setting,
        ChannelOption option,
        FakeChannel? channel = null
    ) => this._bot.SetLogAsync("message", setting, option, channel);

    private async Task RuleAsync(string action, params FakeChannel[] channels)
    {
        var editor = await this._bot.OpenEditorAsync(
            this.Guild.Admin,
            "log",
            SlashOption.Group("message", SlashOption.Subcommand("channels"))
        );
        await this._bot.AnswerOfAsync(
            this._bot.ChooseChannels(
                this.Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "mlog", action),
                channels
            )
        );
    }

    private Task<ulong?> LogChannelAsync(GuildLogType logType) =>
        this._bot.LogChannelOfAsync(logType);

    private Task<bool> WaitForMessageSavedAsync(ulong messageId) =>
        GrimoireTestBot.EventuallyAsync(() => this.MessageSavedAsync(messageId), saved => saved);

    private Task<bool> MessageSavedAsync(ulong messageId) => database.Rows.IsSavedAsync(messageId);
}
