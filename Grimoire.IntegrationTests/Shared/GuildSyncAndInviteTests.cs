// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.IntegrationTests.Logging;
using LanguageExt;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     <c>GuildAdded</c>, <c>UpdateAllGuilds</c>, <c>MemberAdded</c> and invite tracking. At startup
///     the bot stores every member's username, nickname and avatar and snapshots the invites. When someone joins, it
///     compares invite use counts to tell which invite they used. The user log points at <c>#modlog</c>.
/// </summary>
[Collection(TestCollections.Shared)]
public sealed class GuildSyncAndInviteTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await database.ResetDatabase();

    public async ValueTask DisposeAsync()
    {
        if (this._bot is not null)
            await this._bot.DisposeAsync();
    }

    private async Task StartAsync(Action<FakeGuild>? configureGuild = null)
    {
        this._bot = await GrimoireTestBot.StartAsync(database, configureGuild);
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.UserLog, true);
        foreach (var logType in new[] { GuildLogType.UserJoined, GuildLogType.AvatarUpdated })
            await this._bot.SetLogChannelAsync(logType, this.Guild.ModLog);

        await GrimoireTestBot.EventuallyAsync(this.HistoryAsync, history =>
            history.Usernames.Count >= this.Guild.Members.Count
        );
        await this._bot.SettleAsync();
    }

    [Fact]
    public async Task Startup_StoresEveryMembersUsernameNicknameAndAvatar()
    {
        await this.StartAsync();

        var memberIds = this.Guild.Members.Select(member => new UserId(member.User.Id)).ToHashSet();
        var (usernames, nicknames, avatars) = await this.HistoryAsync();
        usernames
            .Select(row => new UserId(unchecked((ulong)row.UserId)))
            .ToHashSet()
            .ShouldBe(memberIds, true);
        usernames.Single(row => row.UserId == (long)this.Guild.User1.Id).Username.ShouldBe("user1");
        nicknames
            .Select(row => new UserId(unchecked((ulong)row.UserId)))
            .ToHashSet()
            .ShouldBe(memberIds, true);
        avatars
            .Select(row => new UserId(unchecked((ulong)row.UserId)))
            .ToHashSet()
            .ShouldBe(memberIds, true);
    }

    /// <summary>
    ///     Without Manage Server the bot can't list invites. The startup sync still runs, and the join log shows no
    ///     invite. The bot doesn't ask for invites it can't list.
    /// </summary>
    [Fact]
    public async Task WithoutManageServer_StartupStillSyncs_AndJoinsAreLoggedWithNoInvite()
    {
        var invite = new FakeInvite("once", new FakeGuild().Admin, 0, 1);
        await this.StartAsync(guild =>
        {
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
                | FakeGuild.ViewAuditLogPermission;
            guild.Invites.Add(invite);
        });

        var memberIds = this.Guild.Members.Select(member => new UserId(member.User.Id)).ToHashSet();
        (await this.HistoryAsync())
            .Usernames.Select(row => new UserId(unchecked((ulong)row.UserId)))
            .ToHashSet()
            .ShouldBe(memberIds, true);

        this._bot.MemberLeaves(this.Guild.User1);
        this._bot.MemberJoinsWithInvite(this.Guild.User1, invite);

        Field(await this.WaitForJoinLogAsync(), "Invite Used")
            .ShouldBe("Unknown (I need Manage Server to see invites)");
        this._bot.Rest.Requests.ShouldNotContain(request =>
            request.Path == $"guilds/{this.Guild.Id}/invites"
        );
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Discord leaves out the inviter for some invites; the join log still shows the invite.</summary>
    [Fact]
    public async Task AJoin_WithAnInviteThatHasNoInviter_ShowsItsCreatorAsUnknown()
    {
        var invite = new FakeInvite("once", null, 0, 1);
        await this.StartAsync(guild => guild.Invites.Add(invite));
        this._bot.MemberLeaves(this.Guild.User1);

        this._bot.MemberJoinsWithInvite(this.Guild.User1, invite);

        var inviteUsed = Field(await this.WaitForJoinLogAsync(), "Invite Used");
        inviteUsed.ShouldStartWith("https://discord.gg/once ");
        inviteUsed.ShouldEndWith("\n**Created By:** Unknown");
    }

    /// <summary>Restarting on the same data adds no rows.</summary>
    [Fact]
    public async Task Restarting_DoesNotDuplicateHistory()
    {
        await this.StartAsync();
        var before = await this.HistoryAsync();
        await this._bot.DisposeAsync();

        await this.StartAsync();

        var after = await this.HistoryAsync();
        (after.Usernames.Count, after.Nicknames.Count, after.Avatars.Count).ShouldBe(
            (before.Usernames.Count, before.Nicknames.Count, before.Avatars.Count)
        );
    }

    [Fact]
    public async Task AJoin_ShowsTheInviteThatWasUsed()
    {
        var invite = new FakeInvite("abc123", new FakeGuild().Moderator, 4);
        await this.StartAsync(guild =>
            guild.Invites.AddRange([new FakeInvite("other", guild.Admin, 9), invite])
        );
        this._bot.MemberLeaves(this.Guild.User1);

        this._bot.MemberJoinsWithInvite(this.Guild.User1, invite);

        Field(await this.WaitForJoinLogAsync(), "Invite Used")
            .ShouldBe("https://discord.gg/abc123 (5 uses)\n**Created By:** mod");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A single-use invite disappears when it's used; the bot works out it was that one.</summary>
    [Fact]
    public async Task AJoin_WithASingleUseInvite_ShowsIt()
    {
        var invite = new FakeInvite("once", new FakeGuild().Admin, 0, 1);
        await this.StartAsync(guild => guild.Invites.Add(invite));
        this._bot.MemberLeaves(this.Guild.User1);

        this._bot.MemberJoinsWithInvite(this.Guild.User1, invite);

        var inviteUsed = Field(await this.WaitForJoinLogAsync(), "Invite Used");
        inviteUsed.ShouldStartWith("https://discord.gg/once ");
        inviteUsed.ShouldEndWith("\n**Created By:** admin");
    }

    [Fact]
    public async Task AJoin_WithASingleUseInvite_CountsTheUse()
    {
        var invite = new FakeInvite("once", new FakeGuild().Admin, 0, 1);
        await this.StartAsync(guild => guild.Invites.Add(invite));
        this._bot.MemberLeaves(this.Guild.User1);

        this._bot.MemberJoinsWithInvite(this.Guild.User1, invite);

        Field(await this.WaitForJoinLogAsync(), "Invite Used")
            .ShouldStartWith("https://discord.gg/once (1 uses)");
    }

    /// <summary>Two joins in a row are each matched to their own invite.</summary>
    [Fact]
    public async Task ConsecutiveJoins_AreMatchedToTheirOwnInvites()
    {
        var first = new FakeInvite("first", new FakeGuild().Moderator);
        var second = new FakeInvite("second", new FakeGuild().Admin);
        await this.StartAsync(guild => guild.Invites.AddRange([first, second]));
        this._bot.MemberLeaves(this.Guild.User1);
        this._bot.MemberLeaves(this.Guild.Higher);
        await this._bot.SettleAsync();

        this._bot.MemberJoinsWithInvite(this.Guild.User1, first);
        Field(await this.WaitForJoinLogAsync(this.Guild.User1), "Invite Used")
            .ShouldStartWith("https://discord.gg/first ");
        this._bot.MemberJoinsWithInvite(this.Guild.Higher, second);

        Field(await this.WaitForJoinLogAsync(this.Guild.Higher), "Invite Used")
            .ShouldStartWith("https://discord.gg/second ");
    }

    /// <summary>A rejoining member's next profile event shouldn't read as an avatar change.</summary>
    [Fact]
    public async Task ARejoin_DoesNotCauseAFalseAvatarChange()
    {
        await this.StartAsync();
        this._bot.MemberLeaves(this.Guild.User1);
        this._bot.MemberJoins(this.Guild.User1);
        await this.WaitForJoinLogAsync();

        this._bot.SetRolesByHand(this.Guild.User1, this.Guild.KickerRoleId);

        (
            await this._bot.SentAfterSettlingAsync(request =>
                this._bot.IsModLogPost(request)
                && request.Json?["embeds"]?[0]?["author"]?["name"]?.ToString() == "Avatar Updated"
            )
        ).ShouldBeFalse();
    }

    /// <summary>A member the bot has never seen gets history rows when they join.</summary>
    [Fact]
    public async Task ANewMember_GetsHistoryWhenTheyJoin()
    {
        await this.StartAsync();
        this._bot.MemberLeaves(this.Guild.User1);
        await database.Rows.Execute(LoggingRows.ForgetUsernames(new UserId(this.Guild.User1.Id)));

        this._bot.MemberJoins(this.Guild.User1);

        (
            await GrimoireTestBot.EventuallyAsync(
                async () =>
                    (await this.HistoryAsync()).Usernames.Count(row =>
                        row.UserId == (long)this.Guild.User1.Id
                    ),
                count => count == 1
            )
        ).ShouldBe(1);
    }

    private async Task<JsonNode> WaitForJoinLogAsync(FakeUser? user = null) =>
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["author"]?["name"]?.GetValue<string>() == "User Joined"
            && Field(embed, "Name") == (user ?? this.Guild.User1).Mention
        );

    private async Task<(
        Seq<LoggingRows.StoredUsername> Usernames,
        Seq<LoggingRows.StoredDisplayName> Nicknames,
        Seq<LoggingRows.StoredAvatar> Avatars
    )> HistoryAsync()
    {
        return (
            await database.Rows.AllUsernamesAsync(),
            await database.Rows.DisplayNamesAsync(),
            await database.Rows.AllAvatarsAsync()
        );
    }

    private static string Field(JsonNode embed, string name) =>
        embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)![
            "value"
        ]!.GetValue<string>();
}
