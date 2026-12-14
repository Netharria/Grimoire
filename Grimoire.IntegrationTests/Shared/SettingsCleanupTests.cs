// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>Settings that name a channel Discord deletes come off, through the gateway's delete event.</summary>
[Collection(TestCollections.SharedSettings)]
public sealed class SettingsCleanupTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>
    ///     Deleting the delete log's channel turns that log off, written by the bot, and the moderation log gets a setup
    ///     problem that names the channel and the command to choose another.
    /// </summary>
    [Fact]
    public async Task DeletingALogChannel_TurnsTheLogOff_AndRaisesAnIssue()
    {
        var settings = this._bot.Services.GetRequiredService<SettingsModule>();
        await this._bot.SetModuleAsync(Module.MessageLog, true);
        (await settings.SetLogChannelSetting(GuildLogType.MessageDeleted, this.GuildId,
            new ModeratorId(this.Guild.Owner.Id), new ChannelId(this.Guild.Announcements.Id))).ShouldBeSetOrUnchanged();

        this._bot.DeleteChannel(this.Guild.Announcements);

        var issue = await this._bot.WaitForModLogEmbedAsync(embed => embed["description"]?.GetValue<string>()
            .StartsWith("The delete log channel", StringComparison.Ordinal) == true);
        issue["author"]!["name"]!.GetValue<string>().ShouldBe("Setup problem");
        issue["description"]!.GetValue<string>().ShouldStartWith(
            $"The delete log channel (#{this.Guild.Announcements.Name}) was deleted, so I turned off the delete log.\n"
            + "**Fix (by hand):** Choose another channel with `/Log Message Set`.");
        await using var settingsContext = database.CreateSettingsDbContext();
        var latest = await SettingsRows.LatestDocument(settingsContext, this.GuildId, SettingsDocument.MessageLog,
            TestContext.Current.CancellationToken);
        latest!.SetBy.ShouldBe(new ModeratorId(this.Guild.Bot.Id));
        SettingsJson.Parse<MessageLogConfig>(latest.Value).DeleteLogChannel.ShouldBeNull();
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    private async Task SetDeleteLogAsync(ChannelId channel)
    {
        var settings = this._bot.Services.GetRequiredService<SettingsModule>();
        await this._bot.SetModuleAsync(Module.MessageLog, true);
        (await settings.SetLogChannelSetting(GuildLogType.MessageDeleted, this.GuildId,
            new ModeratorId(this.Guild.Owner.Id), channel)).ShouldBeSetOrUnchanged();
    }

    private async Task<MessageLogConfig> MessageLogAsync()
    {
        await using var settingsContext = database.CreateSettingsDbContext();
        var latest = await SettingsRows.LatestDocument(settingsContext, this.GuildId, SettingsDocument.MessageLog,
            TestContext.Current.CancellationToken);
        return SettingsJson.Parse<MessageLogConfig>(latest!.Value);
    }

    /// <summary>
    ///     A log channel deleted while the bot wasn't watching comes off at the weekly scan, once Discord answers Unknown
    ///     Channel and confirms the bot is still in the server, and the moderation log gets the scan's setup problem.
    /// </summary>
    [Fact]
    public async Task TheScan_TurnsOffALogWhoseChannelDiscordSaysIsDeleted()
    {
        await this.SetDeleteLogAsync(new ChannelId(1_100_000_000_000_009_999));

        await this._bot.RunEffectTickAsync<SettingsScanService>();

        var issue = await this._bot.WaitForModLogEmbedAsync(embed => embed["description"]?.GetValue<string>()
            .StartsWith("Some channels and roles", StringComparison.Ordinal) == true);
        issue["description"]!.GetValue<string>().ShouldStartWith(
            "Some channels and roles my settings named were deleted while I was offline or their module was off, so I "
            + "turned off the delete log.");
        (await this.MessageLogAsync()).DeleteLogChannel.ShouldBeNull();
        this._bot.Rest.Requests.ShouldContain(request => request.Path == $"guilds/{this.Guild.Id}");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>When Discord says the bot is no longer in the server, the scan changes nothing there.</summary>
    [Fact]
    public async Task TheScan_ChangesNothingInAServerDiscordSaysTheBotLeft()
    {
        var gone = new ChannelId(1_100_000_000_000_009_999);
        await this.SetDeleteLogAsync(gone);
        this.Guild.Left = true;

        await this._bot.RunEffectTickAsync<SettingsScanService>();
        await this._bot.SettleAsync();

        (await this.MessageLogAsync()).DeleteLogChannel.ShouldBe(gone);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A setting whose channel the server still holds is left as it is, without asking Discord.</summary>
    [Fact]
    public async Task TheScan_LeavesASettingWhoseChannelIsThere()
    {
        var there = new ChannelId(this.Guild.Announcements.Id);
        await this.SetDeleteLogAsync(there);

        await this._bot.RunEffectTickAsync<SettingsScanService>();
        await this._bot.SettleAsync();

        (await this.MessageLogAsync()).DeleteLogChannel.ShouldBe(there);
        this._bot.Rest.Requests.ShouldNotContain(request => request.Path == $"channels/{there.Value}");
    }
}
