// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     <c>/Mutes</c> View, Set and Create. Create replies privately once, with Fix's report; Fix itself is in
///     <c>DiagnosticsFixTests</c>.
/// </summary>
[Collection(TestCollections.Moderation)]
public sealed class MuteAdminTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string FixFile = "diagnostics-fix.md";
    private const string PermissionError =
        "You do not have the required permissions to use this command.";
    private const ulong SendMessages = 1UL << 11;
    private const ulong SendTtsMessages = 1UL << 12;
    private const ulong AddReactions = 1UL << 6;
    private const ulong SendMessagesInThreads = 1UL << 38;
    private const ulong Connect = 1UL << 20;
    private const ulong Speak = 1UL << 21;
    private const ulong TextLock =
        SendMessages | SendMessagesInThreads | SendTtsMessages | AddReactions;
    private const ulong VoiceMute = Connect | Speak | SendMessages | SendTtsMessages | AddReactions;

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    [Fact]
    public async Task View_WithNothingConfigured_ShowsNoneForBoth_Ephemerally()
    {
        var reply = await this.MutesAsync(this.Guild.Admin, "view");

        reply.IsEphemeral.ShouldBeTrue();
        reply.Description.ShouldBe("**Mute role:** Off\n\n**Muted members**\nNone");
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>The gate is Manage Guild, with owner and Administrator bypasses.</summary>
    [Theory]
    [InlineData("mod", "view", false)]
    [InlineData("mod", "set", false)]
    [InlineData("owner", "view", true)]
    [InlineData("admin", "view", true)]
    public async Task Mutes_NeedsManageGuild(string who, string subcommand, bool allowed)
    {
        var user = who switch
        {
            "owner" => this.Guild.Owner,
            "admin" => this.Guild.Admin,
            _ => this.Guild.Moderator,
        };
        var roleId = this._bot.Rest.CreateRole("Muted");

        var reply =
            subcommand == "set"
                ? await this._bot.RunSlashCommandAndWaitAsync(
                    "mutes",
                    user,
                    SlashOption.Subcommand("set", SlashOption.Role("role", roleId))
                )
                : await this.MutesAsync(user, subcommand);

        (reply.Description == PermissionError).ShouldBe(!allowed);
        if (!allowed)
            (await this._bot.MuteRoleAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task Mutes_WithModerationDisabled_IsRefused()
    {
        await this._bot.SetModuleAsync(Module.Moderation, false);

        (await this.MutesAsync(this.Guild.Admin, "view")).Description.ShouldBe(
            "This module is disabled in this server."
        );
    }

    [Fact]
    public async Task View_ShowsTheConfiguredRole()
    {
        var roleId = this._bot.Rest.CreateRole("Muted");
        await this._bot.SetMuteRoleAsync(roleId);

        MuteRoleLine(await this.MutesAsync(this.Guild.Admin, "view"))
            .ShouldBe($"**Mute role:** <@&{roleId}>");
    }

    /// <summary>A configured role Discord doesn't have shows as a deleted role, with its id.</summary>
    [Fact]
    public async Task View_WithTheConfiguredRoleDeleted_ShowsItAsDeleted()
    {
        const ulong gone = 1_100_000_000_000_099_999;
        await this._bot.SetMuteRoleAsync(gone);

        MuteRoleLine(await this.MutesAsync(this.Guild.Admin, "view"))
            .ShouldBe($"**Mute role:** deleted role (`{gone}`)");
    }

    /// <summary>An active mute is listed.</summary>
    [Fact]
    public async Task View_ListsMutedMembers()
    {
        await this._bot.SeedActiveMuteAsync(
            this.GuildId,
            new UserId(this.Guild.User1.Id),
            new ModeratorId(this.Guild.Moderator.Id),
            new RoleId(1)
        );

        (await this.MutesAsync(this.Guild.Admin, "view"))
            .Description.ShouldNotBeNull()
            .ShouldContain($"{this.Guild.User1.Mention} · ends <t:");
    }

    /// <summary>A mute past its end time is only waiting for the expiry task.</summary>
    [Fact]
    public async Task View_LeavesOutExpiredMutes()
    {
        await this.RecordMuteAsync(this.Guild.User1.Id, true);

        (await this.MutesAsync(this.Guild.Admin, "view"))
            .Description.ShouldNotBeNull()
            .ShouldEndWith("**Muted members**\nNone");
    }

    /// <summary>Someone who left is still muted, and comes back muted.</summary>
    [Fact]
    public async Task View_ShowsMembersWhoLeft()
    {
        const ulong left = 1_100_000_000_000_000_096;
        await this.RecordMuteAsync(left);

        (await this.MutesAsync(this.Guild.Admin, "view"))
            .Description.ShouldNotBeNull()
            .ShouldMatch(
                $@"\*\*Muted members\*\*\n<@{left}> · ends <t:\d+:R> \(left the server\)\n?$"
            );
    }

    /// <summary>A long list starts with the mute role, and the rest follows privately.</summary>
    [Fact]
    public async Task View_PagesALongList()
    {
        foreach (var id in Enumerable.Range(0, 200))
            await this.RecordMuteAsync(1_100_000_000_000_010_000 + (ulong)id);

        var interaction = this._bot.RunSlashCommand(
            "mutes",
            this.Guild.Admin,
            SlashOption.Subcommand("view")
        );
        var followUp = await this._bot.Rest.WaitForRequestAsync(interaction.IsFollowup);

        var first = this._bot.ResponseMessageOf(interaction).ShouldNotBeNull();
        first["embeds"]![0]!["description"]!
            .GetValue<string>()
            .ShouldStartWith("**Mute role:** Off\n");
        ((followUp.Json!["flags"]!.GetValue<int>() & (1 << 6)) != 0).ShouldBeTrue(
            "the follow-ups are private"
        );
    }

    private Task RecordMuteAsync(ulong userId, bool expired = false) =>
        database.Rows.SeedActiveMuteAsync(
            this.GuildId,
            new UserId(userId),
            new ModeratorId(this.Guild.Moderator.Id),
            DateTimeOffset.UtcNow.AddMinutes(-10),
            expired ? 9 : 20,
            new RoleId(this.Guild.Id)
        );

    [Fact]
    public async Task Set_SavesTheRoleAndLogsIt()
    {
        var roleId = this._bot.Rest.CreateRole("Muted");

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "mutes",
            this.Guild.Admin,
            SlashOption.Subcommand("set", SlashOption.Role("role", roleId))
        );

        reply.Description.ShouldBe(
            $"Will now use <@&{roleId}> for muting members. Run `/Diagnostics Fix` so it's denied in every channel."
        );
        (await this._bot.MuteRoleAsync()).ShouldBe(new RoleId(roleId));
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} set the mute role to <@&{roleId}>."
        );
    }

    /// <summary>A role the bot can't give to anyone is refused. Run by the owner, whom only the bot's checks stop.</summary>
    [Theory]
    [InlineData("everyone", "@everyone can't be the mute role.")]
    [InlineData("higher", null)]
    public async Task Set_RefusesARoleTheBotCannotUse(string which, string? expected)
    {
        var roleId = which == "everyone" ? this.Guild.Id : this.Guild.HigherRoleId;

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "mutes",
            this.Guild.Owner,
            SlashOption.Subcommand("set", SlashOption.Role("role", roleId))
        );

        reply.Description.ShouldBe(
            expected
                ?? $"<@&{roleId}> is at or above my highest role, so I couldn't give it to anyone."
        );
        reply.IsEphemeral.ShouldBeTrue();
        (await this._bot.MuteRoleAsync()).ShouldBeNull();
    }

    /// <summary>A member with Manage Server but not Manage Roles can't make a role above them the mute role.</summary>
    [Fact]
    public async Task Set_ByAMemberWithoutManageRoles_IsRefused()
    {
        this.Guild.SetRoles(this.Guild.User1, this.Guild.ManagerRoleId);

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "mutes",
            this.Guild.User1,
            SlashOption.Subcommand("set", SlashOption.Role("role", this.Guild.AdminRoleId))
        );

        reply.Description.ShouldBe(
            $"You need **Manage Roles** to choose a role I give out, such as <@&{this.Guild.AdminRoleId}>."
        );
        reply.IsEphemeral.ShouldBeTrue();
        (await this._bot.MuteRoleAsync()).ShouldBeNull();
    }

    /// <summary>Every subcommand needs the bot to hold Manage Roles.</summary>
    [Theory]
    [InlineData("set")]
    [InlineData("create")]
    public async Task WhenTheBotLacksManageRoles_IsRefused(string subcommand)
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
        );
        await this._bot.ConfigureModerationAsync();
        var roleId = this._bot.Rest.CreateRole("Muted");

        var reply =
            subcommand == "set"
                ? await this._bot.RunSlashCommandAndWaitAsync(
                    "mutes",
                    this.Guild.Admin,
                    SlashOption.Subcommand("set", SlashOption.Role("role", roleId))
                )
                : await this.MutesAsync(this.Guild.Admin, "create");

        reply.Description.ShouldBe(
            "The bot did not have the needed permissions to execute this command."
        );
        (await this._bot.MuteRoleAsync()).ShouldBeNull();
        this._bot.Rest.Requests.Count(request =>
                request.Method == HttpMethod.Post
                && request.Path.EndsWith("/roles", StringComparison.Ordinal)
            )
            .ShouldBe(0);
    }

    /// <summary>
    ///     The role, created with no permissions, the setting, the overwrites on each channel type, the log, and one
    ///     private reply with Fix's report.
    /// </summary>
    [Fact]
    public async Task Create_MakesTheRole_SavesIt_DeniesEachChannel_AndReplies()
    {
        var interaction = this._bot.RunSlashCommand(
            "mutes",
            this.Guild.Admin,
            SlashOption.Subcommand("create")
        );

        var reply = await FakeReply.WaitForFinalAsync(this._bot.Rest, interaction, request =>
            request.Files.ContainsKey(FixFile)
        );
        var roleId = (await this._bot.MuteRoleAsync())!.Value.Value;

        reply.IsEphemeral.ShouldBeTrue();
        reply.Embed!["title"]!.GetValue<string>().ShouldBe("Mute role");
        reply.Description.ShouldStartWith(
            $"Created <@&{roleId}> and saved it as the mute role.\n\nI updated "
        );
        var created = this
            ._bot.Rest.Requests.Single(request =>
                request.Method == HttpMethod.Post
                && request.Path.EndsWith("/roles", StringComparison.Ordinal)
            )
            .Json!;
        created["name"]!.GetValue<string>().ShouldBe("Muted");
        (created["permissions"]?.ToString() ?? "0").ShouldBe("0");
        this._bot.Rest.Requests.Any(interaction.IsFollowup).ShouldBeFalse();

        foreach (
            var channel in new[]
            {
                this.Guild.General,
                this.Guild.ModLog,
                this.Guild.Forum,
                this.Guild.Private,
                this.Guild.Category,
            }
        )
            ((this.Guild.OverwriteOf(channel.Id, roleId)?.Deny ?? 0) & TextLock).ShouldBe(
                TextLock,
                channel.Name
            );
        foreach (var channel in new[] { this.Guild.Voice, this.Guild.Stage })
            ((this.Guild.OverwriteOf(channel.Id, roleId)?.Deny ?? 0) & VoiceMute).ShouldBe(
                VoiceMute,
                channel.Name
            );
        this.Guild.OverwriteOf(this.Guild.PublicThread.Id, roleId)
            .ShouldBeNull("threads inherit from their parent");

        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>()
            == $"<@{this.Guild.Admin.Id}> created <@&{roleId}> to use as the mute role."
        );
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A channel the bot can't see isn't written; the report lists it as a fix by hand.</summary>
    [Fact]
    public async Task Create_ListsAChannelTheBotCannotSee_AsAHandFix()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
                | FakeGuild.ManageRolesPermission
        );
        await this._bot.ConfigureModerationAsync();
        var interaction = this._bot.RunSlashCommand(
            "mutes",
            this.Guild.Admin,
            SlashOption.Subcommand("create")
        );

        await FakeReply.WaitForFinalAsync(this._bot.Rest, interaction, request =>
            request.Files.ContainsKey(FixFile)
        );

        var report = this._bot.Rest.Requests.Last(interaction.IsOriginalResponseEdit).Files[
            FixFile
        ];
        report.ShouldContain($"#{this.Guild.Private.Name}");
        this._bot.Rest.Requests.ShouldNotContain(request =>
            request.Method == HttpMethod.Put
            && request.Path.StartsWith(
                $"channels/{this.Guild.Private.Id}/permissions/",
                StringComparison.Ordinal
            )
        );
        (await this._bot.MuteRoleAsync()).ShouldNotBeNull();
    }

    /// <summary>A second Create keeps the configured role, creates nothing, and points at Fix.</summary>
    [Fact]
    public async Task Create_WithARoleAlreadyConfigured_KeepsItAndPointsAtFix()
    {
        var roleId = this._bot.Rest.CreateRole("Muted");
        await this._bot.SetMuteRoleAsync(roleId);
        var rolesCreated = this.RolesCreated();

        var interaction = this._bot.RunSlashCommand(
            "mutes",
            this.Guild.Admin,
            SlashOption.Subcommand("create")
        );
        var refusal = await this._bot.Rest.WaitForRequestAsync(
            interaction.IsFollowup,
            TimeSpan.FromSeconds(15)
        );

        refusal.Json!["embeds"]![0]!["description"]!
            .GetValue<string>()
            .ShouldBe(
                $"<@&{roleId}> is already the mute role. Run `/Diagnostics Fix` to update its permissions, or `/Mutes Set` to choose another."
            );
        (await this._bot.MuteRoleAsync()).ShouldBe(new RoleId(roleId));
        this.RolesCreated().ShouldBe(rolesCreated);
    }

    private int RolesCreated() =>
        this._bot.Rest.Requests.Count(request =>
            request.Method == HttpMethod.Post
            && request.Path.EndsWith("/roles", StringComparison.Ordinal)
        );

    private Task<FakeReply> MutesAsync(FakeUser user, string subcommand) =>
        this._bot.RunSlashCommandAndWaitAsync("mutes", user, SlashOption.Subcommand(subcommand));

    private static string MuteRoleLine(FakeReply reply) =>
        reply.Description.ShouldNotBeNull().Split('\n')[0];
}
