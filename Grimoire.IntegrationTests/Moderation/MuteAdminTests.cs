// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.FakeDiscord;
using LanguageExt;
using Microsoft.Extensions.DependencyInjection;

using Grimoire.IntegrationTests.Database.SettingsLayer;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     <c>/Mutes</c> View, Set and Create. Create replies privately once, with Fix's report; Fix itself is in
///     <c>DiagnosticsFixTests</c>.
/// </summary>
[Collection(TestCollections.Moderation)]
public sealed class MuteAdminTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string FixFile = "diagnostics-fix.md";
    private const string PermissionError = "You do not have the required permissions to use this command.";
    private const ulong SendMessages = 1UL << 11;
    private const ulong SendTtsMessages = 1UL << 12;
    private const ulong AddReactions = 1UL << 6;
    private const ulong SendMessagesInThreads = 1UL << 38;
    private const ulong Connect = 1UL << 20;
    private const ulong Speak = 1UL << 21;
    private const ulong TextLock = SendMessages | SendMessagesInThreads | SendTtsMessages | AddReactions;
    private const ulong VoiceMute = Connect | Speak | SendMessages | SendTtsMessages | AddReactions;

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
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
        Field(reply.Embed!, "Mute Role").ShouldBe("None");
        reply.Description.ShouldBe("**Muted Users**\nNone");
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
        var user = who switch { "owner" => this.Guild.Owner, "admin" => this.Guild.Admin, _ => this.Guild.Moderator };
        var roleId = this._bot.Rest.CreateRole("Muted");

        var reply = subcommand == "set"
            ? await this._bot.RunSlashCommandAndWaitAsync("mutes", user, SlashOption.Subcommand("set", SlashOption.Role("role", roleId)))
            : await this.MutesAsync(user, subcommand);

        (reply.Description == PermissionError).ShouldBe(!allowed);
        if (!allowed)
            (await this.Settings.GetConfiguredMuteRole(this.GuildId, TestContext.Current.CancellationToken)).ShouldSucceed().IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task Mutes_WithModerationDisabled_IsRefused()
    {
        await this._bot.SetModuleAsync(Module.Moderation, false);

        (await this.MutesAsync(this.Guild.Admin, "view")).Description.ShouldBe("This module is disabled in this server.");
    }

    [Fact]
    public async Task View_ShowsTheConfiguredRole()
    {
        var roleId = this._bot.Rest.CreateRole("Muted");
        (await this.Settings.SetMuteRole(this.GuildId, new ModeratorId(this.Guild.Owner.Id), new RoleId(roleId), TestContext.Current.CancellationToken)).ShouldBeSaved();

        Field((await this.MutesAsync(this.Guild.Admin, "view")).Embed!, "Mute Role").ShouldBe($"<@&{roleId}>");
    }

    /// <summary>A configured role deleted in Discord shows as None.</summary>
    [Fact]
    public async Task View_WithTheConfiguredRoleDeleted_ShowsNone()
    {
        var roleId = this._bot.Rest.CreateRole("Muted");
        (await this.Settings.SetMuteRole(this.GuildId, new ModeratorId(this.Guild.Owner.Id), new RoleId(roleId), TestContext.Current.CancellationToken)).ShouldBeSaved();
        this._bot.Rest.DeleteRole(roleId);

        var mutesRole = await GrimoireTestBot.EventuallyAsync(
            async () => Field((await this.MutesAsync(this.Guild.Admin, "view")).Embed!, "Mute Role"), value => value == "None");
        mutesRole.ShouldBe("None");
    }

    /// <summary>An active mute is listed.</summary>
    [Fact]
    public async Task View_ListsMutedMembers()
    {
        await this._bot.SeedActiveMuteAsync(this.GuildId, new UserId(this.Guild.User1.Id), new ModeratorId(this.Guild.Moderator.Id), new RoleId(1));

        (await this.MutesAsync(this.Guild.Admin, "view")).Description.ShouldBe($"**Muted Users**\n{this.Guild.User1.MemberMention}");
    }

    /// <summary>A mute past its end time is only waiting for the expiry task.</summary>
    [Fact]
    public async Task View_LeavesOutExpiredMutes()
    {
        await this.RecordMuteAsync(this.Guild.User1.Id, expired: true);

        (await this.MutesAsync(this.Guild.Admin, "view")).Description.ShouldBe("**Muted Users**\nNone");
    }

    /// <summary>Someone who left is still muted, and comes back muted.</summary>
    [Fact]
    public async Task View_ShowsMembersWhoLeftById()
    {
        const ulong left = 1_100_000_000_000_000_096;
        await this.RecordMuteAsync(left);

        (await this.MutesAsync(this.Guild.Admin, "view")).Description.ShouldBe($"**Muted Users**\n`{left}` (left the server)");
    }

    /// <summary>A long list is paged, with every user listed.</summary>
    [Fact]
    public async Task View_PagesALongList()
    {
        foreach (var id in Enumerable.Range(0, 200))
            await this.RecordMuteAsync(1_100_000_000_000_010_000 + (ulong)id);

        var reply = await this.MutesAsync(this.Guild.Admin, "view");

        reply.Description.ShouldNotBeNull().Length.ShouldBeLessThanOrEqualTo(4096);
        reply.Embed!["footer"]!["text"]!.GetValue<string>().ShouldStartWith("Page 1 of ");
        Field(reply.Embed!, "Mute Role").ShouldNotBeNull();
        reply.IsEphemeral.ShouldBeTrue();
    }

    private async Task RecordMuteAsync(ulong userId, bool expired = false)
    {
        var now = DateTimeOffset.UtcNow;
        var mute = SettingsRows.Mute(new UserId(userId), this.GuildId, new ModeratorId(this.Guild.Moderator.Id), new SinId((long)userId),
            now.AddMinutes(-10), expired ? now.AddMinutes(-1) : now.AddMinutes(10), null);
        await using var settingsContext = database.CreateSettingsDbContext();
        settingsContext.Mutes.Add(mute);
        await settingsContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Set_SavesTheRoleAndLogsIt()
    {
        var roleId = this._bot.Rest.CreateRole("Muted");

        var reply = await this._bot.RunSlashCommandAndWaitAsync("mutes", this.Guild.Admin,
            SlashOption.Subcommand("set", SlashOption.Role("role", roleId)));

        reply.Description.ShouldBe($"Will now use role <@&{roleId}> for muting users. Run `/Diagnostics Fix` so it's denied in every channel.");
        (await this.Settings.GetConfiguredMuteRole(this.GuildId, TestContext.Current.CancellationToken)).ShouldSucceed().ShouldBe(new RoleId(roleId));
        await this._bot.WaitForModLogEmbedAsync(embed => embed["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.MemberMention} updated the mute role to <@&{roleId}>");
    }

    /// <summary>A role the bot can't give to anyone is refused.</summary>
    [Theory]
    [InlineData("everyone", "@everyone can't be the mute role.")]
    [InlineData("higher", null)]
    public async Task Set_RefusesARoleTheBotCannotUse(string which, string? expected)
    {
        var roleId = which == "everyone" ? this.Guild.Id : this.Guild.HigherRoleId;

        var reply = await this._bot.RunSlashCommandAndWaitAsync("mutes", this.Guild.Admin, SlashOption.Subcommand("set", SlashOption.Role("role", roleId)));

        reply.Description.ShouldBe(expected ?? $"<@&{roleId}> is at or above my highest role, so I couldn't give it to anyone.");
        reply.IsEphemeral.ShouldBeTrue();
        (await this.Settings.GetConfiguredMuteRole(this.GuildId, TestContext.Current.CancellationToken)).ShouldSucceed().IsNone.ShouldBeTrue();
    }

    /// <summary>Every subcommand needs the bot to hold Manage Roles.</summary>
    [Theory]
    [InlineData("set")]
    [InlineData("create")]
    public async Task WhenTheBotLacksManageRoles_IsRefused(string subcommand)
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild => guild.BotPermissions =
            FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission | FakeGuild.EmbedLinksPermission);
        await this._bot.ConfigureModerationAsync();
        var roleId = this._bot.Rest.CreateRole("Muted");

        var reply = subcommand == "set"
            ? await this._bot.RunSlashCommandAndWaitAsync("mutes", this.Guild.Admin, SlashOption.Subcommand("set", SlashOption.Role("role", roleId)))
            : await this.MutesAsync(this.Guild.Admin, "create");

        reply.Description.ShouldBe("The bot did not have the needed permissions to execute this command.");
        (await this.Settings.GetConfiguredMuteRole(this.GuildId, TestContext.Current.CancellationToken)).ShouldSucceed().IsNone.ShouldBeTrue();
        this._bot.Rest.Requests.Count(request => request.Method == HttpMethod.Post && request.Path.EndsWith("/roles", StringComparison.Ordinal))
            .ShouldBe(0);
    }

    /// <summary>
    ///     The role, created with no permissions, the setting, the overwrites on each channel type, the log, and one
    ///     private reply with Fix's report.
    /// </summary>
    [Fact]
    public async Task Create_MakesTheRole_SavesIt_DeniesEachChannel_AndReplies()
    {
        var interaction = this._bot.RunSlashCommand("mutes", this.Guild.Admin, SlashOption.Subcommand("create"));

        var reply = await FakeReply.WaitForFinalAsync(this._bot.Rest, interaction,
            request => request.Files.ContainsKey(FixFile));
        var roleId = (await this.Settings.GetConfiguredMuteRole(this.GuildId, TestContext.Current.CancellationToken)).ShouldSucceed().ToNullable()!.Value.Value;

        reply.IsEphemeral.ShouldBeTrue();
        reply.Embed!["title"]!.GetValue<string>().ShouldBe("Mute role");
        reply.Description.ShouldStartWith($"Created <@&{roleId}> and saved it as the mute role.\n\nI updated ");
        var created = this._bot.Rest.Requests.Single(request => request.Method == HttpMethod.Post && request.Path.EndsWith("/roles", StringComparison.Ordinal)).Json!;
        created["name"]!.GetValue<string>().ShouldBe("Muted");
        (created["permissions"]?.ToString() ?? "0").ShouldBe("0");
        this._bot.Rest.Requests.Any(interaction.IsFollowup).ShouldBeFalse();

        foreach (var channel in new[] { this.Guild.General, this.Guild.ModLog, this.Guild.Forum, this.Guild.Private, this.Guild.Category })
            ((this.Guild.OverwriteOf(channel.Id, roleId)?.Deny ?? 0) & TextLock).ShouldBe(TextLock, channel.Name);
        foreach (var channel in new[] { this.Guild.Voice, this.Guild.Stage })
            ((this.Guild.OverwriteOf(channel.Id, roleId)?.Deny ?? 0) & VoiceMute).ShouldBe(VoiceMute, channel.Name);
        this.Guild.OverwriteOf(this.Guild.PublicThread.Id, roleId).ShouldBeNull("threads inherit from their parent");

        await this._bot.WaitForModLogEmbedAsync(embed => embed["description"]?.GetValue<string>()
            == $"<@{this.Guild.Admin.Id}> created <@&{roleId}> to use as the mute role.");
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A channel the bot can't see isn't written; the report lists it as a fix by hand.</summary>
    [Fact]
    public async Task Create_ListsAChannelTheBotCannotSee_AsAHandFix()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild => guild.BotPermissions =
            FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission | FakeGuild.EmbedLinksPermission
            | FakeGuild.ManageRolesPermission);
        await this._bot.ConfigureModerationAsync();
        var interaction = this._bot.RunSlashCommand("mutes", this.Guild.Admin, SlashOption.Subcommand("create"));

        await FakeReply.WaitForFinalAsync(this._bot.Rest, interaction, request => request.Files.ContainsKey(FixFile));

        var report = this._bot.Rest.Requests.Last(interaction.IsOriginalResponseEdit).Files[FixFile];
        report.ShouldContain($"#{this.Guild.Private.Name}");
        this._bot.Rest.Requests.ShouldNotContain(request => request.Method == HttpMethod.Put
                                                            && request.Path.StartsWith($"channels/{this.Guild.Private.Id}/permissions/", StringComparison.Ordinal));
        (await this.Settings.GetConfiguredMuteRole(this.GuildId, TestContext.Current.CancellationToken)).ShouldSucceed().IsSome.ShouldBeTrue();
    }

    /// <summary>A second Create keeps the configured role, creates nothing, and points at Fix.</summary>
    [Fact]
    public async Task Create_WithARoleAlreadyConfigured_KeepsItAndPointsAtFix()
    {
        var roleId = this._bot.Rest.CreateRole("Muted");
        (await this.Settings.SetMuteRole(this.GuildId, new ModeratorId(this.Guild.Owner.Id), new RoleId(roleId), TestContext.Current.CancellationToken)).ShouldBeSaved();
        var rolesCreated = this.RolesCreated();

        var interaction = this._bot.RunSlashCommand("mutes", this.Guild.Admin, SlashOption.Subcommand("create"));
        var refusal = await this._bot.Rest.WaitForRequestAsync(interaction.IsFollowup, TimeSpan.FromSeconds(15));

        refusal.Json!["embeds"]![0]!["description"]!.GetValue<string>().ShouldBe($"<@&{roleId}> is already the mute role. Run `/Diagnostics Fix` to update its permissions, or `/Mutes Set` to choose another.");
        (await this.Settings.GetConfiguredMuteRole(this.GuildId, TestContext.Current.CancellationToken)).ShouldSucceed().ShouldBe(new RoleId(roleId));
        this.RolesCreated().ShouldBe(rolesCreated);
    }

    private int RolesCreated()
        => this._bot.Rest.Requests.Count(request => request.Method == HttpMethod.Post && request.Path.EndsWith("/roles", StringComparison.Ordinal));

    private Task<FakeReply> MutesAsync(FakeUser user, string subcommand)
        => this._bot.RunSlashCommandAndWaitAsync("mutes", user, SlashOption.Subcommand(subcommand));

    private static string Field(JsonNode embed, string name)
        => embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)!["value"]!.GetValue<string>();
}
