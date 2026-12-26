// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.IntegrationTests.Moderation;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     Channel-level permissions. Interactions carry permissions resolved for their channel, as on Discord.
///     <c>user1</c> holds Manage Messages in <c>#general</c> through a member overwrite, and nowhere else. <c>/Warn</c>
///     is channel-level, so channel-only moderators can warn.
/// </summary>
[Collection(TestCollections.Shared)]
public sealed class ChannelPermissionTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string PermissionError =
        "You do not have the required permissions to use this command.";
    private const string ModuleDisabledError = "This module is disabled in this server.";
    private const string BotPermissionError =
        "The bot did not have the needed permissions to execute this command.";
    private const int MemberOverwrite = 1;

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.SetOverwrite(
                guild.General.Id,
                guild.User1.Id,
                MemberOverwrite,
                FakeGuild.ManageMessagesPermission,
                0
            )
        );
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>Manage Messages in #general and its thread, not in #news; the owner and Administrator get all.</summary>
    [Fact]
    public void Harness_ResolvesThePermissionsForTheChannel()
    {
        (
            this.Guild.ChannelPermissionsOf(this.Guild.User1, this.Guild.General)
            & FakeGuild.ManageMessagesPermission
        ).ShouldBe(FakeGuild.ManageMessagesPermission);
        (
            this.Guild.ChannelPermissionsOf(this.Guild.User1, this.Guild.PublicThread)
            & FakeGuild.ManageMessagesPermission
        ).ShouldBe(FakeGuild.ManageMessagesPermission, "a thread uses its parent's overwrites");
        (
            this.Guild.ChannelPermissionsOf(this.Guild.User1, this.Guild.Announcements)
            & FakeGuild.ManageMessagesPermission
        ).ShouldBe(0UL);
        this.Guild.ChannelPermissionsOf(this.Guild.Owner, this.Guild.Announcements)
            .ShouldBe(FakeGuild.AllPermissions);
        this.Guild.ChannelPermissionsOf(this.Guild.Admin, this.Guild.Private)
            .ShouldBe(FakeGuild.AllPermissions);
    }

    /// <summary>The channel overwrite is enough for /Warn.</summary>
    [Fact]
    public async Task Warn_WithManageMessagesOnlyInTheChannel_IsAllowed()
    {
        var reply = await this.WarnAsync(this.Guild.General);

        reply
            .Embed?["author"]?["name"]?.GetValue<string>()
            .ShouldBe("Warn", reply.Message.ToJsonString());
        (await database.Rows.SingleSinAsync()).SinType.ShouldBe(SinType.Warn);
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     Outside #general Discord hides /Warn and /Purge from <c>user1</c>, as <c>default_member_permissions</c> is
    ///     resolved per channel. The bot does not check the member's side of <c>RequirePermissions</c> for slash
    ///     commands, so an interaction that got through anyway would run. Checks both: the registration that does the
    ///     refusing, and that the bot does not refuse again.
    /// </summary>
    [Theory]
    [InlineData("warn")]
    [InlineData("purge")]
    public async Task OutsideTheChannel_DiscordHidesTheCommand_AndTheBotDoesNotCheckAgain(
        string command
    )
    {
        this._bot.Rest.RegisteredCommands[command]["default_member_permissions"]!
            .ToString()
            .ShouldBe(FakeGuild.ManageMessagesPermission.ToString(CultureInfo.InvariantCulture));

        var reply =
            command == "warn"
                ? await this.WarnAsync(this.Guild.Announcements)
                : await this.PurgeAllAsync(this.Guild.Announcements, this.Guild.User1);

        reply.Description.ShouldNotBe(PermissionError, reply.Message.ToJsonString());
    }

    /// <summary>A thread inherits its parent's overwrites, so /Warn works in a thread under #general.</summary>
    [Fact]
    public async Task Warn_InAThreadUnderTheChannel_IsAllowed()
    {
        var reply = await this.WarnAsync(this.Guild.PublicThread);

        reply
            .Embed?["author"]?["name"]?.GetValue<string>()
            .ShouldBe("Warn", reply.Message.ToJsonString());
    }

    [Fact]
    public async Task PurgeAll_WithManageMessagesOnlyInTheChannel_Runs()
    {
        var reply = await this.PurgeAllAsync(this.Guild.General, this.Guild.User1);

        reply.Description.ShouldNotBe(PermissionError, reply.Message.ToJsonString());
        reply.Description.ShouldNotBe(BotPermissionError);
    }

    /// <summary><c>/Lock</c> and <c>/Unlock</c> both run from #general on the channel-level overwrite.</summary>
    [Fact]
    public async Task LockAndUnlock_WithManageMessagesOnlyInTheChannel_Work()
    {
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                this.Guild.General,
                "lock",
                this.Guild.User1,
                SlashOption.String("duration", "2m")
            )
        )
            .Embed?["author"]?["name"]?.GetValue<string>()
            .ShouldBe("Lock");

        (
            await this._bot.RunSlashCommandAndWaitAsync(
                this.Guild.General,
                "unlock",
                this.Guild.User1
            )
        )
            .Embed?["author"]?["name"]?.GetValue<string>()
            .ShouldBe("Unlock");
    }

    /// <summary>
    ///     The <c>RequireUserGuildPermissions</c> commands read guild-level permissions, so the channel
    ///     overwrite in #general does not let <c>user1</c> run them there.
    /// </summary>
    [Theory]
    [InlineData("mute")]
    [InlineData("ban")]
    [InlineData("pardon")]
    [InlineData("user_info")]
    [InlineData("award")]
    [InlineData("publish")]
    public async Task GuildLevelCommands_IgnoreTheChannelOverwrite(string command)
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        var user = SlashOption.User("user", this.Guild.Moderator);
        SlashOption[] options = command switch
        {
            "mute" => [user, SlashOption.String("duration", "1h")],
            "pardon" => [SlashOption.Integer("sin_id", 1), SlashOption.String("reason", "x")],
            "award" => [user, SlashOption.Integer("xp", 5)],
            "publish" => [SlashOption.Subcommand("ban", SlashOption.Integer("sin_id", 1))],
            _ => [user],
        };

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            this.Guild.General,
            command,
            this.Guild.User1,
            options
        );

        reply.Description.ShouldBe(PermissionError);
        reply.IsEphemeral.ShouldBeTrue();
        (await database.Rows.CountsAsync()).Sins.ShouldBe(0);
    }

    /// <summary>The owner holds no role, yet Discord gives the owner every permission in every channel.</summary>
    [Fact]
    public async Task Owner_WithoutRoles_RunsTheChannelCheckedCommands()
    {
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                this.Guild.Announcements,
                "warn",
                this.Guild.Owner,
                SlashOption.User("user", this.Guild.User1),
                SlashOption.String("reason", "x")
            )
        )
            .Embed?["author"]?["name"]?.GetValue<string>()
            .ShouldBe("Warn");
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                this.Guild.ModLog,
                "lock",
                this.Guild.Owner,
                SlashOption.String("duration", "2m")
            )
        )
            .Embed?["author"]?["name"]?.GetValue<string>()
            .ShouldBe("Lock");
        var purge = await this.PurgeAllAsync(this.Guild.Announcements, this.Guild.Owner);
        purge.Description.ShouldNotBe(PermissionError);
        purge.Description.ShouldNotBe(BotPermissionError);
    }

    /// <summary>
    ///     With both a missing permission and the module off, the reply is the permission alone.
    /// </summary>
    [Fact]
    public async Task MissingPermissionAndModuleOff_ShowsThePermission()
    {
        await this._bot.SetModuleAsync(Module.Moderation, false);

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "mutes",
            this.Guild.User1,
            SlashOption.Subcommand("view")
        );

        reply.Description.ShouldBe(PermissionError);
        reply.IsEphemeral.ShouldBeTrue();
    }

    /// <summary>
    ///     The bot has Manage Messages in the guild, but an overwrite on its role takes it
    ///     away in #news. <c>RequirePermissions</c> reads <c>app_permissions</c> for the channel, so /Purge is refused
    ///     there and still runs in #general.
    /// </summary>
    [Fact]
    public async Task BotPermissionDeniedInTheChannel_IsRefusedThere_ButNotElsewhere()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
        {
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
                | FakeGuild.ManageMessagesPermission;
            guild.SetOverwrite(
                guild.Announcements.Id,
                guild.BotRoleId,
                0,
                0,
                FakeGuild.ManageMessagesPermission
            );
        });

        (await this.PurgeAllAsync(this.Guild.Announcements, this.Guild.Admin)).Description.ShouldBe(
            BotPermissionError
        );
        (await this.PurgeAllAsync(this.Guild.General, this.Guild.Admin)).Description.ShouldNotBe(
            BotPermissionError
        );
    }

    /// <summary>
    ///     <c>/Unlock</c> needs Manage Roles as <c>/Lock</c> does, so the gate refuses it before Discord is asked.
    /// </summary>
    [Fact]
    public async Task Unlock_WithoutManageRoles_IsRefusedByTheGate()
    {
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                this.Guild.General,
                "lock",
                this.Guild.Moderator,
                SlashOption.String("duration", "5m")
            )
        )
            .Embed?["author"]?["name"]?.GetValue<string>()
            .ShouldBe("Lock");
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
                | FakeGuild.ManageChannelsPermission
                | FakeGuild.ManageMessagesPermission
        );
        await this._bot.ConfigureModerationAsync();

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            this.Guild.General,
            "unlock",
            this.Guild.Moderator
        );

        reply.Description.ShouldBe(BotPermissionError);
    }

    /// <summary><c>/Commands Stats</c> and <c>/Commands Leaderboard</c> are open to any member, unlike Learn.</summary>
    [Theory]
    [InlineData("stats")]
    [InlineData("leaderboard")]
    public async Task CommandsStatsAndLeaderboard_AreOpenToAnyMember(string subcommand)
    {
        await this._bot.SetModuleAsync(Module.Commands, true);

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            this.Guild.Announcements,
            "commands",
            this.Guild.User1,
            subcommand == "stats"
                ? SlashOption.Subcommand("stats", SlashOption.String("name", "hello"))
                : SlashOption.Subcommand("leaderboard")
        );

        reply.Description.ShouldNotBe(PermissionError, reply.Message.ToJsonString());
        reply.Description.ShouldNotBe(ModuleDisabledError);
    }

    /// <summary>A role holding only Manage Messages is enough for /Warn anywhere.</summary>
    [Fact]
    public async Task Warn_ByAMemberWithOnlyManageMessages_IsAllowed()
    {
        var roleId = this.Guild.AddRole("Helper", FakeGuild.ManageMessagesPermission);
        this.Guild.SetRoles(this.Guild.User1, roleId);

        var reply = await this.WarnAsync(this.Guild.Announcements);

        reply
            .Embed?["author"]?["name"]?.GetValue<string>()
            .ShouldBe("Warn", reply.Message.ToJsonString());
        (await database.Rows.SingleSinAsync()).UserId.ShouldBe(new UserId(this.Guild.Moderator.Id));
    }

    /// <summary>
    ///     The spam filter exempts members with Manage Channels in the guild. An allow overwrite on one channel
    ///     is not enough, so <c>user1</c> is still muted for spamming there.
    /// </summary>
    [Fact]
    public async Task Spam_ByAMemberWithManageChannelsOnlyInTheChannel_IsStillMuted()
    {
        await this._bot.SetModuleAsync(Module.AntiSpam, true);
        var muteRoleId = this._bot.Rest.CreateRole("Muted");
        await this._bot.SetMuteRoleAsync(muteRoleId);
        this.Guild.SetOverwrite(
            this.Guild.General.Id,
            this.Guild.User1.Id,
            MemberOverwrite,
            FakeGuild.ManageMessagesPermission | FakeGuild.ManageChannelsPermission,
            0
        );
        this._bot.Gateway.Dispatch("CHANNEL_UPDATE", this.Guild.ChannelJson(this.Guild.General));
        await this._bot.SettleAsync();
        (
            this.Guild.ChannelPermissionsOf(this.Guild.User1, this.Guild.General)
            & FakeGuild.ManageChannelsPermission
        ).ShouldNotBe(0UL);

        for (var i = 0; i < 6; i++)
        {
            this._bot.SendMessage(this.Guild.User1, this.Guild.General, "buy cheap gold now");
            await Task.Delay(TimeSpan.FromMilliseconds(30), TestContext.Current.CancellationToken);
        }

        await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Put
            && request.Path
                == $"guilds/{this.Guild.Id}/members/{this.Guild.User1.Id}/roles/{muteRoleId}"
        );
        await GrimoireTestBot.EventuallyAsync(
            async () => (await database.Rows.SinsAsync()).Count(sin => sin.SinType == SinType.Mute),
            count => count > 0
        );
    }

    private Task<FakeReply> WarnAsync(FakeChannel channel) =>
        this._bot.RunSlashCommandAndWaitAsync(
            channel,
            "warn",
            this.Guild.User1,
            SlashOption.User("user", this.Guild.Moderator),
            SlashOption.String("reason", "x")
        );

    private Task<FakeReply> PurgeAllAsync(FakeChannel channel, FakeUser invoker) =>
        this._bot.RunSlashCommandAndWaitAsync(
            channel,
            "purge",
            invoker,
            SlashOption.Subcommand("all", SlashOption.Integer("count", 1))
        );
}
