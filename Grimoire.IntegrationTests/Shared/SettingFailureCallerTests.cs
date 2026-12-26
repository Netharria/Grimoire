// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.IntegrationTests.Leveling;
using Grimoire.IntegrationTests.Moderation;
using Grimoire.Settings.Domain.Documents;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     The mute and XP-ignore lookups report a failure, and each caller handles it. These check that none of them
///     carries on as if the lookup had worked.
/// </summary>
[Collection(TestCollections.SharedSettings)]
public sealed class SettingFailureCallerTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;
    private ulong _muteRoleId;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        foreach (var module in new[] { Module.Leveling, Module.AntiSpam })
            await this._bot.SetModuleAsync(module, true);
        this._muteRoleId = this._bot.Rest.CreateRole("Muted");
        await this._bot.SetMuteRoleAsync(this._muteRoleId);
        await this._bot.ReadSettingAsync<ModuleStates>();
        await this._bot.ReadSettingAsync<LevelingConfig>();
        await this._bot.ReadSettingAsync<LevelRewards>();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>
    ///     The spam filter records the sin and the mute in one transaction before it gives the role, as /Mute does. A
    ///     mute that can't be recorded leaves no sin and gives no role; the handler fails, which alerts.
    /// </summary>
    [Fact]
    public async Task SpamFilter_WhenTheMuteCannotBeRecorded_GivesNoRole_AndLeavesNoSin()
    {
        await using (await database.RefuseSettingsInsertsAsync(SettingsTable.Mutes))
        {
            for (var i = 0; i < 6; i++)
            {
                this._bot.SendMessage(this.Guild.User1, this.Guild.General, "buy cheap gold now");
                await Task.Delay(TimeSpan.FromMilliseconds(30), Token);
            }

            await GrimoireTestBot.EventuallyAsync(
                () => Task.FromResult(this._bot.Logs.Errors.Count),
                errors => errors > 0
            );
        }

        this._bot.Rest.Requests.ShouldNotContain(request =>
            request.Method == HttpMethod.Put
            && request.Path.EndsWith($"/roles/{this._muteRoleId}", StringComparison.Ordinal)
        );
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldNotContain(this._muteRoleId);
        (await database.Rows.CountsAsync()).Sins.ShouldBe(0);
    }

    /// <summary>
    ///     The role comes off first; a record that can't then be cleared is an outage: the generic reply and an alert,
    ///     and no log. The mute ends at its end time.
    /// </summary>
    [Fact]
    public async Task Unmute_WhenTheMuteCannotBeCleared_TakesTheRoleOff_AndGivesTheGenericReply()
    {
        await this._bot.SeedActiveMuteAsync(
            this.GuildId,
            new UserId(this.Guild.User1.Id),
            new ModeratorId(this.Guild.Moderator.Id),
            new RoleId(this._muteRoleId)
        );
        this._bot.SetRolesByHand(this.Guild.User1, this._muteRoleId);
        await this._bot.SettleAsync();

        FakeReply reply;
        await using (await database.RefuseSettingsInsertsAsync(SettingsTable.Mutes))
            reply = await this._bot.RunSlashCommandAndWaitAsync(
                "unmute",
                this.Guild.Moderator,
                SlashOption.User("user", this.Guild.User1)
            );

        reply
            .Description.ShouldNotBeNull()
            .ShouldStartWith("Something went wrong while running `/Unmute`.");
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldNotContain(this._muteRoleId);
        (await this._bot.SentAfterSettlingAsync(this._bot.IsModLogPost)).ShouldBeFalse();
    }

    [Fact]
    public async Task IgnoreAdd_WhenItCannotBeSaved_GivesTheGenericReplyPrivately_AndLogsNothing()
    {
        var editor = await this._bot.OpenEditorAsync(
            this.Guild.Admin,
            "ignore",
            SlashOption.Subcommand("edit")
        );
        editor = await this._bot.AnswerOfAsync(
            this._bot.ClickButton(
                this.Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpm", "page")
            )
        );
        JsonNode answer;
        await using (await database.RefuseSettingsInsertsAsync(SettingsTable.Documents))
        {
            var pick = this._bot.ChooseMentionables(
                this.Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpm", "add"),
                [this.Guild.User1]
            );
            answer = (await this._bot.Rest.WaitForRequestAsync(pick.IsCallback)).Json!;
        }

        answer["data"]!["embeds"]![0]!["description"]!
            .GetValue<string>()
            .ShouldStartWith("Something went wrong. It's been reported.");
        ((int)answer["data"]!["flags"]!.GetValue<long>() & 64).ShouldBe(64);
        (await this._bot.SentAfterSettlingAsync(this._bot.IsModLogPost)).ShouldBeFalse();
    }

    [Fact]
    public async Task UserInfo_WhenTheIgnoreListCannotBeRead_SaysItDoesNotKnow()
    {
        FakeReply reply;
        await using (await database.MakeSettingsTablesUnreadableAsync(SettingsTable.Documents))
            reply = await this._bot.RunSlashCommandAndWaitAsync(
                "user_info",
                this.Guild.Admin,
                SlashOption.User("user", this.Guild.User1)
            );

        Field(reply.Embed!, "Can Gain Xp").ShouldBe("Unknown");
    }

    /// <summary>With the ignore list unknown, nobody gets XP.</summary>
    [Fact]
    public async Task GainingXp_WhenTheIgnoreListCannotBeRead_AwardsNothing_AndDoesNotCrash()
    {
        await using (await database.MakeSettingsTablesUnreadableAsync(SettingsTable.Documents))
        {
            this._bot.SendMessage(this.Guild.User1, this.Guild.General, "hello");
            await this._bot.Logs.WaitForAsync(
                logEvent =>
                    logEvent
                        .RenderMessage()
                        .Contains("MessageCreated.xp", StringComparison.Ordinal),
                TimeSpan.FromSeconds(10)
            );
            await this._bot.SettleAsync();
        }

        (await database.Rows.EntriesAsync(this.GuildId)).ShouldBeEmpty();
        this._bot.Logs.Events.ShouldNotContain(logEvent =>
            logEvent.MessageTemplate.Text.StartsWith(
                "Unhandled exception in event handler",
                StringComparison.Ordinal
            )
        );
    }

    private static string Field(JsonNode embed, string name) =>
        embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)![
            "value"
        ]!.GetValue<string>();
}
