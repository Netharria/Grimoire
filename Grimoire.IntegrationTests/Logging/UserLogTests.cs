// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.Enums;
using Grimoire.IntegrationTests.FakeDiscord;
using LanguageExt;
using Microsoft.Extensions.DependencyInjection;
using UserLogSetting = Grimoire.Features.Logging.Settings.UserLogSetting;

using Grimoire.Features.Logging.Settings;

namespace Grimoire.IntegrationTests.Logging;

/// <summary>
///     <c>/Log User</c> Set and View, and the user log: joins, leaves, and nickname, username and avatar changes.
///     Every user log points at <c>#modlog</c>. Avatar downloads go to the fake CDN.
/// </summary>
[Collection(TestCollections.Logging)]
public sealed class UserLogTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private static readonly GuildLogType[] _userLogTypes =
    [
        GuildLogType.UserJoined, GuildLogType.UserLeft, GuildLogType.UsernameUpdated, GuildLogType.NicknameUpdated,
        GuildLogType.AvatarUpdated
    ];

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.UserLog, true);
        await this._bot.SettleAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    private async Task PointUserLogsAtModLogAsync()
    {
        foreach (var logType in _userLogTypes)
            (await Settings.SetLogChannelSetting(logType, GuildId, new ModeratorId(Guild.Owner.Id),
                new ChannelId(Guild.ModLog.Id))).ShouldBeSetOrUnchanged();
    }

    [Fact]
    public async Task View_OnAFreshGuild_ShowsNoLogChannels()
    {
        var reply = await UserAsync(SlashOption.Subcommand("view"));

        reply.IsEphemeral.ShouldBeTrue();
        reply.Description.ShouldBe(
            "**Module Enabled:** True\n**Join log:** Off\n**Leave log:** Off\n**Username log:** Off\n**Nickname log:** Off\n"
            + "**Avatar log:** Off");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(UserLogSetting.JoinLog, GuildLogType.UserJoined)]
    [InlineData(UserLogSetting.LeaveLog, GuildLogType.UserLeft)]
    [InlineData(UserLogSetting.UsernameLog, GuildLogType.UsernameUpdated)]
    [InlineData(UserLogSetting.NicknameLog, GuildLogType.NicknameUpdated)]
    [InlineData(UserLogSetting.AvatarLog, GuildLogType.AvatarUpdated)]
    public async Task Set_StoresTheChannel_AndOffClearsIt(UserLogSetting setting, GuildLogType logType)
    {
        (await SetAsync(setting, ChannelOption.SelectChannel, Guild.General)).Description
            .ShouldBe($"Updated {UserLogs.Of(setting).Name} to {Guild.General.Mention}");
        (await LogChannelAsync(logType)).ShouldBe(Guild.General.Id);

        (await SetAsync(setting, ChannelOption.Off)).Description.ShouldBe($"Disabled {UserLogs.Of(setting).Name}.");
        (await LogChannelAsync(logType)).ShouldBeNull();
    }

    [Fact]
    public async Task LogUserView_NeedsManageGuild_ButNotTheModule()
    {
        await this._bot.SetModuleAsync(Module.UserLog, false);

        (await this._bot.RunSlashCommandAndWaitAsync("log", Guild.Moderator,
                SlashOption.Group("user", SlashOption.Subcommand("view"))))
            .Description.ShouldBe("You do not have the required permissions to use this command.");
        (await UserAsync(SlashOption.Subcommand("view"))).Description.ShouldNotBeNull()
            .ShouldStartWith("**Module Enabled:** False\n");
    }

    [Fact]
    public async Task Join_IsLogged_WithTheInviteUnknown()
    {
        await PointUserLogsAtModLogAsync();
        this._bot.MemberLeaves(Guild.User1);
        await this._bot.SettleAsync();

        this._bot.MemberJoins(Guild.User1);

        var embed = await WaitForLogAsync("User Joined");
        Field(embed, "Name").ShouldBe(Guild.User1.Mention);
        Field(embed, "Invite Used").ShouldBe("Unknown Invite");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task Leave_IsLogged_WithTheMembersRoles()
    {
        await PointUserLogsAtModLogAsync();

        this._bot.MemberLeaves(Guild.Moderator);

        var embed = await WaitForLogAsync("User Left");
        Field(embed, "Name").ShouldBe(Guild.Moderator.Mention);
        Field(embed, "Roles[1]").ShouldBe($"<@&{Guild.ModeratorRoleId}>");
    }

    /// <summary>A change from one nickname to another is recorded and logged.</summary>
    [Fact]
    public async Task NicknameChange_IsRecorded_AndLogged()
    {
        await SetNicknameAsync(Guild.User1, "first");
        await PointUserLogsAtModLogAsync();

        this._bot.UpdateProfile(Guild.User1, "second");

        var embed = await WaitForLogAsync("Display Name Updated");
        Field(embed, "Before").ShouldBe("first");
        Field(embed, "After").ShouldBe("second");
        await using var dbContext = database.CreateDbContext();
        (await dbContext.ServerDisplayNameHistory.Where(h => h.UserId == new UserId(Guild.User1.Id))
                .ToListAsync(TestContext.Current.CancellationToken))
            .ShouldContain(h => h.DisplayName.HasValue && h.DisplayName.Value.Value == "second");
    }

    /// <summary>A member's first nickname is recorded and logged too.</summary>
    [Fact]
    public async Task FirstNickname_IsRecorded_AndLogged()
    {
        await PointUserLogsAtModLogAsync();

        this._bot.UpdateProfile(Guild.User1, "newnick");

        Field(await WaitForLogAsync("Display Name Updated"), "After").ShouldBe("newnick");
    }

    [Fact]
    public async Task UsernameChange_IsRecorded_AndLogged()
    {
        await PointUserLogsAtModLogAsync();
        await this._bot.SettleAsync();
        await database.AgeUsernamesAsync(TimeSpan.FromMinutes(1));

        this._bot.UpdateProfile(Guild.User1, username: "renamed");

        var embed = await WaitForLogAsync("Username Updated");
        Field(embed, "Before").ShouldBe("user1");
        Field(embed, "After").ShouldBe("renamed");
    }

    [Fact]
    public async Task AvatarChange_IsRecorded_AndLoggedWithTheNewImage()
    {
        await PointUserLogsAtModLogAsync();

        this._bot.UpdateProfile(Guild.User1, avatarHash: "0123456789abcdef0123456789abcdef");

        var post = await this._bot.Rest.WaitForRequestAsync(request => this._bot.IsModLogPost(request)
                                                                       && request.Json?["embeds"]?[0]?["author"]?[
                                                                           "name"]?.GetValue<string>() ==
                                                                       "Avatar Updated");
        post.Files.ShouldNotBeEmpty("the new avatar is re-uploaded with the log");
        this._bot.Cdn.Downloads.ShouldContain(uri =>
            uri.ToString().Contains("0123456789abcdef0123456789abcdef", StringComparison.Ordinal));
    }

    /// <summary>With no avatar log channel, the new avatar is recorded but not downloaded.</summary>
    [Fact]
    public async Task AvatarChange_WithTheAvatarLogOff_IsRecorded_ButNotDownloaded()
    {
        const string hash = "0123456789abcdef0123456789abcdef";

        this._bot.UpdateProfile(Guild.User1, avatarHash: hash);

        (await GrimoireTestBot.EventuallyAsync(() => AvatarsOfAsync(Guild.User1),
            avatars => avatars.Any(avatar => avatar.Contains(hash, StringComparison.Ordinal)))).ShouldNotBeEmpty();
        await this._bot.SettleAsync();
        this._bot.Cdn.Downloads.ShouldNotContain(uri => uri.ToString().Contains(hash, StringComparison.Ordinal));
    }

    /// <summary>Avatars are stored per guild: an avatar set for this server only is a change too.</summary>
    [Fact]
    public async Task GuildAvatarChange_IsRecorded_AndLogged()
    {
        await PointUserLogsAtModLogAsync();
        const string guildAvatar = "fedcba9876543210fedcba9876543210";

        this._bot.UpdateProfile(Guild.User1, guildAvatarHash: guildAvatar);

        await WaitForLogAsync("Avatar Updated");
        (await AvatarsOfAsync(Guild.User1))[^1]
            .ShouldContain($"guilds/{Guild.Id}/users/{Guild.User1.Id}/avatars/{guildAvatar}");
    }

    /// <summary>
    ///     An update that overtakes the join, as an auto-role bot causes, has nothing to compare against, and isn't
    ///     logged as a change from nothing.
    /// </summary>
    [Fact]
    public async Task AnUpdateRightAfterAFirstJoin_IsNotLoggedAsAChange()
    {
        await PointUserLogsAtModLogAsync();
        this._bot.MemberLeaves(Guild.User1);
        await ForgetHistoryAsync(Guild.User1);

        this._bot.MemberJoins(Guild.User1);
        await WaitForLogAsync("User Joined");
        this._bot.SetRolesByHand(Guild.User1, Guild.KickerRoleId);

        (await this._bot.SentAfterSettlingAsync(IsLog("Username Updated"))).ShouldBeFalse();
        await using var dbContext = database.CreateDbContext();
        (await dbContext.UsernameHistory.CountAsync(row => row.UserId == new UserId(Guild.User1.Id),
                TestContext.Current.CancellationToken))
            .ShouldBe(1);
    }

    /// <summary>A first join stores the avatar without an avatar log.</summary>
    [Fact]
    public async Task AFirstJoin_StoresTheAvatar_WithoutAnAvatarLog()
    {
        await PointUserLogsAtModLogAsync();
        this._bot.MemberLeaves(Guild.User1);
        await this._bot.SettleAsync();
        await ForgetHistoryAsync(Guild.User1);

        this._bot.MemberJoins(Guild.User1);

        await WaitForLogAsync("User Joined");
        (await this._bot.SentAfterSettlingAsync(IsLog("Avatar Updated"))).ShouldBeFalse();
        (await AvatarsOfAsync(Guild.User1)).ShouldHaveSingleItem();
    }

    /// <summary>Roles past a field's 1,024 characters (about 45) are split across fields, and the leave is still logged.</summary>
    [Fact]
    public async Task Leave_OfAMemberWithManyRoles_IsStillLogged()
    {
        await PointUserLogsAtModLogAsync();
        var roleIds = Enumerable.Range(0, 60).Select(i => this._bot.Rest.CreateRole($"role {i}")).ToArray();
        this._bot.SetRolesByHand(Guild.User1, roleIds);
        await this._bot.SettleAsync();

        this._bot.MemberLeaves(Guild.User1);

        var embed = await WaitForLogAsync("User Left");
        var fields = embed["fields"]!.AsArray().Select(field =>
            (Name: field!["name"]!.GetValue<string>(), Value: field["value"]!.GetValue<string>())).ToArray();
        fields.ShouldContain(field => field.Name == "Roles[60]");
        fields.ShouldAllBe(field => field.Value.Length <= 1024);
        string.Join(' ',
                fields.Where(field => field.Name is "Roles[60]" or "**Continued**").Select(field => field.Value))
            .ShouldContain($"<@&{roleIds[^1]}>");
    }

    /// <summary>A role change isn't an avatar change.</summary>
    [Fact]
    public async Task RoleChange_IsNotLoggedAsAnAvatarChange()
    {
        await PointUserLogsAtModLogAsync();

        this._bot.SetRolesByHand(Guild.User1, Guild.KickerRoleId);

        (await this._bot.SentAfterSettlingAsync(IsLog("Avatar Updated"))).ShouldBeFalse();
    }

    [Fact]
    public async Task WithTheUserLogOff_NothingIsLogged()
    {
        await PointUserLogsAtModLogAsync();
        await this._bot.SetModuleAsync(Module.UserLog, false);

        this._bot.MemberLeaves(Guild.User1);
        this._bot.UpdateProfile(Guild.Moderator, username: "renamed");

        (await this._bot.SentAfterSettlingAsync(IsLog("User "))).ShouldBeFalse();
        (await this._bot.SentAfterSettlingAsync(IsLog("Username"))).ShouldBeFalse();
    }

    private Task<FakeReply> UserAsync(SlashOption subcommand)
        => this._bot.RunSlashCommandAndWaitAsync("log", Guild.Admin, SlashOption.Group("user", subcommand));

    private Task<FakeReply> SetAsync(UserLogSetting setting, ChannelOption option, FakeChannel? channel = null)
        => UserAsync(SlashOption.Subcommand("set",
        [
            SlashOption.Enum("setting", setting), SlashOption.Enum("option", option),
            .. channel is null ? Array.Empty<SlashOption>() : [SlashOption.Channel("value", channel)]
        ]));

    private async Task<ulong?> LogChannelAsync(GuildLogType logType)
        => (await Settings.GetLogChannelSetting(logType, GuildId)).ShouldSucceed().ToNullable()?.Value;

    /// <summary>Gives the member a nickname through Discord, and waits until it is stored.</summary>
    private async Task SetNicknameAsync(FakeUser user, string nickname)
    {
        this._bot.UpdateProfile(user, nickname);
        await GrimoireTestBot.EventuallyAsync(async () =>
        {
            await using var dbContext = database.CreateDbContext();
            return await dbContext.ServerDisplayNameHistory.AsNoTracking()
                .Where(row => row.UserId == new UserId(user.Id) && row.GuildId == GuildId)
                .OrderByDescending(row => row.Timestamp).Select(row => row.DisplayName)
                .FirstOrDefaultAsync(TestContext.Current.CancellationToken);
        }, name => name.HasValue && name.Value.Value == nickname);
        await this._bot.SettleAsync();
    }

    private async Task ForgetHistoryAsync(FakeUser user)
    {
        await using var dbContext = database.CreateDbContext();
        await dbContext.UsernameHistory.Where(row => row.UserId == new UserId(user.Id))
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await dbContext.Avatars.Where(row => row.UserId == new UserId(user.Id))
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
    }

    private async Task<List<string>> AvatarsOfAsync(FakeUser user)
    {
        await using var dbContext = database.CreateDbContext();
        return
        [
            .. (await dbContext.Avatars.Where(row => row.UserId == new UserId(user.Id))
                .OrderBy(row => row.Timestamp).ToListAsync(TestContext.Current.CancellationToken))
            .Select(row => row.FileName.Value)
        ];
    }

    private Task<JsonNode> WaitForLogAsync(string title)
        => this._bot.WaitForModLogEmbedAsync(embed => embed["author"]?["name"]?.GetValue<string>() == title);

    private Func<RecordedRequest, bool> IsLog(string titleStart)
        => request => this._bot.IsModLogPost(request)
                      && request.Json?["embeds"]?[0]?["author"]?["name"]?.ToString()
                          .StartsWith(titleStart, StringComparison.Ordinal) == true;

    private static string Field(JsonNode embed, string name)
        => embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)!["value"]!
            .GetValue<string>();
}
