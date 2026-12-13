// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>Settings that name a channel Discord deletes come off, through the gateway's delete event.</summary>
[Collection("Test collection")]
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
    ///     problem that names the channel by id and the command to choose another.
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
            .StartsWith($"The channel `{this.Guild.Announcements.Id}` was deleted", StringComparison.Ordinal) == true);
        issue["author"]!["name"]!.GetValue<string>().ShouldBe("Setup problem");
        issue["description"]!.GetValue<string>().ShouldStartWith(
            $"The channel `{this.Guild.Announcements.Id}` was deleted, so I turned off the delete log.\n"
            + "**Suggested fix:** Choose another channel with `/Log Message Set`.");
        await using var settingsContext = database.CreateSettingsDbContext();
        var latest = await SettingsRows.LatestDocument(settingsContext, this.GuildId, SettingsDocument.MessageLog,
            TestContext.Current.CancellationToken);
        latest!.SetBy.ShouldBe(new ModeratorId(this.Guild.Bot.Id));
        SettingsJson.Parse<MessageLogConfig>(latest.Value).DeleteLogChannel.ShouldBeNull();
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }
}
