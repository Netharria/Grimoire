// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     S-4: the mute and XP-ignore lookups now report a failure instead of throwing, so each caller has to handle it.
///     These check that none of them carries on as if it had worked.
/// </summary>
[Collection("Test collection")]
public sealed class SettingFailureCallerTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private static readonly TimeSpan _nothingHappensWindow = TimeSpan.FromSeconds(2);

    private GrimoireTestBot _bot = null!;
    private ulong _muteRoleId;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        foreach (var module in new[] { Module.Leveling, Module.AntiSpam })
            await this._bot.SetModuleAsync(module, true);
        this._muteRoleId = this._bot.Rest.CreateRole("Muted");
        (await this.Settings.SetMuteRole(this.GuildId, new ModeratorId(this.Guild.Owner.Id), new RoleId(this._muteRoleId), Token))
            .ShouldBeSaved();
        // Read now, so these come from the cache once a table is broken.
        foreach (var module in new[] { Module.Leveling, Module.Moderation, Module.AntiSpam })
            await this.Settings.IsModuleEnabled(module, this.GuildId, Token);
        await this.Settings.GetLevelingSettings(this.GuildId, Token);
        await this.Settings.GetLevelingRewardsAsync(this.GuildId, Token);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>
    ///     Nothing would ever lift a mute role given without a record. Since spec 3.7 the spam filter records first, the
    ///     sin and the mute in one transaction, as /Mute does (spec 3.4), so a mute that can't be recorded leaves no sin
    ///     and gives no role; the handler fails, which alerts.
    /// </summary>
    [Fact]
    public async Task SpamFilter_WhenTheMuteCannotBeRecorded_GivesNoRole_AndLeavesNoSin()
    {
        await using (await database.RefuseSettingsInsertsAsync("MuteRow"))
        {
            for (var i = 0; i < 6; i++)
            {
                this._bot.SendMessage(this.Guild.User1, this.Guild.General, "buy cheap gold now");
                await Task.Delay(TimeSpan.FromMilliseconds(30), Token);
            }

            await GrimoireTestBot.EventuallyAsync(() => Task.FromResult(this._bot.Logs.Errors.Count),
                errors => errors > 0);
        }

        this._bot.Rest.Requests.ShouldNotContain(request => request.Method == HttpMethod.Put
                                                            && request.Path.EndsWith($"/roles/{this._muteRoleId}", StringComparison.Ordinal));
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldNotContain(this._muteRoleId);
        await using var dbContext = database.CreateDbContext();
        (await dbContext.Sins.AnyAsync(Token)).ShouldBeFalse();
    }

    /// <summary>
    ///     Spec 3.4: the role comes off first; a record that can't then be cleared is an outage, so the generic reply and
    ///     an alert, and no log. The mute ends at its end time, as before.
    /// </summary>
    [Fact]
    public async Task Unmute_WhenTheMuteCannotBeCleared_TakesTheRoleOff_AndGivesTheGenericReply()
    {
        await this._bot.SeedActiveMuteAsync(this.GuildId, new UserId(this.Guild.User1.Id),
            new ModeratorId(this.Guild.Moderator.Id), new RoleId(this._muteRoleId));
        this._bot.SetRolesByHand(this.Guild.User1, this._muteRoleId);
        await Task.Delay(TimeSpan.FromMilliseconds(200), Token);

        FakeReply reply;
        await using (await database.RefuseSettingsInsertsAsync("MuteRow"))
            reply = await this._bot.RunSlashCommandAndWaitAsync("unmute", this.Guild.Moderator,
                SlashOption.User("user", this.Guild.User1));

        reply.Description.ShouldNotBeNull().ShouldStartWith("Something went wrong while running `/Unmute`.");
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldNotContain(this._muteRoleId);
        (await this._bot.Rest.ReceivesRequestWithinAsync(this._bot.IsModLogPost, _nothingHappensWindow)).ShouldBeFalse();
    }

    [Fact]
    public async Task IgnoreAdd_WhenItCannotBeSaved_SaysSoPrivately_AndLogsNothing()
    {
        FakeReply reply;
        await using (await database.RefuseSettingsInsertsAsync("GuildSettingRow"))
            reply = await this._bot.RunSlashCommandAndWaitAsync("ignore", this.Guild.Admin,
                SlashOption.Subcommand("add", SlashOption.MentionableUser("items_0", this.Guild.User1)));

        reply.Description.ShouldBe("Could not save the ignored items.");
        reply.IsEphemeral.ShouldBeTrue();
        (await this._bot.Rest.ReceivesRequestWithinAsync(this._bot.IsModLogPost, _nothingHappensWindow)).ShouldBeFalse();
    }

    [Fact]
    public async Task UserInfo_WhenTheIgnoreListCannotBeRead_SaysItDoesNotKnow()
    {
        FakeReply reply;
        await using (await database.MakeSettingsTablesUnreadableAsync("GuildSettingRow"))
            reply = await this._bot.RunSlashCommandAndWaitAsync("user_info", this.Guild.Admin,
                SlashOption.User("user", this.Guild.User1));

        Field(reply.Embed!, "Can Gain Xp").ShouldBe("Unknown");
    }

    /// <summary>As decided for S-4: with the ignore list unknown, nobody gets XP, rather than everybody.</summary>
    [Fact]
    public async Task GainingXp_WhenTheIgnoreListCannotBeRead_AwardsNothing_AndDoesNotCrash()
    {
        await using (await database.MakeSettingsTablesUnreadableAsync("GuildSettingRow"))
        {
            this._bot.SendMessage(this.Guild.User1, this.Guild.General, "hello");
            await this._bot.Logs.WaitForAsync(logEvent => logEvent.RenderMessage().StartsWith(
                "Settings module operation failed", StringComparison.Ordinal), TimeSpan.FromSeconds(10));
            await Task.Delay(TimeSpan.FromMilliseconds(500), Token);
        }

        await using var dbContext = database.CreateDbContext();
        (await dbContext.XpHistory.AnyAsync(Token)).ShouldBeFalse();
        this._bot.Logs.Events.ShouldNotContain(logEvent => logEvent.MessageTemplate.Text.StartsWith(
            "Unhandled exception in event handler", StringComparison.Ordinal));
    }

    private static string Field(JsonNode embed, string name)
        => embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)!["value"]!.GetValue<string>();
}
