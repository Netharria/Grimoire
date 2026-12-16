// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.Enums;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using Microsoft.Extensions.DependencyInjection;
using LogSetting = Grimoire.Features.Logging.Settings.LogSettingsCommands.Message.MessageLogSetting;
using OverrideSetting = Grimoire.Features.Logging.Settings.LogSettingsCommands.Message.MessageLogOverrideSetting;

namespace Grimoire.IntegrationTests.Logging;

/// <summary>
///     <c>/Log Message</c> cases that <see cref="MessageLogSettingsTests" /> doesn't cover, and the Log Views' module
///     gates.
/// </summary>
[Collection(TestCollections.Logging)]
public sealed class MessageLogSettingsGapTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database, secondGuild: true);
        await this._bot.ConfigureModerationAsync();
        await this._bot.ConfigureMessageLogAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>Setting the channel it already has counts as saved, and the mod log gets the line again.</summary>
    [Fact]
    public async Task Set_ToTheSameChannelAgain_RepliesAndLogsAgain()
    {
        var logLine = $"{Guild.Admin.MemberMention} updated DeleteLog to {Guild.General.Mention}.";
        await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.General);
        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>() == logLine);

        (await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.General)).Description
            .ShouldBe($"Updated DeleteLog to {Guild.General.Mention}");

        (await GrimoireTestBot.EventuallyAsync(() => Task.FromResult(ModLogPostsWith(logLine)), count => count == 2))
            .ShouldBe(2);
        (await LogChannelAsync(GuildLogType.MessageDeleted)).ShouldBe(Guild.General.Id);
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Off ignores a channel given with it.</summary>
    [Fact]
    public async Task Set_OffWithAChannel_IgnoresTheChannel()
    {
        await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.ModLog);

        (await SetAsync(LogSetting.DeleteLog, ChannelOption.Off, Guild.General)).Description
            .ShouldBe("Disabled DeleteLog.");

        (await LogChannelAsync(GuildLogType.MessageDeleted)).ShouldBeNull();
    }

    /// <summary>A category can't hold messages, and can't be a log channel.</summary>
    [Fact]
    public async Task Set_ToACategory_IsRefused()
    {
        (await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.Category)).Description
            .ShouldBe($"{Guild.Category.Mention} can't hold messages. Pick a text channel.");
        (await LogChannelAsync(GuildLogType.MessageDeleted)).ShouldBeNull();
    }

    /// <summary>Log channels are per guild.</summary>
    [Fact]
    public async Task Set_InOneGuild_LeavesTheOtherGuildsViewAtNone()
    {
        var second = this._bot.SecondGuild!;
        await this._bot.SetModuleAsync(Module.MessageLog, true, second);
        await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.General);
        (await MessageAsync(SlashOption.Subcommand("view"))).Description.ShouldNotBeNull()
            .ShouldContain($"**Delete Log:** {Guild.General.Mention}");

        var reply = await this._bot.RunSlashCommandAndWaitAsync(second.General, "log", second.Admin,
            SlashOption.Group("message", SlashOption.Subcommand("view")));

        reply.Description.ShouldBe("**Delete Log:** None\n**Bulk Delete Log:** None\n**Edit Log:** None\n");
    }

    /// <summary>The reply names the setting as the member chose it, not by its code name.</summary>
    [Fact(Skip = "Fails: the reply says \"Updated DeleteLog to ...\", the code name. KI-66")]
    public async Task Set_Reply_UsesTheSettingsDisplayName()
        => (await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.General)).Description
            .ShouldBe($"Updated Delete Message Log to {Guild.General.Mention}");

    /// <summary>With no channel option, the override applies to the channel the command ran in.</summary>
    [Fact]
    public async Task Override_WithoutAChannel_AppliesToTheCurrentChannel()
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync(Guild.Announcements, "log", Guild.Admin,
            SlashOption.Group("message",
                SlashOption.Subcommand("override", SlashOption.Enum("option", OverrideSetting.Never))));

        reply.Description.ShouldBe(
            $"Will now never log messages from {Guild.Announcements.Mention} and its sub channels/threads.");
        var row = (await OverrideRowsAsync()).ShouldHaveSingleItem();
        row.ChannelId.ShouldBe(new ChannelId(Guild.Announcements.Id));
        row.ChannelOption.ShouldBe(MessageLogOverrideOption.NeverLog);
    }

    /// <summary>Inherit on a channel with no override still says it was removed, and stores nothing.</summary>
    [Fact]
    public async Task Override_InheritWithNoOverride_RepliesRemoved_AndStoresNothing()
    {
        (await OverrideAsync(OverrideSetting.Inherit, Guild.General)).Description
            .ShouldBe("Override was successfully removed from the channel.");

        (await OverrideRowsAsync()).ShouldBeEmpty();
    }

    /// <summary>An override only stops new messages being saved; edits and deletes of saved ones still log.</summary>
    [Fact]
    public async Task Override_Never_StillLogsEditsAndDeletesOfMessagesSavedBefore()
    {
        foreach (var logType in new[] { GuildLogType.MessageEdited, GuildLogType.MessageDeleted })
            (await Settings.SetLogChannelSetting(logType, GuildId, new ModeratorId(Guild.Owner.Id),
                new ChannelId(Guild.ModLog.Id), TestContext.Current.CancellationToken)).ShouldBeSetOrUnchanged();
        var messageId = this._bot.SendMessage(Guild.User1, Guild.General, "before");
        await GrimoireTestBot.EventuallyAsync(() => MessageSavedAsync(messageId), saved => saved);
        await OverrideAsync(OverrideSetting.Never, Guild.General);

        this._bot.EditMessage(messageId, Guild.User1, Guild.General, "after");
        await WaitForLogAsync($"Message edited in #{Guild.General.Name}");
        this._bot.DeleteMessage(messageId, Guild.General);
        await WaitForLogAsync($"Message deleted in #{Guild.General.Name}");

        (await HistoryOfAsync<MessageEditedEntry>(messageId)).ShouldHaveSingleItem();
        (await GrimoireTestBot.EventuallyAsync(() => HistoryOfAsync<MessageDeletedEntry>(messageId),
                rows => rows.Count == 1))
            .ShouldHaveSingleItem();
    }

    /// <summary>Override needs the module and Manage Server, like the rest of the group.</summary>
    [Theory]
    [InlineData("permission")]
    [InlineData("module")]
    public async Task Override_NeedsManageGuildAndTheModule(string missing)
    {
        if (missing == "module")
            await this._bot.SetModuleAsync(Module.MessageLog, false);

        var reply = await this._bot.RunSlashCommandAndWaitAsync("log",
            missing == "module" ? Guild.Admin : Guild.Moderator,
            SlashOption.Group("message", SlashOption.Subcommand("override",
                SlashOption.Enum("option", OverrideSetting.Never),
                SlashOption.Channel("channel", Guild.General))));

        reply.Description.ShouldBe(missing == "module"
            ? "This module is disabled in this server."
            : "You do not have the required permissions to use this command.");
        (await OverrideRowsAsync()).ShouldBeEmpty();
    }

    /// <summary>Never and Always overrides are listed publicly; an Inherit one is left out.</summary>
    [Fact]
    public async Task ViewOverrides_ListsNeverAndAlways_ButNotInherit()
    {
        await OverrideAsync(OverrideSetting.Never, Guild.Announcements);
        await OverrideAsync(OverrideSetting.Always, Guild.PublicThread);
        await OverrideAsync(OverrideSetting.Never, Guild.General);
        await OverrideAsync(OverrideSetting.Inherit, Guild.General);

        var reply = await MessageAsync(SlashOption.Subcommand("view_overrides"));

        reply.IsEphemeral.ShouldBeFalse();
        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Channel Override Settings");
        reply.Description.ShouldNotBeNull().Split('\n').ShouldBe(
            [$"{Guild.Announcements.Mention} - Never Log", $"{Guild.PublicThread.Mention} - Always Log"],
            true);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>With no overrides, the embed says so, not a blank body.</summary>
    [Fact(Skip = "Fails: with no overrides the embed has a heading and an empty body. KI-71")]
    public async Task ViewOverrides_WithNoOverrides_SaysSo()
        => (await MessageAsync(SlashOption.Subcommand("view_overrides"))).Description
            .ShouldNotBeNullOrWhiteSpace();

    /// <summary>
    ///     An override on a channel deleted while the message log was off is left out of the list, and its row stays.
    /// </summary>
    [Fact]
    public async Task ViewOverrides_LeavesOutDeletedChannels_ButKeepsTheirRows()
    {
        await OverrideAsync(OverrideSetting.Never, Guild.Announcements);
        await OverrideAsync(OverrideSetting.Never, Guild.General);
        await this._bot.DeleteChannelWhileOffAsync(Guild.Announcements, Module.MessageLog);

        (await MessageAsync(SlashOption.Subcommand("view_overrides"))).Description
            .ShouldBe($"{Guild.General.Mention} - Never Log");

        (await OverrideRowsAsync()).Select(row => row.ChannelId)
            .ShouldContain(new ChannelId(Guild.Announcements.Id));
    }

    /// <summary>
    ///     Both Log Views are refused with their module off, unlike <c>/ModSettings View</c> and
    ///     <c>/LevelSettings View</c>.
    /// </summary>
    [Fact]
    public async Task LogViews_WithTheirModulesOff_AreBothRefused()
    {
        await this._bot.SetModuleAsync(Module.MessageLog, false);
        await this._bot.SetModuleAsync(Module.UserLog, false);

        foreach (var group in new[] { "message", "user" })
            (await this._bot.RunSlashCommandAndWaitAsync("log", Guild.Admin,
                    SlashOption.Group(group, SlashOption.Subcommand("view"))))
                .Description.ShouldBe("This module is disabled in this server.", group);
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

    private int ModLogPostsWith(string description)
        => this._bot.Rest.Requests.Count(request => this._bot.IsModLogPost(request)
                                                    && request.Json?["embeds"]?[0]?["description"]?.ToString() ==
                                                    description);

    /// <summary>The overrides in the stored document, read past the cache.</summary>
    private async Task<List<OverrideRow>> OverrideRowsAsync()
    {
        await using var dbContext = database.CreateSettingsDbContext();
        return (await SettingsRows.LatestParsed<MessageLogOverrides>(dbContext, GuildId,
                TestContext.Current.CancellationToken))
            .Channels.Pairs.Select(pair => new OverrideRow(pair.Key, pair.Value)).ToList();
    }

    private async Task<bool> MessageSavedAsync(ulong messageId)
    {
        await using var dbContext = database.CreateDbContext();
        return await dbContext.Messages.AnyAsync(message => message.Id == new MessageId(messageId));
    }

    private Task<JsonNode> WaitForLogAsync(string title)
        => this._bot.WaitForModLogEmbedAsync(embed => embed["author"]?["name"]?.GetValue<string>() == title);

    private async Task<List<T>> HistoryOfAsync<T>(ulong messageId) where T : MessageHistoryEntry
    {
        await using var dbContext = database.CreateDbContext();
        return await dbContext.MessageHistory.OfType<T>().Where(entry => entry.MessageId == new MessageId(messageId))
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    private sealed record OverrideRow(ChannelId ChannelId, MessageLogOverrideOption ChannelOption);
}
