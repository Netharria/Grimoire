// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Helpers;
using Grimoire.Settings.Services;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ZiggyCreatures.Caching.Fusion;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     I-5 and X-5: a settings lookup that fails is handled, not turned into a <c>NullReferenceException</c>. A table
///     is renamed to make its reads fail. Anything the command checks first, such as whether its module is on, is read
///     before that, so it comes from the cache.
/// </summary>
[Collection("Test collection")]
public sealed class SettingLookupFailureTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();

    private IFusionCache SettingsCache =>
        this._bot.Services.GetRequiredService<IFusionCacheProvider>().GetCache(Grimoire.Settings.Helpers.SettingsCache.Name);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.SetModuleAsync(Module.Leveling, true);
        await this._bot.SetModuleAsync(Module.Moderation, true);
        foreach (var module in new[] { Module.Leveling, Module.Moderation, Module.UserLog })
            await this.Settings.IsModuleEnabled(module, this.GuildId, TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    [Fact]
    public async Task ModulesView_WhenTheModulesCannotBeRead_SaysSoPrivately()
    {
        // The set-up read the Modules document, and a warm cache answers through an outage (spec 2.2), so start cold.
        await this.SettingsCache.RemoveAsync(Grimoire.Settings.Helpers.SettingsCache.Document(SettingsDocument.Modules, this.GuildId),
            token: TestContext.Current.CancellationToken);
        var reply = await this.WhileUnreadableAsync("GuildSettingRow", () =>
            this._bot.RunSlashCommandAndWaitAsync("modules", this.Guild.Admin, SlashOption.Subcommand("view")));

        reply.Description.ShouldBe("Could not load the module states. Please try again later.");
        reply.IsEphemeral.ShouldBeTrue();
        this.ShouldNotHaveCrashed();
    }

    /// <summary>
    ///     KI-105: an unported command's gate, with the module states never loaded and the table unreadable, says the
    ///     settings couldn't be loaded. It used to say the module was disabled.
    /// </summary>
    [Fact]
    public async Task AGatedCommand_WhenTheModuleStatesCannotBeRead_SaysSo_NotThatTheModuleIsOff()
    {
        await this.SettingsCache.RemoveAsync(Grimoire.Settings.Helpers.SettingsCache.Document(SettingsDocument.Modules,
            this.GuildId), token: TestContext.Current.CancellationToken);
        var reply = await this.WhileUnreadableAsync("GuildSettingRow", () =>
            this._bot.RunSlashCommandAndWaitAsync("rewards", this.Guild.Admin, SlashOption.Subcommand("view")));

        reply.Description.ShouldBe("Could not load this server's settings. Please try again later.");
        reply.IsEphemeral.ShouldBeTrue();
        this.ShouldNotHaveCrashed();
    }

    /// <summary>
    ///     SET-10: with the module states loaded once and since expired, an outage serves the last good value, so the
    ///     gate passes. The command then fails on the rewards, which were never loaded, which shows the gate let it
    ///     through.
    /// </summary>
    [Fact]
    public async Task AGatedCommand_WithExpiredModuleStatesDuringAnOutage_PassesTheGate_OnTheLastGoodValue()
    {
        await this.SettingsCache.ExpireAsync(Grimoire.Settings.Helpers.SettingsCache.Document(SettingsDocument.Modules,
            this.GuildId), token: TestContext.Current.CancellationToken);
        var reply = await this.WhileUnreadableAsync("GuildSettingRow", () =>
            this._bot.RunSlashCommandAndWaitAsync("rewards", this.Guild.Admin, SlashOption.Subcommand("view")));

        reply.Description.ShouldBe("Could not load the rewards. Please try again later.");
        this.ShouldNotHaveCrashed();
    }

    [Fact]
    public async Task LevelSettingsView_WhenTheSettingsCannotBeRead_SaysSoPrivately()
    {
        var reply = await this.WhileUnreadableAsync("GuildSettingRow", () =>
            this._bot.RunSlashCommandAndWaitAsync("level_settings", this.Guild.Admin, SlashOption.Subcommand("view")));

        reply.Description.ShouldBe("Could not load the leveling settings. Please try again later.");
        reply.IsEphemeral.ShouldBeTrue();
        this.ShouldNotHaveCrashed();
    }

    [Fact]
    public async Task RewardsView_WhenTheRewardsCannotBeRead_SaysSoPrivately()
    {
        var reply = await this.WhileRewardsUnreadableAsync(() =>
            this._bot.RunSlashCommandAndWaitAsync("rewards", this.Guild.Admin, SlashOption.Subcommand("view")));

        reply.Description.ShouldBe("Could not load the rewards. Please try again later.");
        reply.IsEphemeral.ShouldBeTrue();
        this.ShouldNotHaveCrashed();
    }

    [Fact]
    public async Task Level_WhenTheRewardsCannotBeRead_StillShowsTheLevel()
    {
        var reply = await this.WhileRewardsUnreadableAsync(() =>
            this._bot.RunSlashCommandAndWaitAsync("level", this.Guild.User1));

        Field(reply.Embed!, "Level").ShouldBe("1");
        Field(reply.Embed!, "Next Reward").ShouldBe("Unavailable");
        this.ShouldNotHaveCrashed();
    }

    [Fact]
    public async Task UserInfo_WhenTheRewardsCannotBeRead_LeavesOutOnlyTheLevelFields()
    {
        var reply = await this.WhileRewardsUnreadableAsync(() =>
            this._bot.RunSlashCommandAndWaitAsync("user_info", this.Guild.Admin, SlashOption.User("user", this.Guild.User1)));

        FieldNames(reply.Embed!).ShouldBe(["Joined On", "Warns", "Mutes", "Bans"]);
        this.ShouldNotHaveCrashed();
    }

    [Fact]
    public async Task GainingXp_WhenTheRewardsCannotBeRead_KeepsTheXp_AndDoesNotCrash()
    {
        await this.WhileRewardsUnreadableAsync(async () =>
        {
            this._bot.SendMessage(this.Guild.User1, this.Guild.General, "hello");
            // The rewards lookup is the last read, after the XP is saved. Its failure is logged before it returns.
            return await this._bot.Logs.WaitForAsync(logEvent => logEvent.RenderMessage().StartsWith(
                "Settings module operation failed", StringComparison.Ordinal), TimeSpan.FromSeconds(10));
        });
        await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);

        await using var dbContext = database.CreateDbContext();
        (await dbContext.XpHistory.CountAsync(xp => xp.UserId == new UserId(this.Guild.User1.Id), TestContext.Current.CancellationToken))
            .ShouldBe(1);
        this.ShouldNotHaveCrashed();
    }

    /// <summary>A null in place of the failed value surfaces as either, depending on whether LINQ or the code reads it.</summary>
    private void ShouldNotHaveCrashed()
        => this._bot.Logs.Events.Select(logEvent => logEvent.Exception)
            .Where(exception => exception is NullReferenceException or ArgumentNullException)
            .ShouldBeEmpty();

    private static string[] FieldNames(JsonNode embed)
        => [.. (embed["fields"]?.AsArray() ?? []).Select(field => field!["name"]!.GetValue<string>())];

    private static string Field(JsonNode embed, string name)
        => embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)!["value"]!.GetValue<string>();

    private async Task<T> WhileUnreadableAsync<T>(string entityName, Func<Task<T>> action)
    {
        await using var unreadable = await database.MakeSettingsTablesUnreadableAsync(entityName);
        return await action();
    }

    /// <summary>
    ///     Makes only the rewards unreadable. Every guild setting is a document in one table since spec 2.5, so breaking
    ///     the table would break the settings read before them too. A stored rewards document that doesn't parse fails
    ///     the same way an outage does, and leaves the other documents readable.
    /// </summary>
    private async Task<T> WhileRewardsUnreadableAsync<T>(Func<Task<T>> action)
    {
        await using (var settings = database.CreateSettingsDbContext())
        {
            settings.GuildSettings.Add(new Grimoire.Settings.Rows.GuildSettingRow
            {
                GuildId = this.GuildId, Document = SettingsDocument.Rewards, Version = 1,
                Value = """{"Roles": "unreadable"}""", SetBy = new ModeratorId(0), SetAt = DateTimeOffset.UtcNow
            });
            await settings.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await this.SettingsCache.RemoveAsync(Grimoire.Settings.Helpers.SettingsCache.Document(SettingsDocument.Rewards, this.GuildId),
            token: TestContext.Current.CancellationToken);
        return await action();
    }
}
