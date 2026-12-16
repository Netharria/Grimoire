// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Functional.Runtime;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.DependencyInjection;
using ModuleArgument = Grimoire.Features.Shared.Commands.ModuleCommands.ModuleArguments;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     Restart persistence. Each test sets something up, stops
///     the bot and starts a new one on the same database. The fake guild is rebuilt on restart, so roles a test made
///     are made again; role ids come from a fixed counter and so match.
/// </summary>
[Collection(TestCollections.SharedSettings)]
public sealed class RestartPersistenceTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(Guild.Id);
    private ModeratorId Owner => new(Guild.Owner.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        await StartAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    private async Task StartAsync()
    {
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    private async Task RestartAsync()
    {
        await this._bot.DisposeAsync();
        await StartAsync();
    }

    /// <summary>Module states set through /Modules Set are the same after a restart.</summary>
    [Fact]
    public async Task ModuleStates_SurviveARestart()
    {
        await SetModuleAsync(ModuleArgument.Leveling, true);
        await SetModuleAsync(ModuleArgument.Commands, true);
        await SetModuleAsync(ModuleArgument.Moderation, false);
        var before = (await ModulesViewAsync()).Description;

        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database);

        (await ModulesViewAsync()).Description.ShouldBe(before);
        before.ShouldBe("**Leveling Enabled:** True\n**User Log Enabled:** False\n**Message Log Enabled:** False\n" +
                        "**Moderation Enabled:** False\n**Commands Enabled:** True\n**Anti Spam Enabled:** False\n");
    }

    /// <summary>A thread lock is read from the database after a restart, so a new post is still deleted.</summary>
    [Fact]
    public async Task ThreadLock_SurvivesARestart()
    {
        await this._bot.LockThreadAsync(Guild.PublicThread, TimeSpan.FromMinutes(30));

        await RestartAsync();
        var messageId = this._bot.SendMessage(Guild.User1, Guild.PublicThread, "still locked?");

        await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Delete
                                                            && request.Path ==
                                                            $"channels/{Guild.PublicThread.Id}/messages/{messageId}");
    }

    /// <summary>A member muted before a restart who leaves and rejoins after it gets the mute role back.</summary>
    [Fact]
    public async Task Mute_SurvivesARestart_AndIsGivenBackOnRejoin()
    {
        var muteRoleId = this._bot.Rest.CreateRole("Muted");
        (await Settings.SetMuteRole(GuildId, Owner, new RoleId(muteRoleId), TestContext.Current.CancellationToken))
            .ShouldBeSaved();
        var now = DateTimeOffset.UtcNow;
        await using (var settingsContext = database.CreateSettingsDbContext())
        {
            settingsContext.Mutes.Add(SettingsRows.Mute(new UserId(Guild.User1.Id), GuildId,
                new ModeratorId(Guild.Moderator.Id), new SinId(1), now.AddMinutes(-1), now.AddMinutes(30),
                new RoleId(muteRoleId)));
            await settingsContext.SaveChangesAsync(Token);
        }

        await RestartAsync();
        this._bot.Rest.CreateRole("Muted").ShouldBe(muteRoleId);
        await this._bot.SettleAsync();
        this._bot.MemberLeaves(Guild.User1);
        await this._bot.SettleAsync();
        this._bot.MemberJoins(Guild.User1);

        var grant = await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Put
                                                                        && request.Path ==
                                                                        $"guilds/{Guild.Id}/members/{Guild.User1.Id}/roles/{muteRoleId}");
        grant.AuditLogReason.ShouldBeOneOf("Rejoined while muted",
            MuteRestore<GrimoireRuntime>.AuditReason);
    }

    /// <summary>The XP timeout is read from <c>XpHistory</c>, so a restart doesn't hand out XP early.</summary>
    [Fact]
    public async Task XpTimeout_SurvivesARestart()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        this._bot.SendMessage(Guild.User1, Guild.General, "first");
        (await WaitForEarnedCountAsync(Guild.User1, count => count > 0)).ShouldBe(1);

        await RestartAsync();
        this._bot.SendMessage(Guild.User1, Guild.General, "second");

        (await this._bot.AfterSettlingAsync(() => EarnedCountAsync(Guild.User1))).ShouldBe(1);
    }

    /// <summary>
    ///     Spam points live in memory and start from zero after a restart, but the mute length counts the day's
    ///     mute sins in the database, so the second spam mute is 2 minutes, not 1.
    /// </summary>
    [Fact]
    public async Task SpamMuteLength_CountsMutesFromBeforeARestart()
    {
        await this._bot.SetModuleAsync(Module.AntiSpam, true);
        var muteRoleId = this._bot.Rest.CreateRole("Muted");
        (await Settings.SetMuteRole(GuildId, Owner, new RoleId(muteRoleId), TestContext.Current.CancellationToken))
            .ShouldBeSaved();
        await SpamAsync();
        Field(await WaitForSpamMuteAsync(), "Length").ShouldBe("1 Minute");
        await this._bot.SettleAsync();
        await this._bot.EndMuteAsync(GuildId, new UserId(Guild.User1.Id), Owner);

        await RestartAsync();
        this._bot.Rest.CreateRole("Muted").ShouldBe(muteRoleId);
        await SpamAsync();

        Field(await WaitForSpamMuteAsync(), "Length").ShouldBe("2 Minutes");
    }

    /// <summary>A learned custom command answers both its text trigger and /Command after a restart.</summary>
    [Fact]
    public async Task CustomCommand_SurvivesARestart()
    {
        await this._bot.SetModuleAsync(Module.Commands, true);
        await this._bot.RunSlashCommandAndWaitAsync("commands", Guild.Admin, SlashOption.Subcommand("learn",
            SlashOption.String("name", "hello"), SlashOption.String("content", "Hello there!")));

        await RestartAsync();
        this._bot.SendMessage(Guild.User1, Guild.General, "!hello");
        var reply = await this._bot.RunSlashCommandAndWaitAsync("command", Guild.User1,
            SlashOption.String("command_name", "hello"));

        reply.Message["content"]!.GetValue<string>().ShouldBe("Hello there!");
        var post = await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Post
                                                                       && request.Path ==
                                                                       $"channels/{Guild.General.Id}/messages");
        post.Json!["content"]!.GetValue<string>().ShouldBe("Hello there!");
    }

    private Task<FakeReply> SetModuleAsync(ModuleArgument module, bool enable)
        => this._bot.RunSlashCommandAndWaitAsync("modules", Guild.Admin,
            SlashOption.Subcommand("set", SlashOption.Enum("module", module), SlashOption.Boolean("enable", enable)));

    private Task<FakeReply> ModulesViewAsync()
        => this._bot.RunSlashCommandAndWaitAsync("modules", Guild.Admin, SlashOption.Subcommand("view"));

    private Task<int> WaitForEarnedCountAsync(FakeUser user, Func<int, bool> isDone)
        => GrimoireTestBot.EventuallyAsync(() => EarnedCountAsync(user), isDone);

    private async Task<int> EarnedCountAsync(FakeUser user)
    {
        await using var dbContext = database.CreateDbContext();
        return await dbContext.XpHistory.OfType<EarnedXp>().CountAsync(xp => xp.UserId == new UserId(user.Id), Token);
    }

    private async Task SpamAsync()
    {
        for (var i = 0; i < 6; i++)
        {
            this._bot.SendMessage(Guild.User1, Guild.General, "buy cheap gold now");
            await Task.Delay(TimeSpan.FromMilliseconds(30), Token);
        }
    }

    private Task<JsonNode> WaitForSpamMuteAsync()
        => this._bot.WaitForModLogEmbedAsync(embed => embed["author"]?["name"]?.GetValue<string>() == "Mute"
                                                      && embed["fields"] is not null);

    private static string Field(JsonNode embed, string name)
        => embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)!["value"]!
            .GetValue<string>();
}
