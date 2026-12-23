// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Features.Shared.Commands;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LogSetting = Grimoire.Features.Logging.Settings.MessageLogSetting;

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
    private GuildId GuildId => new(Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database, secondGuild: true);
        await this._bot.ConfigureModerationAsync();
        await this._bot.ConfigureMessageLogAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>Setting the channel it already has says so, and the mod log doesn't get the line again.</summary>
    [Fact]
    public async Task Set_ToTheSameChannelAgain_SaysSo_AndDoesNotLogAgain()
    {
        var logLine = $"{Guild.Admin.Mention} updated the delete log to {Guild.General.Mention}.";
        await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.General);
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>() == logLine
        );

        (
            await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.General)
        ).Description.ShouldBe($"The delete log is already {Guild.General.Mention}.");

        await this._bot.SettleAsync();
        ModLogPostsWith(logLine).ShouldBe(1);
        (await LogChannelAsync(GuildLogType.MessageDeleted)).ShouldBe(Guild.General.Id);
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Off ignores a channel given with it.</summary>
    [Fact]
    public async Task Set_OffWithAChannel_IgnoresTheChannel()
    {
        await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.ModLog);

        (
            await SetAsync(LogSetting.DeleteLog, ChannelOption.Off, Guild.General)
        ).Description.ShouldBe("Disabled the delete log.");

        (await LogChannelAsync(GuildLogType.MessageDeleted)).ShouldBeNull();
    }

    /// <summary>A category can't hold messages, and can't be a log channel.</summary>
    [Fact]
    public async Task Set_ToACategory_IsRefused()
    {
        (
            await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.Category)
        ).Description.ShouldBe(
            $"{Guild.Category.Mention} can't hold messages. Pick a text channel."
        );
        (await LogChannelAsync(GuildLogType.MessageDeleted)).ShouldBeNull();
    }

    /// <summary>Log channels are per guild.</summary>
    [Fact]
    public async Task Set_InOneGuild_LeavesTheOtherGuildsViewAtNone()
    {
        var second = this._bot.SecondGuild!;
        await this._bot.SetModuleAsync(Module.MessageLog, true, second);
        await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.General);
        (await MessageAsync(SlashOption.Subcommand("view")))
            .Description.ShouldNotBeNull()
            .ShouldContain($"**Delete log:** {Guild.General.Mention}");

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            second.General,
            "log",
            second.Admin,
            SlashOption.Group("message", SlashOption.Subcommand("view"))
        );

        reply.Description.ShouldBe(
            "**Module Enabled:** True\n**Delete log:** Off\n**Bulk delete log:** Off\n**Edit log:** Off\n"
                + "**Reaction removal log:** Off\n**Reaction removal window:** 30 seconds"
        );
    }

    /// <summary>The reply names the setting as the member chose it, not by its code name.</summary>
    [Fact]
    public async Task Set_Reply_UsesTheSettingsDisplayName() =>
        (
            await SetAsync(LogSetting.DeleteLog, ChannelOption.SelectChannel, Guild.General)
        ).Description.ShouldBe($"Updated the delete log to {Guild.General.Mention}");

    /// <summary>A Never log rule only stops new messages being saved; edits and deletes of saved ones still log.</summary>
    [Fact]
    public async Task NeverLog_StillLogsEditsAndDeletesOfMessagesSavedBefore()
    {
        foreach (var logType in new[] { GuildLogType.MessageEdited, GuildLogType.MessageDeleted })
            await this._bot.SetLogChannelAsync(logType, Guild.ModLog);
        var messageId = this._bot.SendMessage(Guild.User1, Guild.General, "before");
        await GrimoireTestBot.EventuallyAsync(() => MessageSavedAsync(messageId), saved => saved);
        await RuleAsync("never", Guild.General);

        this._bot.EditMessage(messageId, Guild.User1, Guild.General, "after");
        await WaitForLogAsync($"Message edited in #{Guild.General.Name}");
        this._bot.DeleteMessage(messageId, Guild.General);
        await WaitForLogAsync($"Message deleted in #{Guild.General.Name}");

        (await HistoryOfAsync(messageId, MessageHistoryKind.Edited)).ShouldHaveSingleItem();
        (
            await GrimoireTestBot.EventuallyAsync(
                () => HistoryOfAsync(messageId, MessageHistoryKind.Deleted),
                rows => rows.Count == 1
            )
        ).ShouldHaveSingleItem();
    }

    /// <summary>Channels and ViewChannels need the module and Manage Server, like the rest of the group.</summary>
    [Theory]
    [InlineData("channels", "permission")]
    [InlineData("channels", "module")]
    [InlineData("view_channels", "permission")]
    [InlineData("view_channels", "module")]
    public async Task TheChannelRules_NeedManageGuildAndTheModule(string subcommand, string missing)
    {
        if (missing == "module")
            await this._bot.SetModuleAsync(Module.MessageLog, false);

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "log",
            missing == "module" ? Guild.Admin : Guild.Moderator,
            SlashOption.Group("message", SlashOption.Subcommand(subcommand))
        );

        reply.Description.ShouldBe(
            missing == "module"
                ? "This module is disabled in this server."
                : "You do not have the required permissions to use this command."
        );
        (await OverrideRowsAsync()).ShouldBeEmpty();
    }

    /// <summary>ViewChannels lists each rule publicly, a thread among the unlisted ones.</summary>
    [Fact]
    public async Task ViewChannels_ListsTheRules()
    {
        await RuleAsync("never", Guild.Announcements, Guild.General);
        await RuleAsync("always", Guild.PublicThread);
        await RuleAsync("clear", Guild.General);

        var reply = await MessageAsync(SlashOption.Subcommand("view_channels"));

        reply.IsEphemeral.ShouldBeFalse();
        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Message log channel rules");
        reply
            .Description.ShouldNotBeNull()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .ShouldBe([
                $"{Guild.Announcements.Mention} · ✖ Never log",
                $"{Guild.PublicThread.Mention} · ✔ Always log *(a thread, or a deleted channel)*",
            ]);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>With no rules, the view says None, not a blank body.</summary>
    [Fact]
    public async Task ViewChannels_WithNoRules_SaysNone() =>
        (await MessageAsync(SlashOption.Subcommand("view_channels"))).Description.ShouldBe("None");

    /// <summary>A rule on a channel deleted while the message log was off is marked in the list, and its row stays.</summary>
    [Fact]
    public async Task ViewChannels_MarksDeletedChannels_AndKeepsTheirRows()
    {
        await RuleAsync("never", Guild.Announcements, Guild.General);
        await this._bot.DeleteChannelWhileOffAsync(Guild.Announcements, Module.MessageLog);

        (await MessageAsync(SlashOption.Subcommand("view_channels")))
            .Description.ShouldNotBeNull()
            .ShouldContain(
                $"{Guild.Announcements.Mention} · ✖ Never log *(a thread, or a deleted channel)*"
            );

        (await OverrideRowsAsync())
            .Select(row => row.ChannelId)
            .ShouldContain(new ChannelId(Guild.Announcements.Id));
    }

    /// <summary>Both Log Views run with their module off and say so, as <c>/ModSettings View</c> does.</summary>
    [Fact]
    public async Task LogViews_WithTheirModulesOff_ShowTheModuleOff()
    {
        await this._bot.SetModuleAsync(Module.MessageLog, false);
        await this._bot.SetModuleAsync(Module.UserLog, false);

        foreach (var group in new[] { "message", "user" })
            (
                await this._bot.RunSlashCommandAndWaitAsync(
                    "log",
                    Guild.Admin,
                    SlashOption.Group(group, SlashOption.Subcommand("view"))
                )
            )
                .Description.ShouldNotBeNull()
                .ShouldStartWith("**Module Enabled:** False\n", customMessage: group);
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

    private int ModLogPostsWith(string description) =>
        this._bot.Rest.Requests.Count(request =>
            this._bot.IsModLogPost(request)
            && request.Json?["embeds"]?[0]?["description"]?.ToString() == description
        );

    /// <summary>The overrides in the stored document, read past the cache.</summary>
    private async Task<List<OverrideRow>> OverrideRowsAsync()
    {
        return (await SettingsRows.LatestParsed<MessageLogOverrides>(database.Rows, GuildId))
            .Channels.Pairs.Select(pair => new OverrideRow(pair.Key, pair.Value))
            .ToList();
    }

    private Task<bool> MessageSavedAsync(ulong messageId) => database.Rows.IsSavedAsync(messageId);

    private Task<JsonNode> WaitForLogAsync(string title) =>
        this._bot.WaitForModLogEmbedAsync(embed =>
            embed["author"]?["name"]?.GetValue<string>() == title
        );

    private Task<Seq<LoggingRows.StoredHistory>> HistoryOfAsync(
        ulong messageId,
        MessageHistoryKind kind
    ) => database.Rows.HistoryAsync(messageId, kind);

    private sealed record OverrideRow(ChannelId ChannelId, ChannelRule ChannelOption);
}
