// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Net;
using System.Text.Json.Nodes;
using DSharpPlus;
using DSharpPlus.Entities;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     The guild sync and invite cases <see cref="GuildSyncAndInviteTests" /> leaves out: startup sync, the bot leaving
///     and rejoining a guild, invite tracking edge cases, and the history written when a member joins. User logs point
///     at each guild's <c>#modlog</c>.
/// </summary>
[Collection(TestCollections.Shared)]
public sealed class GuildSyncGapTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const ulong WithoutManageServer = FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission
                                                                              | FakeGuild.EmbedLinksPermission |
                                                                              FakeGuild.ViewAuditLogPermission;

    private const string CannotSeeInvites = "Unknown (I need Manage Server to see invites)";

    private readonly GrimoireCoreFactory _database = database;
    private GrimoireTestBot _bot = null!;

    private FakeGuild A => this._bot.Guild;
    private FakeGuild B => this._bot.SecondGuild!;
    private DiscordClient Client => this._bot.Services.GetRequiredService<DiscordClient>();
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await this._database.ResetDatabase();

    public async ValueTask DisposeAsync()
    {
        if (this._bot is not null)
            await this._bot.DisposeAsync();
    }

    private async Task StartAsync(Action<FakeGuild>? configureGuild = null, bool secondGuild = false,
        Action<HostApplicationBuilder>? configureHost = null, bool waitForSync = true)
    {
        this._bot = await GrimoireTestBot.StartAsync(this._database, configureGuild, configureHost: configureHost,
            secondGuild: secondGuild);
        await ConfigureUserLogAsync(A);
        if (secondGuild)
            await ConfigureUserLogAsync(B);
        if (waitForSync)
            await WaitForHistoryAsync(secondGuild ? [A, B] : [A]);
    }

    private async Task ConfigureUserLogAsync(FakeGuild guild)
    {
        await this._bot.ConfigureModerationAsync(guild);
        await this._bot.SetModuleAsync(Module.UserLog, true, guild);
        var settings = this._bot.Services.GetRequiredService<SettingsModule>();
        foreach (var logType in new[]
                 {
                     GuildLogType.UserJoined, GuildLogType.UsernameUpdated, GuildLogType.NicknameUpdated,
                     GuildLogType.AvatarUpdated
                 })
            (await settings.SetLogChannelSetting(logType, new GuildId(guild.Id), new ModeratorId(guild.Owner.Id),
                new ChannelId(guild.ModLog.Id))).ShouldBeSetOrUnchanged();
    }

    /// <summary>
    ///     The sync saves history once, after storing the invites, so rows for every member of a guild mean its
    ///     invites are tracked too.
    /// </summary>
    private async Task WaitForHistoryAsync(params FakeGuild[] guilds)
    {
        foreach (var guild in guilds)
            (await GrimoireTestBot.EventuallyAsync(() => NicknameRowsAsync(guild), rows => rows >= guild.Members.Count))
                .ShouldBeGreaterThanOrEqualTo(guild.Members.Count,
                    $"the sync should store history for guild {guild.Id}");
    }

    /// <summary>
    ///     A username, nickname and avatar changed while the bot was off are stored at startup without
    ///     logging. The stored rows stand in for the old profile.
    /// </summary>
    [Fact]
    public async Task GLD03_ProfileChangesWhileTheBotWasOff_AreStoredSilentlyAtStartup()
    {
        await StartAsync();
        await this._bot.DisposeAsync();
        var user = new UserId(A.User1.Id);
        var guild = new GuildId(A.Id);
        await using (var dbContext = this._database.CreateDbContext())
        {
            await dbContext.UsernameHistory.Where(row => row.UserId == user).ExecuteDeleteAsync(Token);
            await dbContext.ServerDisplayNameHistory.Where(row => row.UserId == user).ExecuteDeleteAsync(Token);
            await dbContext.Avatars.Where(row => row.UserId == user).ExecuteDeleteAsync(Token);
            var earlier = DateTimeOffset.UtcNow.AddMinutes(-5);
            dbContext.UsernameHistory.Add(new UsernameHistory
            {
                UserId = user, Username = Username.Create("oldname"), Timestamp = earlier
            });
            dbContext.ServerDisplayNameHistory.Add(new ServerDisplayNameHistory
            {
                UserId = user,
                GuildId = guild,
                DisplayName = DisplayName.FromDiscord("oldnick"),
                Timestamp = earlier
            });
            dbContext.Avatars.Add(new Avatar
            {
                UserId = user,
                GuildId = guild,
                FileName = AvatarFileName.Create("https://cdn.discordapp.com/avatars/old.png"),
                Timestamp = earlier
            });
            await dbContext.SaveChangesAsync(Token);
        }

        await StartAsync(waitForSync: false);

        (await GrimoireTestBot.EventuallyAsync(() => RowCountsOfAsync(A.User1), counts => counts == (2, 2, 2)))
            .ShouldBe((2, 2, 2));
        (await this._bot.SentAfterSettlingAsync(request => this._bot.IsModLogPost(request)
                                                           && request.Json?["embeds"]?[0]?["author"]?["name"]
                                                               ?.ToString()
                                                               .EndsWith("Updated", StringComparison.Ordinal) == true))
            .ShouldBeFalse("the startup sync is silent");
    }

    /// <summary>A member of two guilds whose username isn't stored gets one row at startup.</summary>
    [Fact]
    public async Task GLD04_AMemberOfTwoGuilds_GetsOneUsernameRowAtStartup()
    {
        await StartAsync(secondGuild: true);

        (await RowCountsOfAsync(A.User1)).Usernames.ShouldBe(1);
    }

    /// <summary>
    ///     A guild without Manage Server is synced with no invites, and the other guild is synced fully. The
    ///     bot doesn't ask for invites it can't list.
    /// </summary>
    [Fact]
    public async Task GLD05_AGuildWithoutManageServer_DoesNotStopTheOtherGuildsSync()
    {
        await StartAsync(guild => guild.BotPermissions = WithoutManageServer, true);

        this._bot.Rest.Requests.ShouldContain(request => request.Path == $"guilds/{B.Id}/invites");
        this._bot.Rest.Requests.ShouldNotContain(request => request.Path == $"guilds/{A.Id}/invites");
        Leave(A, A.User1);
        Join(A, A.User1);
        Field(await WaitForJoinLogAsync(A, A.User1), "Invite Used").ShouldBe(CannotSeeInvites);
        Leave(B, B.User1);
        Join(B, B.User1);
        Field(await WaitForJoinLogAsync(B, B.User1), "Invite Used").ShouldBe("Unknown Invite");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     Discord failing one guild's invite list at startup should not stop the other guild's sync.
    ///     It does: nothing is saved and no guild is tracked.
    /// </summary>
    [Fact(Skip =
        "Fails: one failed invite list stops the whole startup sync, so no history is saved and no guild is tracked. KI-89")]
    public async Task GLD07_OneGuildsInviteListFailing_DoesNotStopTheOtherGuildsSync()
    {
        var failing = new GuildId(new FakeGuild(GrimoireTestBot.SecondGuildIdOffset).Id);
        var invite = new FakeInvite("works", new FakeGuild().Moderator, 4);
        await StartAsync(guild => guild.Invites.Add(invite), true,
            builder => builder.Services.AddHttpClient("DSharpPlus.Rest.HttpClient")
                .AddHttpMessageHandler(() => new FailInviteList(failing.Value)),
            false);

        await WaitForHistoryAsync(A);
        this._bot.MemberLeaves(A.User1);
        this._bot.MemberJoinsWithInvite(A.User1, invite);
        Field(await WaitForJoinLogAsync(A, A.User1), "Invite Used")
            .ShouldBe("https://discord.gg/works (5 uses)\n**Created By:** mod");
    }

    /// <summary>
    ///     Re-adding the bot to a guild updates the status, stores the history missing for that guild and
    ///     tracks its invites, so a join there shows the invite used.
    /// </summary>
    [Fact]
    public async Task GLD20_ReaddingTheBot_SyncsTheGuild_AndTracksItsInvites()
    {
        await StartAsync(secondGuild: true);
        await RemoveBotFromBAsync();
        await ForgetHistoryAsync(B);
        var invite = new FakeInvite("readd", B.Admin, 2);
        B.Invites.AddRange([new FakeInvite("other", B.Moderator, 7), invite]);
        var statusesBefore = StatusesSaying("2 servers.");

        this._bot.Gateway.Dispatch("GUILD_CREATE", B.GuildCreatePayload());

        await WaitForHistoryAsync(B);
        (await GrimoireTestBot.EventuallyAsync(() => Task.FromResult(StatusesSaying("2 servers.")),
            count => count > statusesBefore)).ShouldBeGreaterThan(statusesBefore);
        Leave(B, B.User1);
        Join(B, B.User1, invite);
        Field(await WaitForJoinLogAsync(B, B.User1), "Invite Used")
            .ShouldBe("https://discord.gg/readd (3 uses)\n**Created By:** admin");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>After the bot leaves a guild, the status should count one server.</summary>
    [Fact(Skip = "Fails: the \"Watching N servers.\" status isn't updated when the bot leaves a guild. KI-100")]
    public async Task GLD21_TheBotLeavingAGuild_UpdatesTheStatus()
    {
        await StartAsync(secondGuild: true);
        (await GrimoireTestBot.EventuallyAsync(() => Task.FromResult(StatusesSaying("2 servers.")), count => count > 0))
            .ShouldBeGreaterThan(0);

        await RemoveBotFromBAsync();

        (await GrimoireTestBot.EventuallyAsync(() => Task.FromResult(StatusesSaying("1 servers.")), count => count > 0,
            TimeSpan.FromSeconds(3))).ShouldBeGreaterThan(0);
    }

    /// <summary>
    ///     Re-adding the bot without Manage Server raises no error, stores the history, and joins there show
    ///     that it needs Manage Server to see invites.
    /// </summary>
    [Fact]
    public async Task GLD22_ReaddingTheBotWithoutManageServer_SyncsTheGuild_WithNoInvites()
    {
        await StartAsync(secondGuild: true);
        await RemoveBotFromBAsync();
        await ForgetHistoryAsync(B);
        B.BotPermissions = WithoutManageServer;
        var invite = new FakeInvite("unseen", B.Admin, 2);
        B.Invites.Add(invite);
        var inviteRequestsBefore = InviteRequests(B);

        this._bot.Gateway.Dispatch("GUILD_CREATE", B.GuildCreatePayload());

        await WaitForHistoryAsync(B);
        Leave(B, B.User1);
        Join(B, B.User1, invite);
        Field(await WaitForJoinLogAsync(B, B.User1), "Invite Used").ShouldBe(CannotSeeInvites);
        InviteRequests(B).ShouldBe(inviteRequestsBefore);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     A guild synced without Manage Server is tracked with no invites. Once the bot gets Manage
    ///     Server, every listed invite looks new, and the join is blamed on whichever is listed first. Several unused
    ///     invites make the wrong pick likely.
    /// </summary>
    [Fact(Skip = "Fails: a guild tracked with no invites matches the join to whichever invite is listed first. KI-90")]
    public async Task GLD23_AfterGettingManageServer_AJoin_ShowsTheInviteUsed()
    {
        var used = new FakeInvite("used", new FakeGuild().Admin, 1);
        await StartAsync(guild =>
        {
            guild.BotPermissions = WithoutManageServer;
            guild.Invites.AddRange([
                .. Enumerable.Range(1, 20).Select(i => new FakeInvite($"unused{i}", guild.Moderator, i)), used
            ]);
        });
        A.BotPermissions = FakeGuild.AdministratorPermission;
        this._bot.Gateway.Dispatch("GUILD_ROLE_UPDATE",
            new JsonObject { ["guild_id"] = FakeUser.Snowflake(A.Id), ["role"] = A.RoleJsonOf(A.BotRoleId) });
        await GrimoireTestBot.EventuallyAsync(
            () => Task.FromResult(Client.Guilds[A.Id].CurrentMember.Permissions
                .HasPermission(DiscordPermission.ManageGuild)),
            hasIt => hasIt);
        this._bot.MemberLeaves(A.User1);

        this._bot.MemberJoinsWithInvite(A.User1, used);

        Field(await WaitForJoinLogAsync(A, A.User1), "Invite Used")
            .ShouldBe("https://discord.gg/used (2 uses)\n**Created By:** admin");
    }

    /// <summary>
    ///     An invite created while the bot runs is tracked, so a join with it shows it with one use. The other
    ///     new invites stay unused, which only tracking can tell apart.
    /// </summary>
    [Fact]
    public async Task GLD42_AnInviteCreatedWhileRunning_IsTracked_AndShownWhenUsed()
    {
        await StartAsync();
        var fresh = new FakeInvite("fresh", A.Admin);
        FakeInvite[] invites = [.. Enumerable.Range(1, 5).Select(i => new FakeInvite($"decoy{i}", A.Moderator)), fresh];
        foreach (var invite in invites)
        {
            A.Invites.Add(invite);
            this._bot.Gateway.Dispatch("INVITE_CREATE", InviteCreatedJson(invite));
        }

        await this._bot.SettleAsync();
        this._bot.MemberLeaves(A.User1);

        this._bot.MemberJoinsWithInvite(A.User1, fresh);

        Field(await WaitForJoinLogAsync(A, A.User1), "Invite Used")
            .ShouldBe("https://discord.gg/fresh (1 uses)\n**Created By:** admin");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A join that matches no invite, in a guild with a vanity URL, is shown as the vanity invite.</summary>
    [Fact]
    public async Task GLD45_AJoinThroughTheVanityUrl_ShowsVanityInvite()
    {
        await StartAsync(guild =>
        {
            guild.VanityUrlCode = "grimoire";
            guild.Invites.Add(new FakeInvite("normal", guild.Admin, 3));
        });
        this._bot.MemberLeaves(A.User1);

        this._bot.MemberJoins(A.User1);

        Field(await WaitForJoinLogAsync(A, A.User1), "Invite Used").ShouldBe("Vanity Invite");
    }

    /// <summary>
    ///     With View Audit Log, a revoked invite is forgotten, without a warning.
    /// </summary>
    [Fact]
    public async Task GLD47_ARevokedInvite_IsForgotten()
    {
        var revoked = new FakeInvite("revoked", new FakeGuild().Admin, 0, 1);
        await StartAsync(guild => guild.Invites.Add(revoked));

        RevokeInvite(revoked);

        await this._bot.Rest.WaitForRequestAsync(request => request.Path == $"guilds/{A.Id}/audit-logs");
        await this._bot.SettleAsync();
        this._bot.MemberLeaves(A.User1);
        this._bot.MemberJoins(A.User1);
        Field(await WaitForJoinLogAsync(A, A.User1), "Invite Used").ShouldBe("Unknown Invite");
        this._bot.Logs.Events.ShouldNotContain(logEvent => logEvent.MessageTemplate.Text.StartsWith(
            "Was not able to retrieve audit log entry", StringComparison.Ordinal));
    }

    /// <summary>
    ///     Without View Audit Log a revoked invite is kept, as if used up. A join through another
    ///     single-use invite should still name that one, but any of the vanished single-use invites can be blamed.
    ///     Several revoked invites make the wrong pick likely.
    /// </summary>
    [Fact(Skip =
        "Fails: a single-use invite kept after an unconfirmed revoke can be blamed for a join through another. KI-98")]
    public async Task GLD49_WithoutViewAuditLog_AJoinThroughASingleUseInvite_ShowsThatInvite()
    {
        var used = new FakeInvite("used", new FakeGuild().Admin, 0, 1);
        var revoked = Enumerable.Range(1, 5).Select(i => new FakeInvite($"revoked{i}", new FakeGuild().Moderator, 0, 1))
            .ToArray();
        await StartAsync(guild =>
        {
            guild.BotPermissions = FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission
                                                                   | FakeGuild.EmbedLinksPermission |
                                                                   FakeGuild.ManageGuildPermission;
            guild.Invites.AddRange([.. revoked, used]);
        });
        foreach (var invite in revoked)
            RevokeInvite(invite);
        await GrimoireTestBot.EventuallyAsync(
            () => Task.FromResult(
                this._bot.Rest.Requests.Count(request => request.Path == $"guilds/{A.Id}/audit-logs")),
            count => count >= revoked.Length);
        this._bot.MemberLeaves(A.User1);

        this._bot.MemberJoinsWithInvite(A.User1, used);

        Field(await WaitForJoinLogAsync(A, A.User1), "Invite Used")
            .ShouldBe("https://discord.gg/used (1 uses)\n**Created By:** admin");
    }

    /// <summary>
    ///     An expired invite should be forgotten without an audit-log lookup. Discord's <c>INVITE_DELETE</c>
    ///     carries only the code, channel and guild, so the bot never sees an expiry.
    /// </summary>
    [Fact(Skip =
        "Fails: INVITE_DELETE has no expiry, so an expired invite always costs an audit-log lookup and a warning, and is kept. KI-108")]
    public async Task GLD50_AnExpiredInvite_IsForgottenWithoutAnAuditLookup()
    {
        var expiring = new FakeInvite("expiring", new FakeGuild().Admin, 3);
        await StartAsync(guild => guild.Invites.Add(expiring));

        A.Invites.Remove(expiring);
        this._bot.Gateway.Dispatch("INVITE_DELETE", InviteDeletedJson(expiring));

        (await this._bot.SentAfterSettlingAsync(request => request.Path == $"guilds/{A.Id}/audit-logs"))
            .ShouldBeFalse();
        this._bot.Logs.Events.ShouldNotContain(logEvent => logEvent.MessageTemplate.Text.StartsWith(
            "Was not able to retrieve audit log entry", StringComparison.Ordinal));
    }

    /// <summary>
    ///     With the User Log off, a join posts no log, but a rejoin after a username change still
    ///     stores the new username.
    /// </summary>
    [Fact]
    public async Task GLD51_GLD64_WithTheUserLogOff_AJoinIsNotLogged_ButHistoryIsStillAdded()
    {
        await StartAsync();
        await this._bot.SetModuleAsync(Module.UserLog, false);
        Leave(A, A.User1);

        Join(A, A.User1, username: "renamed");

        (await GrimoireTestBot.EventuallyAsync(() => UsernamesOfAsync(A.User1), names => names.Count == 2))
            .ShouldBe(["user1", "renamed"]);
        (await this._bot.SentAfterSettlingAsync(request => this._bot.IsModLogPost(request)
                                                           && request.Json?["embeds"]?[0]?["author"]?["name"]
                                                               ?.ToString() == "User Joined")).ShouldBeFalse();
    }

    /// <summary>A member who changed username while away gets a new row on rejoin, without a username log.</summary>
    [Fact]
    public async Task GLD62_ARejoinAfterAUsernameChange_StoresIt_WithoutAUsernameLog()
    {
        await StartAsync();
        await this._bot.SettleAsync();
        await this._database.AgeUsernamesAsync(TimeSpan.FromMinutes(1));
        Leave(A, A.User1);

        Join(A, A.User1, username: "renamed");

        await WaitForJoinLogAsync(A, A.User1);
        (await GrimoireTestBot.EventuallyAsync(() => UsernamesOfAsync(A.User1), names => names.Count == 2))
            .ShouldBe(["user1", "renamed"]);
        (await this._bot.SentAfterSettlingAsync(request => this._bot.IsModLogPost(request)
                                                           && request.Json?["embeds"]?[0]?["author"]?["name"]
                                                               ?.ToString() == "Username Updated")).ShouldBeFalse();
    }

    /// <summary>
    ///     A member who had a nickname loses it by leaving; the rejoin stores the name they show instead, quietly.
    /// </summary>
    [Fact]
    public async Task GLD63_ARejoinAfterLosingANickname_StoresTheNameShownInstead()
    {
        await StartAsync();
        await using (var seed = this._database.CreateDbContext())
        {
            await seed.ServerDisplayNameHistory.Where(row => row.UserId == new UserId(A.User1.Id))
                .ExecuteDeleteAsync(Token);
            seed.ServerDisplayNameHistory.Add(new ServerDisplayNameHistory
            {
                UserId = new UserId(A.User1.Id),
                GuildId = new GuildId(A.Id),
                DisplayName = DisplayName.FromDiscord("One"),
                Timestamp = DateTimeOffset.UtcNow.AddMinutes(-1)
            });
            await seed.SaveChangesAsync(Token);
        }

        Leave(A, A.User1);
        Join(A, A.User1);

        var newest = await GrimoireTestBot.EventuallyAsync(NewestNicknameOfUser1Async,
            row => row?.DisplayName?.Value == A.User1.Username, TimeSpan.FromSeconds(5));
        newest.ShouldNotBeNull();
        (await this._bot.SentAfterSettlingAsync(request => this._bot.IsModLogPost(request)
                                                           && request.Json?["embeds"]?[0]?["author"]?["name"]
                                                               ?.ToString() == "Display Name Updated")).ShouldBeFalse();
    }

    /// <summary>
    ///     An avatar stored at another size is the same avatar: the startup sync stores no new row, and a later role
    ///     change logs no avatar update.
    /// </summary>
    [Fact]
    public async Task KI118_AnAvatarStoredAtAnotherSize_IsNotAChange()
    {
        var user = new FakeGuild().User1;
        await using (var seed = this._database.CreateDbContext())
        {
            seed.Avatars.Add(new Avatar
            {
                UserId = new UserId(user.Id),
                GuildId = new GuildId(new FakeGuild().Id),
                FileName = AvatarFileName.Create(
                    $"https://cdn.discordapp.com/embed/avatars/{(user.Id >> 22) % 6}.png?size=128"),
                Timestamp = DateTimeOffset.UtcNow.AddDays(-1)
            });
            await seed.SaveChangesAsync(Token);
        }

        await StartAsync();
        this._bot.SetRolesByHand(A.User1, A.KickerRoleId);

        (await this._bot.SentAfterSettlingAsync(request => this._bot.IsModLogPost(request)
                                                           && request.Json?["embeds"]?[0]?["author"]?["name"]
                                                               ?.ToString() == "Avatar Updated")).ShouldBeFalse();
        (await RowCountsOfAsync(A.User1)).Avatars.ShouldBe(1);
    }

    private async Task RemoveBotFromBAsync()
    {
        this._bot.BotLeavesGuild(B);
        (await GrimoireTestBot.EventuallyAsync(() => Task.FromResult(Client.Guilds.ContainsKey(B.Id)),
                inGuild => !inGuild))
            .ShouldBeFalse("the bot should have left the guild");
    }

    private int StatusesSaying(string text)
        => this._bot.Gateway.SentByBot.Count(sent => sent["op"]?.GetValue<int>() == 3
                                                     && sent.ToJsonString().Contains(text, StringComparison.Ordinal));

    private int InviteRequests(FakeGuild guild)
        => this._bot.Rest.Requests.Count(request => request.Path == $"guilds/{guild.Id}/invites");

    private void RevokeInvite(FakeInvite invite)
    {
        A.Invites.Remove(invite);
        this._bot.Rest.AddInviteDeleteAuditLogEntry(A.Admin, invite.Code);
        this._bot.Gateway.Dispatch("INVITE_DELETE", InviteDeletedJson(invite));
    }

    private JsonObject InviteDeletedJson(FakeInvite invite) => new()
    {
        ["channel_id"] = FakeUser.Snowflake(A.General.Id),
        ["guild_id"] = FakeUser.Snowflake(A.Id),
        ["code"] = invite.Code
    };

    private JsonObject InviteCreatedJson(FakeInvite invite) => new()
    {
        ["channel_id"] = FakeUser.Snowflake(A.General.Id),
        ["guild_id"] = FakeUser.Snowflake(A.Id),
        ["code"] = invite.Code,
        ["created_at"] = DateTimeOffset.UtcNow.ToString("O"),
        ["inviter"] = invite.Inviter?.ToJson(),
        ["max_age"] = 0,
        ["max_uses"] = invite.MaxUses,
        ["temporary"] = false,
        ["uses"] = invite.Uses
    };

    /// <summary>A member leaves any guild, and the gateway tells the bot.</summary>
    private void Leave(FakeGuild guild, FakeUser user)
    {
        guild.Depart(user);
        this._bot.Gateway.Dispatch("GUILD_MEMBER_REMOVE",
            new JsonObject { ["guild_id"] = FakeUser.Snowflake(guild.Id), ["user"] = user.ToJson() });
    }

    /// <summary>A member joins any guild, optionally with an invite and under a new username.</summary>
    private void Join(FakeGuild guild, FakeUser user, FakeInvite? invite = null, string? username = null)
    {
        if (invite is not null)
        {
            invite.Uses++;
            if (invite.MaxUses > 0 && invite.Uses >= invite.MaxUses)
                guild.Invites.Remove(invite);
        }

        guild.Return(user);
        var member = FakeGuild.MemberJson(guild.GetMember(user));
        member["guild_id"] = FakeUser.Snowflake(guild.Id);
        member["joined_at"] = DateTimeOffset.UtcNow.ToString("O");
        if (username is not null)
        {
            member["user"]!["username"] = username;
            member["user"]!["global_name"] = username;
        }

        this._bot.Gateway.Dispatch("GUILD_MEMBER_ADD", member);
    }

    private async Task<JsonNode> WaitForJoinLogAsync(FakeGuild guild, FakeUser user)
        => (await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Post
                                                                && request.Path ==
                                                                $"channels/{guild.ModLog.Id}/messages"
                                                                && request.Json?["embeds"]?[0] is { } embed
                                                                && embed["author"]?["name"]?.GetValue<string>() ==
                                                                "User Joined"
                                                                && FieldOrNull(embed, "Name") == user.Mention))
            .Json!["embeds"]![0]!;

    private async Task ForgetHistoryAsync(FakeGuild guild)
    {
        await using var dbContext = this._database.CreateDbContext();
        await dbContext.ServerDisplayNameHistory.Where(row => row.GuildId == new GuildId(guild.Id))
            .ExecuteDeleteAsync(Token);
        await dbContext.Avatars.Where(row => row.GuildId == new GuildId(guild.Id)).ExecuteDeleteAsync(Token);
    }

    private async Task<int> NicknameRowsAsync(FakeGuild guild)
    {
        await using var dbContext = this._database.CreateDbContext();
        return await dbContext.ServerDisplayNameHistory.CountAsync(row => row.GuildId == new GuildId(guild.Id), Token);
    }

    private async Task<ServerDisplayNameHistory?> NewestNicknameOfUser1Async()
    {
        await using var dbContext = this._database.CreateDbContext();
        return await dbContext.ServerDisplayNameHistory.AsNoTracking()
            .Where(row => row.UserId == new UserId(A.User1.Id) && row.GuildId == new GuildId(A.Id))
            .OrderByDescending(row => row.Timestamp).FirstOrDefaultAsync(Token);
    }

    private async Task<List<string>> UsernamesOfAsync(FakeUser user)
    {
        await using var dbContext = this._database.CreateDbContext();
        return
        [
            .. (await dbContext.UsernameHistory.AsNoTracking().Where(row => row.UserId == new UserId(user.Id))
                .OrderBy(row => row.Timestamp).ToListAsync(Token))
            .Select(row => row.Username.Value)
        ];
    }

    private async Task<(int Usernames, int Nicknames, int Avatars)> RowCountsOfAsync(FakeUser user)
    {
        await using var dbContext = this._database.CreateDbContext();
        var userId = new UserId(user.Id);
        return (await dbContext.UsernameHistory.CountAsync(row => row.UserId == userId, Token),
            await dbContext.ServerDisplayNameHistory.CountAsync(row => row.UserId == userId, Token),
            await dbContext.Avatars.CountAsync(row => row.UserId == userId, Token));
    }

    private static string Field(JsonNode embed, string name)
        => FieldOrNull(embed, name) ??
           throw new ShouldAssertException($"The embed has no \"{name}\" field: {embed.ToJsonString()}");

    private static string? FieldOrNull(JsonNode embed, string name)
        => embed["fields"]?.AsArray().FirstOrDefault(field => field!["name"]!.GetValue<string>() == name)?["value"]
            ?.GetValue<string>();

    /// <summary>Fails <c>GET guilds/{id}/invites</c> for one guild, before the fake REST is reached.</summary>
    private sealed class FailInviteList(ulong guildId) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
            => request.Method == HttpMethod.Get
               && request.RequestUri!.AbsolutePath.EndsWith($"/guilds/{guildId}/invites", StringComparison.Ordinal)
                ? Task.FromResult(FakeDiscordRest.Error(HttpStatusCode.Forbidden, 50013, "Missing Permissions"))
                : base.SendAsync(request, cancellationToken);
    }
}
