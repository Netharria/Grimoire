// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.IntegrationTests.Leveling;
using Grimoire.Settings.Domain.Documents;
using Microsoft.Extensions.DependencyInjection;
using ZiggyCreatures.Caching.Fusion;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     A settings lookup that fails is handled, not turned into a <c>NullReferenceException</c>. A table
///     is renamed to make its reads fail. Anything the command checks first, such as whether its module is on, is read
///     before that, so it comes from the cache.
/// </summary>
[Collection(TestCollections.SharedSettings)]
public sealed class SettingLookupFailureTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);

    private IFusionCache SettingsCache =>
        this
            ._bot.Services.GetRequiredService<IFusionCacheProvider>()
            .GetCache(Functional.Settings.SettingsCache.Name);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.SetModuleAsync(Module.Leveling, true);
        await this._bot.SetModuleAsync(Module.Moderation, true);
        await this._bot.ReadSettingAsync<ModuleStates>();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>A failed read is answered as an outage: the generic reply, privately.</summary>
    [Fact]
    public async Task ModulesView_WhenTheModulesCannotBeRead_GivesTheGenericReplyPrivately()
    {
        await this.SettingsCache.RemoveAsync(
            Functional.Settings.SettingsCache.Document(SettingsDocument.Modules, this.GuildId),
            token: TestContext.Current.CancellationToken
        );
        var reply = await this.WhileUnreadableAsync(SettingsTable.Documents, () =>
            this._bot.RunSlashCommandAndWaitAsync(
                "modules",
                this.Guild.Admin,
                SlashOption.Subcommand("view")
            )
        );

        reply
            .Description.ShouldNotBeNull()
            .ShouldStartWith("Something went wrong while running `/Modules View`.");
        reply.IsEphemeral.ShouldBeTrue();
        this.ShouldNotHaveCrashed();
    }

    /// <summary>
    ///     A gated command, with the module states never loaded and the table unreadable, gives the generic reply,
    ///     not "this module is disabled".
    /// </summary>
    [Fact]
    public async Task AGatedCommand_WhenTheModuleStatesCannotBeRead_GivesTheGenericReply_NotThatTheModuleIsOff()
    {
        await this.SettingsCache.RemoveAsync(
            Functional.Settings.SettingsCache.Document(SettingsDocument.Modules, this.GuildId),
            token: TestContext.Current.CancellationToken
        );
        var reply = await this.WhileUnreadableAsync(SettingsTable.Documents, () =>
            this._bot.RunSlashCommandAndWaitAsync(
                "mutes",
                this.Guild.Admin,
                SlashOption.Subcommand("view")
            )
        );

        reply
            .Description.ShouldNotBeNull()
            .ShouldStartWith("Something went wrong while running `/Mutes View`.");
        reply.IsEphemeral.ShouldBeTrue();
        this.ShouldNotHaveCrashed();
    }

    /// <summary>
    ///     With the module states loaded once and since expired, an outage serves the last good value, so the
    ///     gate passes. The command then fails on the XP exclusions, which were never loaded, with the generic reply,
    ///     which shows the gate let it through.
    /// </summary>
    [Fact]
    public async Task AGatedCommand_WithExpiredModuleStatesDuringAnOutage_PassesTheGate_OnTheLastGoodValue()
    {
        await this.SettingsCache.ExpireAsync(
            Functional.Settings.SettingsCache.Document(SettingsDocument.Modules, this.GuildId),
            token: TestContext.Current.CancellationToken
        );
        var reply = await this.WhileUnreadableAsync(SettingsTable.Documents, () =>
            this._bot.RunSlashCommandAndWaitAsync(
                "ignore",
                this.Guild.Admin,
                SlashOption.Subcommand("view")
            )
        );

        reply
            .Description.ShouldNotBeNull()
            .ShouldStartWith("Something went wrong while running `/Ignore View`.");
        this.ShouldNotHaveCrashed();
    }

    /// <summary>A failed read is answered as an outage: the generic reply, privately.</summary>
    [Fact]
    public async Task LevelSettingsView_WhenTheSettingsCannotBeRead_GivesTheGenericReplyPrivately()
    {
        var reply = await this.WhileUnreadableAsync(SettingsTable.Documents, () =>
            this._bot.RunSlashCommandAndWaitAsync(
                "level_settings",
                this.Guild.Admin,
                SlashOption.Subcommand("view")
            )
        );

        reply
            .Description.ShouldNotBeNull()
            .ShouldStartWith("Something went wrong while running `/LevelSettings View`.");
        reply.IsEphemeral.ShouldBeTrue();
        this.ShouldNotHaveCrashed();
    }

    /// <summary>A rewards document that doesn't parse is a defect: the generic reply, privately.</summary>
    [Fact]
    public async Task RewardsView_WhenTheRewardsCannotBeRead_GivesTheGenericReplyPrivately()
    {
        var reply = await this.WhileRewardsUnreadableAsync(() =>
            this._bot.RunSlashCommandAndWaitAsync(
                "rewards",
                this.Guild.Admin,
                SlashOption.Subcommand("view")
            )
        );

        reply
            .Description.ShouldNotBeNull()
            .ShouldStartWith("Something went wrong while running `/Rewards View`.");
        reply.IsEphemeral.ShouldBeTrue();
        this.ShouldNotHaveCrashed();
    }

    [Fact]
    public async Task Level_WhenTheRewardsCannotBeRead_StillShowsTheLevel()
    {
        var reply = await this.WhileRewardsUnreadableAsync(() =>
            this._bot.RunSlashCommandAndWaitAsync("level", this.Guild.User1)
        );

        Field(reply.Embed!, "Level").ShouldBe("1");
        Field(reply.Embed!, "Next Reward").ShouldBe("Unavailable");
        this.ShouldNotHaveCrashed();
    }

    [Fact]
    public async Task UserInfo_WhenTheRewardsCannotBeRead_LeavesOutOnlyTheLevelFields()
    {
        var reply = await this.WhileRewardsUnreadableAsync(() =>
            this._bot.RunSlashCommandAndWaitAsync(
                "user_info",
                this.Guild.Admin,
                SlashOption.User("user", this.Guild.User1)
            )
        );

        FieldNames(reply.Embed!).ShouldBe(["Joined On", "Warns", "Mutes", "Bans"]);
        this.ShouldNotHaveCrashed();
    }

    [Fact]
    public async Task GainingXp_WhenTheRewardsCannotBeRead_KeepsTheXp_AndDoesNotCrash()
    {
        await this.WhileRewardsUnreadableAsync(async () =>
        {
            this._bot.SendMessage(this.Guild.User1, this.Guild.General, "hello");
            return await this._bot.Logs.WaitForAsync(
                logEvent =>
                    logEvent
                        .RenderMessage()
                        .Contains("MessageCreated.xp", StringComparison.Ordinal),
                TimeSpan.FromSeconds(10)
            );
        });
        await this._bot.SettleAsync();

        (
            await database.Rows.EntriesAsync(this.GuildId, new UserId(this.Guild.User1.Id))
        ).Count.ShouldBe(1);
        this.ShouldNotHaveCrashed();
    }

    /// <summary>A null in place of the failed value surfaces as either, depending on whether LINQ or the code reads it.</summary>
    private void ShouldNotHaveCrashed() =>
        this
            ._bot.Logs.Events.Select(logEvent => logEvent.Exception)
            .Where(exception => exception is NullReferenceException or ArgumentNullException)
            .ShouldBeEmpty();

    private static string[] FieldNames(JsonNode embed) =>
        [.. (embed["fields"]?.AsArray() ?? []).Select(field => field!["name"]!.GetValue<string>())];

    private static string Field(JsonNode embed, string name) =>
        embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)![
            "value"
        ]!.GetValue<string>();

    private async Task<T> WhileUnreadableAsync<T>(SettingsTable table, Func<Task<T>> action)
    {
        await using var unreadable = await database.MakeSettingsTablesUnreadableAsync(table);
        return await action();
    }

    /// <summary>
    ///     Makes only the rewards unreadable, by storing a rewards document that doesn't parse. That fails the same way
    ///     an outage does, and leaves the other documents readable.
    /// </summary>
    private async Task<T> WhileRewardsUnreadableAsync<T>(Func<Task<T>> action)
    {
        await database.Rows.Execute(
            SettingsRows.AddRawVersion(
                this.GuildId,
                SettingsDocument.Rewards,
                1,
                """{"Roles": "unreadable"}"""
            )
        );

        await this.SettingsCache.RemoveAsync(
            Functional.Settings.SettingsCache.Document(SettingsDocument.Rewards, this.GuildId),
            token: TestContext.Current.CancellationToken
        );
        return await action();
    }
}
