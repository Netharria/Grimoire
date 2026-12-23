// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Commands;
using Grimoire.IntegrationTests.FakeDiscord;
using UserLogSetting = Grimoire.Features.Logging.Settings.UserLogSetting;

namespace Grimoire.IntegrationTests.Logging;

/// <summary>
///     <c>/Log User</c> Set and View cases that <see cref="UserLogTests" /> doesn't cover.
/// </summary>
[Collection(TestCollections.Logging)]
public sealed class UserLogSettingsTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await ConfigureAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    private async Task ConfigureAsync()
    {
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.UserLog, true);
    }

    /// <summary>Restarts the bot with Send Messages and Embed Links everywhere it can see, but not Attach Files.</summary>
    private async Task RestartWithoutAttachFilesAsync()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
        );
        await ConfigureAsync();
    }

    /// <summary>Current Channel uses the channel the command ran in.</summary>
    [Fact]
    public async Task Set_CurrentChannel_UsesTheChannelTheCommandRanIn()
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            Guild.Announcements,
            "log",
            Guild.Admin,
            SlashOption.Group(
                "user",
                SlashOption.Subcommand(
                    "set",
                    SlashOption.Enum("setting", UserLogSetting.JoinLog),
                    SlashOption.Enum("option", ChannelOption.CurrentChannel)
                )
            )
        );

        reply.Description.ShouldBe($"Updated the join log to {Guild.Announcements.Mention}");
        (await LogChannelAsync(GuildLogType.UserJoined)).ShouldBe(Guild.Announcements.Id);
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Select Channel without a channel is rejected.</summary>
    [Fact]
    public async Task Set_SelectChannelWithoutAChannel_IsRejected()
    {
        var reply = await SetAsync(UserLogSetting.LeaveLog, ChannelOption.SelectChannel);

        reply.IsEphemeral.ShouldBeTrue();
        reply.Description.ShouldBe("Select a channel when using the Select Channel option.");
        (await LogChannelAsync(GuildLogType.UserLeft)).ShouldBeNull();
    }

    /// <summary>A channel the bot can't send in is refused.</summary>
    [Fact]
    public async Task Set_WhereTheBotCannotSend_IsRefused()
    {
        await RestartWithoutAttachFilesAsync();

        (
            await SetAsync(UserLogSetting.UsernameLog, ChannelOption.SelectChannel, Guild.Private)
        ).Description.ShouldBe(
            $"{Guild.Bot.Mention} doesn't have permission to send messages in that channel."
        );
        (await LogChannelAsync(GuildLogType.UsernameUpdated)).ShouldBeNull();
    }

    /// <summary>The avatar log needs Attach Files; the nickname log doesn't.</summary>
    [Fact]
    public async Task Set_WithoutAttachFiles_IsRefusedForTheAvatarLog_ButNotTheNicknameLog()
    {
        await RestartWithoutAttachFilesAsync();

        (
            await SetAsync(UserLogSetting.AvatarLog, ChannelOption.SelectChannel, Guild.General)
        ).Description.ShouldBe(
            $"{Guild.Bot.Mention} also needs **Attach Files** in that channel to post these logs."
        );
        (
            await SetAsync(UserLogSetting.NicknameLog, ChannelOption.SelectChannel, Guild.General)
        ).Description.ShouldBe($"Updated the nickname log to {Guild.General.Mention}");

        (await LogChannelAsync(GuildLogType.AvatarUpdated)).ShouldBeNull();
        (await LogChannelAsync(GuildLogType.NicknameUpdated)).ShouldBe(Guild.General.Id);
    }

    /// <summary>A category can't hold messages.</summary>
    [Fact]
    public async Task Set_ToACategory_IsRefused()
    {
        (
            await SetAsync(UserLogSetting.JoinLog, ChannelOption.SelectChannel, Guild.Category)
        ).Description.ShouldBe(
            $"{Guild.Category.Mention} can't hold messages. Pick a text channel."
        );
        (await LogChannelAsync(GuildLogType.UserJoined)).ShouldBeNull();
    }

    /// <summary>View shows a log channel deleted while the module was off as a deleted channel, with its id.</summary>
    [Fact]
    public async Task View_WithADeletedChannel_SaysSo()
    {
        await SetAsync(UserLogSetting.JoinLog, ChannelOption.SelectChannel, Guild.Announcements);
        await this._bot.DeleteChannelWhileOffAsync(Guild.Announcements, Module.UserLog);

        (await UserAsync(SlashOption.Subcommand("view"))).Description.ShouldBe(
            $"**Module Enabled:** True\n**Join log:** deleted channel (`{Guild.Announcements.Id}`)\n**Leave log:** Off\n"
                + "**Username log:** Off\n**Nickname log:** Off\n**Avatar log:** Off"
        );
    }

    /// <summary>Set needs Manage Server and the module.</summary>
    [Theory]
    [InlineData("permission")]
    [InlineData("module")]
    public async Task Set_NeedsManageGuildAndTheModule(string missing)
    {
        if (missing == "module")
            await this._bot.SetModuleAsync(Module.UserLog, false);

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "log",
            missing == "module" ? Guild.Admin : Guild.Moderator,
            SlashOption.Group(
                "user",
                SlashOption.Subcommand(
                    "set",
                    SlashOption.Enum("setting", UserLogSetting.JoinLog),
                    SlashOption.Enum("option", ChannelOption.SelectChannel),
                    SlashOption.Channel("value", Guild.General)
                )
            )
        );

        reply.Description.ShouldBe(
            missing == "module"
                ? "This module is disabled in this server."
                : "You do not have the required permissions to use this command."
        );
        (await LogChannelAsync(GuildLogType.UserJoined)).ShouldBeNull();
    }

    /// <summary>The reply names the setting as the member chose it, not by its code name.</summary>
    [Fact]
    public async Task Set_Reply_UsesTheSettingsDisplayName() =>
        (
            await SetAsync(UserLogSetting.JoinLog, ChannelOption.SelectChannel, Guild.General)
        ).Description.ShouldBe($"Updated the join log to {Guild.General.Mention}");

    private Task<FakeReply> UserAsync(SlashOption subcommand) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "log",
            Guild.Admin,
            SlashOption.Group("user", subcommand)
        );

    private Task<FakeReply> SetAsync(
        UserLogSetting setting,
        ChannelOption option,
        FakeChannel? channel = null
    ) =>
        UserAsync(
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

    private async Task<ulong?> LogChannelAsync(GuildLogType logType) =>
        (await this._bot.Settings.LogChannelAsync(logType, GuildId)).Match(
            channel => (ulong?)channel.Value,
            () => null
        );
}
