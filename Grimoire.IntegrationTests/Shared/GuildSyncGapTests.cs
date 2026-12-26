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
using Grimoire.IntegrationTests.Logging;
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
    private const ulong WithoutManageServer =
        FakeGuild.ViewChannelPermission
        | FakeGuild.SendMessagesPermission
        | FakeGuild.EmbedLinksPermission
        | FakeGuild.ViewAuditLogPermission;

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

    private async Task StartAsync(
        Action<FakeGuild>? configureGuild = null,
        bool secondGuild = false,
        Action<HostApplicationBuilder>? configureHost = null,
        bool waitForSync = true
    )
    {
        this._bot = await GrimoireTestBot.StartAsync(
            this._database,
            configureGuild,
            configureHost: configureHost,
            secondGuild: secondGuild
        );
        await this.ConfigureUserLogAsync(this.A);
        if (secondGuild)
            await this.ConfigureUserLogAsync(this.B);
        if (waitForSync)
            await this.WaitForHistoryAsync(secondGuild ? [this.A, this.B] : [this.A]);
    }

    private async Task ConfigureUserLogAsync(FakeGuild guild)
    {
        await this._bot.ConfigureModerationAsync(guild);
        await this._bot.SetModuleAsync(Module.UserLog, true, guild);
        foreach (
            var logType in new[]
            {
                GuildLogType.UserJoined,
                GuildLogType.UsernameUpdated,
                GuildLogType.NicknameUpdated,
                GuildLogType.AvatarUpdated,
            }
        )
            await this._bot.SetLogChannelAsync(logType, guild.ModLog, guild);
    }

    /// <summary>
    ///     Waits until every member of each guild has history, then until the bot is idle, each guild's invite listing
    ///     included.
    /// </summary>
    private async Task WaitForHistoryAsync(params FakeGuild[] guilds)
    {
        foreach (var guild in guilds)
            (
                await GrimoireTestBot.EventuallyAsync(
                    () => this.NicknameRowsAsync(guild),
                    rows => rows >= guild.Members.Count
                )
            ).ShouldBeGreaterThanOrEqualTo(
                guild.Members.Count,
                $"the sync should store history for guild {guild.Id}"
            );
        await this._bot.SettleAsync();
    }

    /// <summary>
    ///     A username, nickname and avatar changed while the bot was off are stored at startup without
    ///     logging. The stored rows stand in for the old profile.
    /// </summary>
    [Fact]
    public async Task GLD03_ProfileChangesWhileTheBotWasOff_AreStoredSilentlyAtStartup()
    {
        await this.StartAsync();
        await this._bot.DisposeAsync();
        var user = new UserId(this.A.User1.Id);
        var guild = new GuildId(this.A.Id);
        await this._database.Rows.Execute(LoggingRows.ForgetHistory(user));
        await this._database.Rows.Execute(LoggingRows.ForgetDisplayNames(user));
        await this._database.Rows.RecordProfileAsync(
            guild,
            user,
            "oldname",
            "oldnick",
            "https://cdn.discordapp.com/avatars/old.png",
            DateTimeOffset.UtcNow.AddMinutes(-5)
        );

        await this.StartAsync(waitForSync: false);

        (
            await GrimoireTestBot.EventuallyAsync(
                () => this.RowCountsOfAsync(this.A.User1),
                counts => counts == (2, 2, 2)
            )
        ).ShouldBe((2, 2, 2));
        (
            await this._bot.SentAfterSettlingAsync(request =>
                this._bot.IsModLogPost(request)
                && request
                    .Json?["embeds"]?[0]?["author"]?["name"]?.ToString()
                    .EndsWith("Updated", StringComparison.Ordinal) == true
            )
        ).ShouldBeFalse("the startup sync is silent");
    }

    /// <summary>A member of two guilds whose username isn't stored gets one row at startup.</summary>
    [Fact]
    public async Task GLD04_AMemberOfTwoGuilds_GetsOneUsernameRowAtStartup()
    {
        await this.StartAsync(secondGuild: true);

        (await this.RowCountsOfAsync(this.A.User1)).Usernames.ShouldBe(1);
    }

    /// <summary>
    ///     A guild without Manage Server is synced with no invites, and the other guild is synced fully. The
    ///     bot doesn't ask for invites it can't list.
    /// </summary>
    [Fact]
    public async Task GLD05_AGuildWithoutManageServer_DoesNotStopTheOtherGuildsSync()
    {
        await this.StartAsync(guild => guild.BotPermissions = WithoutManageServer, true);

        this._bot.Rest.Requests.ShouldContain(request =>
            request.Path == $"guilds/{this.B.Id}/invites"
        );
        this._bot.Rest.Requests.ShouldNotContain(request =>
            request.Path == $"guilds/{this.A.Id}/invites"
        );
        this.Leave(this.A, this.A.User1);
        this.Join(this.A, this.A.User1);
        Field(await this.WaitForJoinLogAsync(this.A, this.A.User1), "Invite Used")
            .ShouldBe(CannotSeeInvites);
        this.Leave(this.B, this.B.User1);
        this.Join(this.B, this.B.User1);
        Field(await this.WaitForJoinLogAsync(this.B, this.B.User1), "Invite Used")
            .ShouldBe("Unknown Invite");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Discord failing one guild's invite list at startup doesn't stop the other guild's tracking.</summary>
    [Fact]
    public async Task GLD07_OneGuildsInviteListFailing_DoesNotStopTheOtherGuildsSync()
    {
        var failing = new GuildId(new FakeGuild(GrimoireTestBot.SecondGuildIdOffset).Id);
        var invite = new FakeInvite("works", new FakeGuild().Moderator, 4);
        await this.StartAsync(
            guild => guild.Invites.Add(invite),
            true,
            builder =>
                builder
                    .Services.AddHttpClient("DSharpPlus.Rest.HttpClient")
                    .AddHttpMessageHandler(() => new FailInviteList(failing.Value)),
            false
        );

        await this.WaitForHistoryAsync(this.A);
        this._bot.MemberLeaves(this.A.User1);
        this._bot.MemberJoinsWithInvite(this.A.User1, invite);
        Field(await this.WaitForJoinLogAsync(this.A, this.A.User1), "Invite Used")
            .ShouldBe("https://discord.gg/works (5 uses)\n**Created By:** mod");
    }

    /// <summary>
    ///     Re-adding the bot to a guild updates the status, stores the history missing for that guild and
    ///     tracks its invites, so a join there shows the invite used.
    /// </summary>
    [Fact]
    public async Task GLD20_ReaddingTheBot_SyncsTheGuild_AndTracksItsInvites()
    {
        await this.StartAsync(secondGuild: true);
        await this.RemoveBotFromBAsync();
        await this.ForgetHistoryAsync(this.B);
        var invite = new FakeInvite("readd", this.B.Admin, 2);
        this.B.Invites.AddRange([new FakeInvite("other", this.B.Moderator, 7), invite]);
        var statusesBefore = this.StatusesCounting("2 servers");

        this._bot.Gateway.Dispatch("GUILD_CREATE", this.B.GuildCreatePayload());

        await this.WaitForHistoryAsync(this.B);
        (
            await GrimoireTestBot.EventuallyAsync(
                () => Task.FromResult(this.StatusesCounting("2 servers")),
                count => count > statusesBefore
            )
        ).ShouldBeGreaterThan(statusesBefore);
        this.Leave(this.B, this.B.User1);
        this.Join(this.B, this.B.User1, invite);
        Field(await this.WaitForJoinLogAsync(this.B, this.B.User1), "Invite Used")
            .ShouldBe("https://discord.gg/readd (3 uses)\n**Created By:** admin");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>After the bot leaves a guild, the status counts one server.</summary>
    [Fact]
    public async Task GLD21_TheBotLeavingAGuild_UpdatesTheStatus()
    {
        await this.StartAsync(secondGuild: true);
        (
            await GrimoireTestBot.EventuallyAsync(
                () => Task.FromResult(this.StatusesCounting("2 servers")),
                count => count > 0
            )
        ).ShouldBeGreaterThan(0);

        await this.RemoveBotFromBAsync();

        (
            await GrimoireTestBot.EventuallyAsync(
                () => Task.FromResult(this.StatusesCounting("1 server")),
                count => count > 0,
                TimeSpan.FromSeconds(3)
            )
        ).ShouldBeGreaterThan(0);
    }

    /// <summary>
    ///     Re-adding the bot without Manage Server raises no error, stores the history, and joins there show
    ///     that it needs Manage Server to see invites.
    /// </summary>
    [Fact]
    public async Task GLD22_ReaddingTheBotWithoutManageServer_SyncsTheGuild_WithNoInvites()
    {
        await this.StartAsync(secondGuild: true);
        await this.RemoveBotFromBAsync();
        await this.ForgetHistoryAsync(this.B);
        this.B.BotPermissions = WithoutManageServer;
        var invite = new FakeInvite("unseen", this.B.Admin, 2);
        this.B.Invites.Add(invite);
        var inviteRequestsBefore = this.InviteRequests(this.B);

        this._bot.Gateway.Dispatch("GUILD_CREATE", this.B.GuildCreatePayload());

        await this.WaitForHistoryAsync(this.B);
        this.Leave(this.B, this.B.User1);
        this.Join(this.B, this.B.User1, invite);
        Field(await this.WaitForJoinLogAsync(this.B, this.B.User1), "Invite Used")
            .ShouldBe(CannotSeeInvites);
        this.InviteRequests(this.B).ShouldBe(inviteRequestsBefore);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     A guild synced without Manage Server is untracked. Once the bot gets Manage Server, the first join starts
    ///     tracking and blames no invite, and the next join is matched. Several unused invites would make a guess likely.
    /// </summary>
    [Fact]
    public async Task GLD23_AfterGettingManageServer_TheFirstJoinStartsTracking_AndTheNextIsMatched()
    {
        var used = new FakeInvite("used", new FakeGuild().Admin, 1);
        await this.StartAsync(guild =>
        {
            guild.BotPermissions = WithoutManageServer;
            guild.Invites.AddRange([
                .. Enumerable
                    .Range(1, 20)
                    .Select(i => new FakeInvite($"unused{i}", guild.Moderator, i)),
                used,
            ]);
        });
        this.A.BotPermissions = FakeGuild.AdministratorPermission;
        this._bot.Gateway.Dispatch(
            "GUILD_ROLE_UPDATE",
            new JsonObject
            {
                ["guild_id"] = FakeUser.Snowflake(this.A.Id),
                ["role"] = this.A.RoleJsonOf(this.A.BotRoleId),
            }
        );
        await GrimoireTestBot.EventuallyAsync(
            () =>
                Task.FromResult(
                    this.Client.Guilds[this.A.Id]
                        .CurrentMember.Permissions.HasPermission(DiscordPermission.ManageGuild)
                ),
            hasIt => hasIt
        );
        this._bot.MemberLeaves(this.A.User1);
        this._bot.MemberLeaves(this.A.Higher);
        await this._bot.SettleAsync();

        this._bot.MemberJoinsWithInvite(this.A.User1, used);
        Field(await this.WaitForJoinLogAsync(this.A, this.A.User1), "Invite Used")
            .ShouldBe("Unknown Invite");
        this._bot.MemberJoinsWithInvite(this.A.Higher, used);

        Field(await this.WaitForJoinLogAsync(this.A, this.A.Higher), "Invite Used")
            .ShouldBe("https://discord.gg/used (3 uses)\n**Created By:** admin");
    }

    /// <summary>
    ///     An invite created while the bot runs is tracked, so a join with it shows it with one use. The other
    ///     new invites stay unused, which only tracking can tell apart.
    /// </summary>
    [Fact]
    public async Task GLD42_AnInviteCreatedWhileRunning_IsTracked_AndShownWhenUsed()
    {
        await this.StartAsync();
        var fresh = new FakeInvite("fresh", this.A.Admin);
        FakeInvite[] invites =
        [
            .. Enumerable.Range(1, 5).Select(i => new FakeInvite($"decoy{i}", this.A.Moderator)),
            fresh,
        ];
        foreach (var invite in invites)
        {
            this.A.Invites.Add(invite);
            this._bot.Gateway.Dispatch("INVITE_CREATE", this.InviteCreatedJson(invite));
        }

        await this._bot.SettleAsync();
        this._bot.MemberLeaves(this.A.User1);

        this._bot.MemberJoinsWithInvite(this.A.User1, fresh);

        Field(await this.WaitForJoinLogAsync(this.A, this.A.User1), "Invite Used")
            .ShouldBe("https://discord.gg/fresh (1 uses)\n**Created By:** admin");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A join that matches no invite, in a guild with a vanity URL, is shown as the vanity invite.</summary>
    [Fact]
    public async Task GLD45_AJoinThroughTheVanityUrl_ShowsVanityInvite()
    {
        await this.StartAsync(guild =>
        {
            guild.VanityUrlCode = "grimoire";
            guild.Invites.Add(new FakeInvite("normal", guild.Admin, 3));
        });
        this._bot.MemberLeaves(this.A.User1);

        this._bot.MemberJoins(this.A.User1);

        Field(await this.WaitForJoinLogAsync(this.A, this.A.User1), "Invite Used")
            .ShouldBe("Vanity Invite");
    }

    /// <summary>
    ///     A revoked invite is forgotten once the window for a used-up invite has passed, without reading the audit
    ///     log.
    /// </summary>
    [Fact]
    public async Task GLD47_ARevokedInvite_IsForgotten_WithoutAnAuditLookup()
    {
        var clock = new ShiftedTime();
        var revoked = new FakeInvite("revoked", new FakeGuild().Admin, 0, 1);
        await this.StartAsync(guild => guild.Invites.Add(revoked), configureHost: clock.Register);

        this.RevokeInvite(revoked);
        await this._bot.SettleAsync();
        clock.Shift(TimeSpan.FromMinutes(1));
        this._bot.MemberLeaves(this.A.User1);
        this._bot.MemberJoins(this.A.User1);

        Field(await this.WaitForJoinLogAsync(this.A, this.A.User1), "Invite Used")
            .ShouldBe("Unknown Invite");
        this._bot.Rest.Requests.ShouldNotContain(request =>
            request.Path == $"guilds/{this.A.Id}/audit-logs"
        );
    }

    /// <summary>
    ///     Without View Audit Log, revoked single-use invites are not blamed for a later join through another
    ///     single-use invite. Several revoked invites would make a wrong pick likely.
    /// </summary>
    [Fact]
    public async Task GLD49_ARevokedInvite_IsNotBlamedForALaterJoin()
    {
        var clock = new ShiftedTime();
        var used = new FakeInvite("used", new FakeGuild().Admin, 0, 1);
        var revoked = Enumerable
            .Range(1, 5)
            .Select(i => new FakeInvite($"revoked{i}", new FakeGuild().Moderator, 0, 1))
            .ToArray();
        await this.StartAsync(
            guild =>
            {
                guild.BotPermissions =
                    FakeGuild.ViewChannelPermission
                    | FakeGuild.SendMessagesPermission
                    | FakeGuild.EmbedLinksPermission
                    | FakeGuild.ManageGuildPermission;
                guild.Invites.AddRange([.. revoked, used]);
            },
            configureHost: clock.Register
        );
        foreach (var invite in revoked)
            this.RevokeInvite(invite);
        await this._bot.SettleAsync();
        clock.Shift(TimeSpan.FromMinutes(1));
        this._bot.MemberLeaves(this.A.User1);

        this._bot.MemberJoinsWithInvite(this.A.User1, used);

        Field(await this.WaitForJoinLogAsync(this.A, this.A.User1), "Invite Used")
            .ShouldBe("https://discord.gg/used (1 uses)\n**Created By:** admin");
    }

    /// <summary>
    ///     An expired invite is forgotten without an audit-log lookup. Discord's <c>INVITE_DELETE</c> carries only the
    ///     code, channel and guild.
    /// </summary>
    [Fact]
    public async Task GLD50_AnExpiredInvite_IsForgottenWithoutAnAuditLookup()
    {
        var expiring = new FakeInvite("expiring", new FakeGuild().Admin, 3);
        await this.StartAsync(guild => guild.Invites.Add(expiring));

        this.A.Invites.Remove(expiring);
        this._bot.Gateway.Dispatch("INVITE_DELETE", this.InviteDeletedJson(expiring));

        (
            await this._bot.SentAfterSettlingAsync(request =>
                request.Path == $"guilds/{this.A.Id}/audit-logs"
            )
        ).ShouldBeFalse();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     With the User Log off, a join posts no log, but a rejoin after a username change still
    ///     stores the new username.
    /// </summary>
    [Fact]
    public async Task GLD51_GLD64_WithTheUserLogOff_AJoinIsNotLogged_ButHistoryIsStillAdded()
    {
        await this.StartAsync();
        await this._bot.SetModuleAsync(Module.UserLog, false);
        this.Leave(this.A, this.A.User1);

        this.Join(this.A, this.A.User1, username: "renamed");

        (
            await GrimoireTestBot.EventuallyAsync(
                () => this.UsernamesOfAsync(this.A.User1),
                names => names.Count == 2
            )
        ).ShouldBe(["user1", "renamed"]);
        (
            await this._bot.SentAfterSettlingAsync(request =>
                this._bot.IsModLogPost(request)
                && request.Json?["embeds"]?[0]?["author"]?["name"]?.ToString() == "User Joined"
            )
        ).ShouldBeFalse();
    }

    /// <summary>A member who changed username while away gets a new row on rejoin, without a username log.</summary>
    [Fact]
    public async Task GLD62_ARejoinAfterAUsernameChange_StoresIt_WithoutAUsernameLog()
    {
        await this.StartAsync();
        await this._bot.SettleAsync();
        await this._database.AgeUsernamesAsync(TimeSpan.FromMinutes(1));
        this.Leave(this.A, this.A.User1);

        this.Join(this.A, this.A.User1, username: "renamed");

        await this.WaitForJoinLogAsync(this.A, this.A.User1);
        (
            await GrimoireTestBot.EventuallyAsync(
                () => this.UsernamesOfAsync(this.A.User1),
                names => names.Count == 2
            )
        ).ShouldBe(["user1", "renamed"]);
        (
            await this._bot.SentAfterSettlingAsync(request =>
                this._bot.IsModLogPost(request)
                && request.Json?["embeds"]?[0]?["author"]?["name"]?.ToString() == "Username Updated"
            )
        ).ShouldBeFalse();
    }

    /// <summary>
    ///     A member who had a nickname loses it by leaving; the rejoin stores the name they show instead, quietly.
    /// </summary>
    [Fact]
    public async Task GLD63_ARejoinAfterLosingANickname_StoresTheNameShownInstead()
    {
        await this.StartAsync();
        await this._database.Rows.Execute(
            LoggingRows.ForgetDisplayNames(new UserId(this.A.User1.Id))
        );
        await this._database.Rows.RecordDisplayNameAsync(
            new GuildId(this.A.Id),
            new UserId(this.A.User1.Id),
            "One",
            DateTimeOffset.UtcNow.AddMinutes(-1)
        );

        this.Leave(this.A, this.A.User1);
        this.Join(this.A, this.A.User1);

        var newest = await GrimoireTestBot.EventuallyAsync(
            this.NewestNicknameOfUser1Async,
            row => row?.DisplayName == this.A.User1.Username,
            TimeSpan.FromSeconds(5)
        );
        newest.ShouldNotBeNull();
        (
            await this._bot.SentAfterSettlingAsync(request =>
                this._bot.IsModLogPost(request)
                && request.Json?["embeds"]?[0]?["author"]?["name"]?.ToString()
                    == "Display Name Updated"
            )
        ).ShouldBeFalse();
    }

    /// <summary>
    ///     An avatar stored at another size is the same avatar: the startup sync stores no new row, and a later role
    ///     change logs no avatar update.
    /// </summary>
    [Fact]
    public async Task KI118_AnAvatarStoredAtAnotherSize_IsNotAChange()
    {
        var user = new FakeGuild().User1;
        await this._database.Rows.RecordAvatarAsync(
            new GuildId(new FakeGuild().Id),
            new UserId(user.Id),
            $"https://cdn.discordapp.com/embed/avatars/{(user.Id >> 22) % 6}.png?size=128",
            DateTimeOffset.UtcNow.AddDays(-1)
        );

        await this.StartAsync();
        this._bot.SetRolesByHand(this.A.User1, this.A.KickerRoleId);

        (
            await this._bot.SentAfterSettlingAsync(request =>
                this._bot.IsModLogPost(request)
                && request.Json?["embeds"]?[0]?["author"]?["name"]?.ToString() == "Avatar Updated"
            )
        ).ShouldBeFalse();
        (await this.RowCountsOfAsync(this.A.User1)).Avatars.ShouldBe(1);
    }

    private async Task RemoveBotFromBAsync()
    {
        this._bot.BotLeavesGuild(this.B);
        (
            await GrimoireTestBot.EventuallyAsync(
                () => Task.FromResult(this.Client.Guilds.ContainsKey(this.B.Id)),
                inGuild => !inGuild
            )
        ).ShouldBeFalse("the bot should have left the guild");
    }

    private int StatusesCounting(string servers) =>
        this._bot.Gateway.SentByBot.Count(sent =>
            sent["op"]?.GetValue<int>() == 3
            && sent.ToJsonString().Contains($" {servers}\"", StringComparison.Ordinal)
        );

    private int InviteRequests(FakeGuild guild) =>
        this._bot.Rest.Requests.Count(request => request.Path == $"guilds/{guild.Id}/invites");

    private void RevokeInvite(FakeInvite invite)
    {
        this.A.Invites.Remove(invite);
        this._bot.Gateway.Dispatch("INVITE_DELETE", this.InviteDeletedJson(invite));
    }

    private JsonObject InviteDeletedJson(FakeInvite invite) =>
        new()
        {
            ["channel_id"] = FakeUser.Snowflake(this.A.General.Id),
            ["guild_id"] = FakeUser.Snowflake(this.A.Id),
            ["code"] = invite.Code,
        };

    private JsonObject InviteCreatedJson(FakeInvite invite) =>
        new()
        {
            ["channel_id"] = FakeUser.Snowflake(this.A.General.Id),
            ["guild_id"] = FakeUser.Snowflake(this.A.Id),
            ["code"] = invite.Code,
            ["created_at"] = DateTimeOffset.UtcNow.ToString("O"),
            ["inviter"] = invite.Inviter?.ToJson(),
            ["max_age"] = 0,
            ["max_uses"] = invite.MaxUses,
            ["temporary"] = false,
            ["uses"] = invite.Uses,
        };

    /// <summary>A member leaves any guild, and the gateway tells the bot.</summary>
    private void Leave(FakeGuild guild, FakeUser user)
    {
        guild.Depart(user);
        this._bot.Gateway.Dispatch(
            "GUILD_MEMBER_REMOVE",
            new JsonObject { ["guild_id"] = FakeUser.Snowflake(guild.Id), ["user"] = user.ToJson() }
        );
    }

    /// <summary>A member joins any guild, optionally with an invite and under a new username.</summary>
    private void Join(
        FakeGuild guild,
        FakeUser user,
        FakeInvite? invite = null,
        string? username = null
    )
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

    private async Task<JsonNode> WaitForJoinLogAsync(FakeGuild guild, FakeUser user) =>
        (
            await this._bot.Rest.WaitForRequestAsync(request =>
                request.Method == HttpMethod.Post
                && request.Path == $"channels/{guild.ModLog.Id}/messages"
                && request.Json?["embeds"]?[0] is { } embed
                && embed["author"]?["name"]?.GetValue<string>() == "User Joined"
                && FieldOrNull(embed, "Name") == user.Mention
            )
        ).Json!["embeds"]![0]!;

    private Task ForgetHistoryAsync(FakeGuild guild) =>
        this._database.Rows.Execute(LoggingRows.ForgetGuildProfiles(new GuildId(guild.Id)));

    private async Task<int> NicknameRowsAsync(FakeGuild guild) =>
        (await this._database.Rows.DisplayNamesAsync(guild: new GuildId(guild.Id))).Count;

    private async Task<LoggingRows.StoredDisplayName?> NewestNicknameOfUser1Async() =>
        (
            await this._database.Rows.DisplayNamesAsync(
                new UserId(this.A.User1.Id),
                new GuildId(this.A.Id)
            )
        ).LastOrDefault();

    private async Task<List<string>> UsernamesOfAsync(FakeUser user) =>
        [.. await this._database.Rows.UsernamesAsync(new UserId(user.Id))];

    private async Task<(int Usernames, int Nicknames, int Avatars)> RowCountsOfAsync(FakeUser user)
    {
        var userId = new UserId(user.Id);
        return (
            (await this._database.Rows.UsernamesAsync(userId)).Count,
            (await this._database.Rows.DisplayNamesAsync(userId)).Count,
            (await this._database.Rows.AvatarsAsync(userId)).Count
        );
    }

    private static string Field(JsonNode embed, string name) =>
        FieldOrNull(embed, name)
        ?? throw new ShouldAssertException(
            $"The embed has no \"{name}\" field: {embed.ToJsonString()}"
        );

    private static string? FieldOrNull(JsonNode embed, string name) =>
        embed["fields"]
            ?.AsArray()
            .FirstOrDefault(field => field!["name"]!.GetValue<string>() == name)
            ?["value"]?.GetValue<string>();

    /// <summary>Fails <c>GET guilds/{id}/invites</c> for one guild, before the fake REST is reached.</summary>
    private sealed class FailInviteList(ulong guildId) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) =>
            request.Method == HttpMethod.Get
            && request.RequestUri!.AbsolutePath.EndsWith(
                $"/guilds/{guildId}/invites",
                StringComparison.Ordinal
            )
                ? Task.FromResult(
                    FakeDiscordRest.Error(HttpStatusCode.Forbidden, 50013, "Missing Permissions")
                )
                : base.SendAsync(request, cancellationToken);
    }
}

/// <summary>The system clock, moved forward by <see cref="Shift" />, for the bot's own sense of time.</summary>
file sealed class ShiftedTime : TimeProvider
{
    private long _offsetTicks;

    public override DateTimeOffset GetUtcNow() =>
        System.GetUtcNow().AddTicks(Interlocked.Read(ref this._offsetTicks));

    public void Shift(TimeSpan by) => Interlocked.Add(ref this._offsetTicks, by.Ticks);

    public void Register(HostApplicationBuilder builder) =>
        builder.Services.AddSingleton<TimeProvider>(this);
}
