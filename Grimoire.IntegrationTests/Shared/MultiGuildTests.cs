// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Sins;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     Multi-guild isolation. The bot is in two guilds, A and B, that share their users
///     but have their own channels, roles and settings. Nothing done in one should show or act in the other.
/// </summary>
[Collection(TestCollections.Shared)]
public sealed class MultiGuildTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild A => this._bot.Guild;
    private FakeGuild B => this._bot.SecondGuild!;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database, secondGuild: true);
        await this._bot.ConfigureModerationAsync();
        await this._bot.ConfigureModerationAsync(B);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    [Fact]
    public async Task BothGuildsMembers_AreSyncedAtStartup()
    {
        var guilds = await GrimoireTestBot.EventuallyAsync(async () =>
        {
            await using var dbContext = database.CreateDbContext();
            return await dbContext.ServerDisplayNameHistory.Where(row => row.UserId == new UserId(A.User1.Id))
                .Select(row => row.GuildId).ToListAsync(Token);
        }, rows => rows.Count >= 2);

        guilds.ShouldBe([new GuildId(A.Id), new GuildId(B.Id)], true);
    }

    /// <summary>A module turned on in A stays off in B.</summary>
    [Fact]
    public async Task ModuleSettings_AreSeparate()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);

        (await this._bot.RunSlashCommandAndWaitAsync(B.General, "level", B.User1)).Description
            .ShouldBe("This module is disabled in this server.");
        (await this._bot.RunSlashCommandAndWaitAsync(A.General, "level", A.User1)).Embed!["title"].ShouldNotBeNull();
    }

    /// <summary>Banning in B bans only in B, records the sin in B, and logs to B's mod log.</summary>
    [Fact]
    public async Task ABanInB_OnlyAffectsB()
    {
        await this._bot.RunSlashCommandAndWaitAsync(B.General, "ban", B.Moderator,
            SlashOption.User("user", B.User1), SlashOption.String("reason", "spam"));

        await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Put && request.Path == $"guilds/{B.Id}/bans/{B.User1.Id}");
        this._bot.Rest.Requests.ShouldNotContain(request =>
            request.Path.StartsWith($"guilds/{A.Id}/bans", StringComparison.Ordinal));
        await using (var dbContext = database.CreateDbContext())
            (await dbContext.Sins.Select(sin => sin.GuildId).ToListAsync(Token)).ShouldBe([new GuildId(B.Id)]);
        await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post && request.Path == $"channels/{B.ModLog.Id}/messages");
        (await this._bot.SentAfterSettlingAsync(this._bot.IsModLogPost)).ShouldBeFalse("A's mod log stays quiet");
    }

    /// <summary>Muting in B uses B's mute role and records the mute in B.</summary>
    [Fact]
    public async Task AMuteInB_OnlyAffectsB()
    {
        (await Settings.SetMuteRole(new GuildId(B.Id), new ModeratorId(B.Owner.Id), new RoleId(B.KickerRoleId),
            TestContext.Current.CancellationToken)).ShouldBeSaved();

        await this._bot.RunSlashCommandAndWaitAsync(B.General, "mute", B.Moderator, SlashOption.User("user", B.User1),
            SlashOption.String("duration", "1h"));

        await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Put
                                                            && request.Path ==
                                                            $"guilds/{B.Id}/members/{B.User1.Id}/roles/{B.KickerRoleId}");
        B.GetMember(B.User1).RoleIds.ShouldContain(B.KickerRoleId);
        A.GetMember(A.User1).RoleIds.ShouldBeEmpty();
        (await this._bot.MuteInForceAsync(new GuildId(B.Id), new UserId(B.User1.Id))).IsSome.ShouldBeTrue();
        (await this._bot.MuteInForceAsync(new GuildId(A.Id), new UserId(A.User1.Id))).IsNone.ShouldBeTrue();
    }

    /// <summary>Sins from A don't show in B's sin log.</summary>
    [Fact]
    public async Task SinsFromA_DoNotShowInB()
    {
        await this._bot.RunSlashCommandAndWaitAsync(A.General, "warn", A.Moderator,
            SlashOption.User("user", A.User1), SlashOption.String("reason", "rude in A"));

        var inB = await this._bot.RunSlashCommandAndWaitAsync(B.General, "sin_log", B.Moderator,
            SlashOption.Enum("type", SinQueryType.All), SlashOption.User("user", B.User1));

        (inB.Description ?? string.Empty).ShouldNotContain("rude in A");
        var inA = await this._bot.RunSlashCommandAndWaitAsync(A.General, "sin_log", A.Moderator,
            SlashOption.Enum("type", SinQueryType.All), SlashOption.User("user", A.User1));
        inA.Description.ShouldNotBeNull().ShouldContain("rude in A");
    }

    /// <summary>XP earned in A doesn't count in B.</summary>
    [Fact]
    public async Task XpFromA_DoesNotCountInB()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        await this._bot.SetModuleAsync(Module.Leveling, true, B);
        this._bot.SendMessage(A.User1, A.General, "hello");
        (await GrimoireTestBot.EventuallyAsync(async () =>
        {
            await using var dbContext = database.CreateDbContext();
            return await dbContext.XpHistory.CountAsync(Token);
        }, count => count == 1)).ShouldBe(1);

        var inB = (await this._bot.RunSlashCommandAndWaitAsync(B.General, "level", B.User1)).Embed!;

        inB["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == "XP")!["value"]!
            .GetValue<string>().ShouldBe("0");
    }

    /// <summary>A custom command learned in A can't be triggered in B, and B can have its own of the same name.</summary>
    [Fact]
    public async Task CustomCommands_AreSeparate()
    {
        await this._bot.SetModuleAsync(Module.Commands, true);
        await this._bot.SetModuleAsync(Module.Commands, true, B);
        await this._bot.RunSlashCommandAndWaitAsync(A.General, "commands", A.Admin,
            SlashOption.Subcommand("learn", SlashOption.String("name", "hello"),
                SlashOption.String("content", "from A")));

        this._bot.SendMessage(B.User1, B.General, "!hello");
        (await this._bot.SentAfterSettlingAsync(request => request.Method == HttpMethod.Post
                                                           && request.Path == $"channels/{B.General.Id}/messages"))
            .ShouldBeFalse();

        await this._bot.RunSlashCommandAndWaitAsync(B.General, "commands", B.Admin,
            SlashOption.Subcommand("learn", SlashOption.String("name", "hello"),
                SlashOption.String("content", "from B")));
        this._bot.SendMessage(B.User1, B.General, "!hello");

        (await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Post
                                                             && request.Path == $"channels/{B.General.Id}/messages"))
            .Json!["content"]!.GetValue<string>().ShouldBe("from B");
        (await GrimoireTestBot.EventuallyAsync(async () =>
        {
            await using var dbContext = database.CreateDbContext();
            return await dbContext.CustomCommandUsages.CountAsync(TestContext.Current.CancellationToken);
        }, count => count == 1)).ShouldBe(1);
    }

    /// <summary>With a mute role only in A, a mute in B says B has none.</summary>
    [Fact]
    public async Task AMuteInB_DoesNotUseAsMuteRole()
    {
        (await Settings.SetMuteRole(new GuildId(A.Id), new ModeratorId(A.Owner.Id), new RoleId(A.KickerRoleId),
            TestContext.Current.CancellationToken)).ShouldBeSaved();

        (await this._bot.RunSlashCommandAndWaitAsync(B.General, "mute", B.Moderator, SlashOption.User("user", B.User1),
                SlashOption.String("duration", "1h")))
            .Description.ShouldBe("The mute role is not configured. Please configure it before using this command.");
    }

    /// <summary>B's /Mutes View shows B's own setting, not A's.</summary>
    [Fact]
    public async Task MutesViewInB_ShowsBsOwnSetting()
    {
        (await Settings.SetMuteRole(new GuildId(A.Id), new ModeratorId(A.Owner.Id), new RoleId(A.KickerRoleId),
            TestContext.Current.CancellationToken)).ShouldBeSaved();

        var reply = await this._bot.RunSlashCommandAndWaitAsync(B.General, "mutes", B.Admin,
            SlashOption.Subcommand("view"));

        reply.Embed!["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == "Mute Role")!["value"]!
            .GetValue<string>().ShouldBe("None");
    }

    /// <summary>Locking A's #general leaves B's #general alone.</summary>
    [Fact]
    public async Task ALockInA_LeavesBAlone()
    {
        await this._bot.RunSlashCommandAndWaitAsync(A.General, "lock", A.Moderator,
            SlashOption.String("duration", "1h"));

        await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Put
                                                            && request.Path.StartsWith(
                                                                $"channels/{A.General.Id}/permissions/",
                                                                StringComparison.Ordinal));
        (await this._bot.SentAfterSettlingAsync(request =>
                request.Path.StartsWith($"channels/{B.General.Id}/permissions/", StringComparison.Ordinal)))
            .ShouldBeFalse();
        await using var settingsContext = database.CreateSettingsDbContext();
        (await settingsContext.ChannelLocks.Select(lockRow => lockRow.GuildId).ToListAsync(Token)).ShouldBe([
            new GuildId(A.Id)
        ]);
    }
}
