// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.Features.Leveling;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Functional.Runtime;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.IntegrationTests.Leveling;
using Grimoire.IntegrationTests.Moderation;
using ModuleArgument = Grimoire.Features.Shared.Modules.ModuleChoice;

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
    private GuildId GuildId => new(this.Guild.Id);
    private ModeratorId Owner => new(this.Guild.Owner.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        await this.StartAsync();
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
        await this.StartAsync();
    }

    /// <summary>Module states set through /Modules Set are the same after a restart.</summary>
    [Fact]
    public async Task ModuleStates_SurviveARestart()
    {
        await this.SetModuleAsync(ModuleArgument.Leveling, true);
        await this.SetModuleAsync(ModuleArgument.Commands, true);
        await this.SetModuleAsync(ModuleArgument.Moderation, false);
        var before = (await this.ModulesViewAsync()).Description;

        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database);

        (await this.ModulesViewAsync()).Description.ShouldBe(before);
        before.ShouldBe(ModuleWording.View(ModuleArgument.Leveling, ModuleArgument.Commands));
    }

    /// <summary>A thread lock is read from the database after a restart, so a new post is still deleted.</summary>
    [Fact]
    public async Task ThreadLock_SurvivesARestart()
    {
        await this._bot.LockThreadAsync(this.Guild.PublicThread, TimeSpan.FromMinutes(30));

        await this.RestartAsync();
        var messageId = this._bot.SendMessage(
            this.Guild.User1,
            this.Guild.PublicThread,
            "still locked?"
        );

        await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Delete
            && request.Path == $"channels/{this.Guild.PublicThread.Id}/messages/{messageId}"
        );
    }

    /// <summary>A member muted before a restart who leaves and rejoins after it gets the mute role back.</summary>
    [Fact]
    public async Task Mute_SurvivesARestart_AndIsGivenBackOnRejoin()
    {
        var muteRoleId = this._bot.Rest.CreateRole("Muted");
        await this._bot.SetMuteRoleAsync(muteRoleId);
        await database.Rows.SeedActiveMuteAsync(
            this.GuildId,
            new UserId(this.Guild.User1.Id),
            new ModeratorId(this.Guild.Moderator.Id),
            DateTimeOffset.UtcNow.AddMinutes(-1),
            31,
            new RoleId(muteRoleId)
        );

        await this.RestartAsync();
        this._bot.Rest.CreateRole("Muted").ShouldBe(muteRoleId);
        await this._bot.SettleAsync();
        this._bot.MemberLeaves(this.Guild.User1);
        await this._bot.SettleAsync();
        this._bot.MemberJoins(this.Guild.User1);

        var grant = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Put
            && request.Path
                == $"guilds/{this.Guild.Id}/members/{this.Guild.User1.Id}/roles/{muteRoleId}"
        );
        grant.AuditLogReason.ShouldBeOneOf(
            "Rejoined while muted",
            MuteRestore<GrimoireRuntime>.AuditReason
        );
    }

    /// <summary>The XP timeout is read from <c>XpHistory</c>, so a restart doesn't hand out XP early.</summary>
    [Fact]
    public async Task XpTimeout_SurvivesARestart()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "first");
        (await this.WaitForEarnedCountAsync(this.Guild.User1, count => count > 0)).ShouldBe(1);

        await this.RestartAsync();
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "second");

        (
            await this._bot.AfterSettlingAsync(() => this.EarnedCountAsync(this.Guild.User1))
        ).ShouldBe(1);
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
        await this._bot.SetMuteRoleAsync(muteRoleId);
        await this.SpamAsync();
        Field(await this.WaitForSpamMuteAsync(), "Length").ShouldBe("1 Minute");
        await this._bot.SettleAsync();
        await this._bot.EndMuteAsync(this.GuildId, new UserId(this.Guild.User1.Id), this.Owner);

        await this.RestartAsync();
        this._bot.Rest.CreateRole("Muted").ShouldBe(muteRoleId);
        await this.SpamAsync();

        Field(await this.WaitForSpamMuteAsync(), "Length").ShouldBe("2 Minutes");
    }

    /// <summary>A learned custom command answers both its text trigger and /Command after a restart.</summary>
    [Fact]
    public async Task CustomCommand_SurvivesARestart()
    {
        await this._bot.SetModuleAsync(Module.Commands, true);
        await this._bot.LearnCommandAsync("hello", "Hello there!");

        await this.RestartAsync();
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "!hello");
        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "command",
            this.Guild.User1,
            SlashOption.String("command_name", "hello")
        );

        reply.Message["content"]!.GetValue<string>().ShouldBe("Hello there!");
        var post = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post
            && request.Path == $"channels/{this.Guild.General.Id}/messages"
        );
        post.Json!["content"]!.GetValue<string>().ShouldBe("Hello there!");
    }

    private Task<FakeReply> SetModuleAsync(ModuleArgument module, bool enable) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "modules",
            this.Guild.Admin,
            SlashOption.Subcommand(
                "set",
                SlashOption.Enum("module", module),
                SlashOption.Boolean("enable", enable)
            )
        );

    private Task<FakeReply> ModulesViewAsync() =>
        this._bot.RunSlashCommandAndWaitAsync(
            "modules",
            this.Guild.Admin,
            SlashOption.Subcommand("view")
        );

    private Task<int> WaitForEarnedCountAsync(FakeUser user, Func<int, bool> isDone) =>
        GrimoireTestBot.EventuallyAsync(() => this.EarnedCountAsync(user), isDone);

    private async Task<int> EarnedCountAsync(FakeUser user) =>
        (
            await database.Rows.EntriesAsync(this.GuildId, new UserId(user.Id), XpSql.Types.Earned)
        ).Count;

    private async Task SpamAsync()
    {
        for (var i = 0; i < 6; i++)
        {
            this._bot.SendMessage(this.Guild.User1, this.Guild.General, "buy cheap gold now");
            await Task.Delay(TimeSpan.FromMilliseconds(30), Token);
        }
    }

    private Task<JsonNode> WaitForSpamMuteAsync() =>
        this._bot.WaitForModLogEmbedAsync(embed =>
            embed["author"]?["name"]?.GetValue<string>() == "Mute" && embed["fields"] is not null
        );

    private static string Field(JsonNode embed, string name) =>
        embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)![
            "value"
        ]!.GetValue<string>();
}
