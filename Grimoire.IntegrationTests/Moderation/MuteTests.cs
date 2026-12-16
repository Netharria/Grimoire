// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     <c>/Mute</c> and <c>/Unmute</c> against the real host: the smoke tests, registration, DSharpPlus's checks,
///     and what only the live edge shows (Discord's 403s, a user outside the server, text). The
///     rules are unit-tested in <c>MuteMemberTests</c> and <c>UnmuteMemberTests</c>. Expiry and rejoining are in
///     <c>MuteExpiryTests</c>, two guilds in <c>MultiGuildTests</c>.
/// </summary>
[Collection(TestCollections.Moderation)]
public sealed class MuteTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string PermissionError = "You do not have the required permissions to use this command.";

    private GrimoireTestBot _bot = null!;
    private ulong _muteRoleId;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        this._muteRoleId = await ConfigureMuteRoleAsync("Muted");
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>The smoke test: the DM before the reply, the role, the records and the mod log.</summary>
    [Fact]
    public async Task Mute_GrantsTheRole_RecordsIt_DmsRepliesAndLogs()
    {
        var before = DateTimeOffset.UtcNow;

        var reply = await MuteAsync(Guild.Moderator, Guild.User1, "2m", "cooldown");

        var embed = reply.Embed!;
        embed["author"]!["name"]!.GetValue<string>().ShouldBe("Mute");
        Field(embed, "User").ShouldBe(Guild.User1.Mention);
        Field(embed, "Moderator").ShouldBe(Guild.Moderator.Mention);
        Field(embed, "Length").ShouldBe("2 Minutes");
        Field(embed, "Reason").ShouldBe("cooldown");
        Field(embed, "Notified").ShouldBe("By DM");
        FieldNames(embed).ShouldNotContain("Status");

        this._bot.Rest.Requests.Single(IsRoleChange(HttpMethod.Put, Guild.User1)).AuditLogReason.ShouldBe("cooldown");
        Guild.GetMember(Guild.User1).RoleIds.ShouldContain(this._muteRoleId);

        var dm = await WaitForDmAsync(Guild.User1);
        dm["author"]!["name"]!.GetValue<string>().ShouldBe("Muted");
        dm["description"]!.GetValue<string>()
            .ShouldBe(
                $"You have been muted in **{Guild.Name}** for 2 Minutes by {Guild.Moderator.Mention} for cooldown");
        IndexOf(request => request.Path == $"channels/{DmChannelOf(Guild.User1)}/messages")
            .ShouldBeLessThan(IndexOf(request => request.Method == HttpMethod.Patch),
                "the DM goes before the reply (Q3b)");

        var sin = await SingleSinAsync();
        sin.SinType.ShouldBe(SinType.Mute);
        sin.ReasonHistory.ShouldHaveSingleItem().Reason.Value.ShouldBe("cooldown");
        Field(embed, "Sin Id").ShouldBe($"**{sin.Id.Value.ToString(CultureInfo.InvariantCulture)}**");
        var mute = (await this._bot.MuteInForceAsync(GuildId, new UserId(Guild.User1.Id))).ShouldBeSome();
        mute.State.ShouldBeOfType<ItemState.Active>();
        mute.SinId.ShouldBe(sin.Id);
        mute.MuteRoleId.ShouldBe(new RoleId(this._muteRoleId));
        mute.EndTime.ShouldBeInRange(before.AddMinutes(2).AddMilliseconds(-1), DateTimeOffset.UtcNow.AddMinutes(2));
        mute.Retry.NextAttempt.IsNone.ShouldBeTrue("activating clears the lease");

        await this._bot.WaitForModLogEmbedAsync(e => e["author"]?["name"]?.GetValue<string>() == "Mute");
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A user who isn't in the server is muted for when they return.</summary>
    [Fact]
    public async Task Mute_OfAUserWhoLeft_WaitsForThemToRejoin()
    {
        this._bot.MemberLeaves(Guild.User1);
        await this._bot.SettleAsync();

        var reply = await MuteAsync(Guild.Moderator, Guild.User1, "1h");

        Field(reply.Embed!, "Status").ShouldBe("Applies if they rejoin before it ends.");
        Field(reply.Embed!, "Notified").ShouldBe("No: they aren't in the server");
        (await this._bot.MuteInForceAsync(GuildId, new UserId(Guild.User1.Id))).ShouldBeSome()
            .State.ShouldBeOfType<ItemState.Pending>();

        this._bot.MemberJoins(Guild.User1);

        (await this._bot.Rest.WaitForRequestAsync(IsRoleChange(HttpMethod.Put, Guild.User1))).AuditLogReason
            .ShouldBe("Rejoined while muted");
        (await GrimoireTestBot.EventuallyAsync(
                () => this._bot.MuteInForceAsync(GuildId, new UserId(Guild.User1.Id)),
                mute => mute.Exists(found => found.State is ItemState.Active)))
            .ShouldBeSome().State.ShouldBeOfType<ItemState.Active>();
        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                     == $"Mute on {Guild.User1.Mention} is now in force.");
    }

    /// <summary>
    ///     <c>!mute @user 5 minutes reason</c> or <c>!mute @user 5m reason</c> replies publicly and keeps the whole
    ///     reason.
    /// </summary>
    [Theory]
    [InlineData("5 minutes", "5 Minutes")]
    [InlineData("5m", "5 Minutes")]
    [InlineData("2h", "2 Hours")]
    [InlineData("1 day", "1 Day")]
    public async Task Mute_AsText_ReadsTheLength_AndKeepsTheWholeReason(string length, string shown)
    {
        var embed = await TextMuteAsync($"{length} spamming links");

        embed["author"]!["name"]!.GetValue<string>().ShouldBe("Mute", embed.ToJsonString());
        Field(embed, "Reason").ShouldBe("spamming links");
        Field(embed, "Length").ShouldBe(shown);
        (await SingleSinAsync()).ReasonHistory.Single().Reason.Value.ShouldBe("spamming links");
    }

    [Fact]
    public async Task Mute_AsText_WithoutAReason_Works()
        => Field(await TextMuteAsync("2h"), "Length").ShouldBe("2 Hours");

    /// <summary>A bare number isn't a length, and the next word stays the reason's: nothing is recorded.</summary>
    [Fact]
    public async Task Mute_AsText_WithoutAUnit_SaysHowToWriteIt()
    {
        var embed = await TextMuteAsync("5 spamming links");

        embed["description"]!.GetValue<string>().ShouldBe(ModerationDuration.FormatMessage);
        await ShouldHaveNoRecordsAsync();
    }

    /// <summary>Slash takes the same one option.</summary>
    [Fact]
    public async Task Mute_AsSlash_AcceptsTheShorthand()
        => Field((await MuteAsync(Guild.Moderator, Guild.User1, "90m")).Embed!, "Length")
            .ShouldBe("90 Minutes");

    /// <summary>The slash duration box suggests lengths as the moderator types.</summary>
    [Fact]
    public async Task TheDurationBox_SuggestsLengths()
    {
        var choices = await this._bot.RunAutocompleteAndWaitAsync("mute", Guild.Moderator, "duration",
            SlashOption.User("user", Guild.User1), SlashOption.String("duration", "5"));

        choices.ShouldBe([
            new FakeChoice("5 Minutes", "5m"), new FakeChoice("5 Hours", "5h"), new FakeChoice("5 Days", "5d")
        ]);
    }

    private async Task<JsonNode> TextMuteAsync(string rest)
    {
        this._bot.SendMessageMentioning(Guild.Moderator, Guild.General,
            $"!mute {Guild.User1.Mention} {rest}", Guild.User1);
        var post = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post && request.Path == $"channels/{Guild.General.Id}/messages"
                                              && request.Json?["embeds"]?[0] is not null);
        return post.Json!["embeds"]![0]!;
    }

    /// <summary>Discord's client enforces the reason's limit; the length is one option before it.</summary>
    [Fact]
    public void Mute_IsRegisteredWithTheDurationAndReasonLimits()
    {
        var options = this._bot.Rest.RegisteredCommands["mute"]["options"]!.AsArray();
        options.Select(o => o!["name"]!.GetValue<string>()).ShouldBe(["user", "duration", "reason"]);
        options.Single(o => o!["name"]!.GetValue<string>() == "duration")!["type"]!.GetValue<int>()
            .ShouldBe(3, "a string");
        options.Single(o => o!["name"]!.GetValue<string>() == "reason")!["max_length"]!.GetValue<int>().ShouldBe(1000);
    }

    /// <summary>Muting again records a second sin and mute, and the newer mute is the active one.</summary>
    [Fact]
    public async Task Mute_Again_RecordsASecondMute_ThatTakesOver()
    {
        await MuteAsync(Guild.Moderator, Guild.User1, "2m");
        await MuteAsync(Guild.Moderator, Guild.User1, "1d");

        await using var dbContext = database.CreateDbContext();
        (await dbContext.Sins.CountAsync(TestContext.Current.CancellationToken)).ShouldBe(2);
        await using var settingsContext = database.CreateSettingsDbContext();
        (await settingsContext.Mutes.CountAsync(TestContext.Current.CancellationToken)).ShouldBe(2);
        (await this._bot.MuteInForceAsync(GuildId, new UserId(Guild.User1.Id))).ShouldBeSome()
            .EndTime.ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddHours(23));
        (await settingsContext.Mutes.CountAsync(mute => mute.State == "Removed", TestContext.Current.CancellationToken))
            .ShouldBe(1, "the first mute is replaced");
    }

    /// <summary>The gate is Manage Messages, with owner and Administrator bypasses.</summary>
    [Theory]
    [InlineData("none", false)]
    [InlineData("manage messages", true)]
    [InlineData("owner", true)]
    [InlineData("admin", true)]
    public async Task Mute_NeedsManageMessages(string who, bool allowed)
    {
        var moderator = who switch { "owner" => Guild.Owner, "admin" => Guild.Admin, _ => Guild.User1 };
        if (who == "manage messages")
            Guild.SetRoles(Guild.User1, Guild.ModeratorRoleId);
        if (allowed)
            this._bot.SetRolesByHand(Guild.Moderator);

        var reply = await MuteAsync(moderator, Guild.Moderator == moderator ? Guild.User1 : Guild.Moderator,
            "2m");

        (reply.Description == PermissionError).ShouldBe(!allowed);
        await using var dbContext = database.CreateDbContext();
        (await dbContext.Sins.AnyAsync(TestContext.Current.CancellationToken)).ShouldBe(allowed,
            reply.Description ?? reply.Embed?.ToJsonString());
    }

    /// <summary>DSharpPlus's check of the bot's Manage Roles. The module gate is CommandMatrixTests'.</summary>
    [Theory]
    [InlineData("mute", "bot")]
    [InlineData("unmute", "bot")]
    public async Task MuteAndUnmute_AreRefusedWithoutTheModuleOrManageRoles(string command, string missing)
    {
        if (missing == "bot")
        {
            await this._bot.DisposeAsync();
            this._bot = await GrimoireTestBot.StartAsync(database, guild => guild.BotPermissions =
                FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission | FakeGuild.EmbedLinksPermission);
            await this._bot.ConfigureModerationAsync();
        }
        else
            await this._bot.SetModuleAsync(Module.Moderation, false);

        SlashOption[] options = command == "mute"
            ? [SlashOption.User("user", Guild.User1), SlashOption.String("duration", "2m")]
            : [SlashOption.User("user", Guild.User1)];
        var reply = await this._bot.RunSlashCommandAndWaitAsync(command, Guild.Moderator, options);

        reply.Description.ShouldBe(missing == "bot"
            ? "The bot did not have the needed permissions to execute this command."
            : "This module is disabled in this server.");
        await ShouldHaveNoRecordsAsync();
    }

    /// <summary>A mute role at or above the bot's is refused before anything is recorded.</summary>
    [Fact]
    public async Task Mute_WithTheRoleAboveTheBot_IsRefused_AndRecordsNothing()
    {
        this._muteRoleId = await ConfigureMuteRoleAsync("Muted above", FakeGuild.RoleAboveTheBot);

        (await MuteAsync(Guild.Moderator, Guild.User1, "2m")).Description
            .ShouldNotBeNull().ShouldStartWith("I can't give the mute role: it's at or above my highest role.");

        Guild.GetMember(Guild.User1).RoleIds.ShouldNotContain(this._muteRoleId);
        await ShouldHaveNoRecordsAsync();
    }

    /// <summary>
    ///     The live GrantRole's 403: after the pre-checks pass, a refused grant leaves the mute
    ///     recorded as Pending for the processor, and the reply says it's queued.
    /// </summary>
    [Fact]
    public async Task Mute_ThatDiscordRefusesToGive_IsQueued()
    {
        this._bot.Rest.On(HttpMethod.Put, $"guilds/{Guild.Id}/members/{Guild.User1.Id}/roles/{this._muteRoleId}",
            _ => FakeDiscordRest.Error(HttpStatusCode.Forbidden, 50013, "Missing Permissions"));

        var reply = await MuteAsync(Guild.Moderator, Guild.User1, "2m");

        Field(reply.Embed!, "Status")
            .ShouldBe("Queued: I'm not allowed to change the mute role. I'll keep trying until the mute ends.");
        (await this._bot.MuteInForceAsync(GuildId, new UserId(Guild.User1.Id))).ShouldBeSome()
            .State.ShouldBeOfType<ItemState.Pending>();
    }

    /// <summary>The smoke test: the role comes off, the mute is Removed, and the member hears about it.</summary>
    [Fact]
    public async Task Unmute_RemovesTheRole_RecordsIt_RepliesDmsAndLogs()
    {
        await MuteAsync(Guild.Moderator, Guild.User1, "10m");

        var reply = await UnmuteAsync(Guild.Moderator, Guild.User1);

        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Unmute");
        Field(reply.Embed!, "User").ShouldBe(Guild.User1.Mention);
        Field(reply.Embed!, "Moderator").ShouldBe(Guild.Moderator.Mention);
        this._bot.Rest.Requests.Single(IsRoleChange(HttpMethod.Delete, Guild.User1)).AuditLogReason
            .ShouldBe("Unmuted by mod", "the audit log shows a mention as raw <@id>");
        Guild.GetMember(Guild.User1).RoleIds.ShouldNotContain(this._muteRoleId);

        (await GrimoireTestBot.EventuallyAsync(() => DmsTo(Guild.User1), dms => dms.Count >= 2))[^1]["description"]!
            .GetValue<string>().ShouldBe($"You have been unmuted in **{Guild.Name}** by {Guild.Moderator.Mention}");
        await using var settingsContext = database.CreateSettingsDbContext();
        (await settingsContext.Mutes.Where(mute => mute.State == "Removed")
            .CountAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
        (await settingsContext.Mutes.CountAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
        await this._bot.WaitForModLogEmbedAsync(e => e["author"]?["name"]?.GetValue<string>() == "Unmute");
    }

    /// <summary>When Discord refuses the revoke, the mute stays recorded so it can be retried.</summary>
    [Fact]
    public async Task Unmute_ThatDiscordRefuses_KeepsTheMuteRecorded()
    {
        this._muteRoleId = await ConfigureMuteRoleAsync("Muted above", FakeGuild.RoleAboveTheBot);
        this._bot.SetRolesByHand(Guild.User1, [.. Guild.GetMember(Guild.User1).RoleIds, this._muteRoleId]);
        await this._bot.SettleAsync();
        await this._bot.SeedActiveMuteAsync(GuildId, new UserId(Guild.User1.Id), new ModeratorId(Guild.Moderator.Id),
            new RoleId(this._muteRoleId));

        var refused = await UnmuteAsync(Guild.Moderator, Guild.User1);
        refused.Description.ShouldBe(
            "I don't have permission to take the role off that member. I need **Manage Roles**, and my role "
            + "must be above theirs.", refused.Embed?.ToJsonString());

        await using var settingsContext = database.CreateSettingsDbContext();
        (await settingsContext.Mutes.Where(mute => mute.State == "Removed")
            .AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
    }

    [Fact]
    public async Task Unmute_WithoutManageMessages_IsDenied()
        => (await UnmuteAsync(Guild.User1, Guild.Moderator)).Description.ShouldBe(PermissionError);

    private async Task<ulong> ConfigureMuteRoleAsync(string name, int position = 1)
    {
        var roleId = this._bot.Rest.CreateRole(name, 0, position);
        (await Settings.SetMuteRole(GuildId, new ModeratorId(Guild.Owner.Id), new RoleId(roleId))).ShouldBeSaved();
        return roleId;
    }

    private Task<FakeReply> MuteAsync(FakeUser moderator, FakeUser target, string duration, string? reason = null)
        => this._bot.RunSlashCommandAndWaitAsync("mute", moderator,
        [
            SlashOption.User("user", target), SlashOption.String("duration", duration),
            .. reason is null ? Array.Empty<SlashOption>() : [SlashOption.String("reason", reason)]
        ]);

    private Task<FakeReply> UnmuteAsync(FakeUser moderator, FakeUser target)
        => this._bot.RunSlashCommandAndWaitAsync("unmute", moderator, SlashOption.User("user", target));

    private Func<RecordedRequest, bool> IsRoleChange(HttpMethod method, FakeUser target)
        => request => request.Method == method &&
                      request.Path.StartsWith($"guilds/{Guild.Id}/members/{target.Id}/roles/",
                          StringComparison.Ordinal);

    /// <summary>The fake gives each member a DM channel id of their own id plus 1000.</summary>
    private ulong DmChannelOf(FakeUser user) => user.Id + 1_000;

    private void CloseDms(FakeUser user)
        => this._bot.Rest.On(HttpMethod.Post, $"channels/{DmChannelOf(user)}/messages",
            _ => FakeDiscordRest.Error(HttpStatusCode.Forbidden, 50007, "Cannot send messages to this user"));

    private Task<List<JsonNode>> DmsTo(FakeUser user)
        => Task.FromResult<List<JsonNode>>([
            .. this._bot.Rest.Requests
                .Where(request => request.Method == HttpMethod.Post &&
                                  request.Path == $"channels/{DmChannelOf(user)}/messages")
                .Select(request => request.Json!["embeds"]![0]!)
        ]);

    private async Task<JsonNode> WaitForDmAsync(FakeUser user)
        => (await this._bot.Rest.WaitForRequestAsync(request =>
                request.Method == HttpMethod.Post && request.Path == $"channels/{DmChannelOf(user)}/messages"))
            .Json!["embeds"]![0]!;

    private int IndexOf(Func<RecordedRequest, bool> match)
        => this._bot.Rest.Requests.Select((request, index) => (request, index)).First(pair => match(pair.request))
            .index;

    private async Task<Sin> SingleSinAsync()
    {
        await using var dbContext = database.CreateDbContext();
        return await dbContext.Sins.Include(sin => sin.ReasonHistory)
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    private async Task ShouldHaveNoRecordsAsync()
    {
        await using var dbContext = database.CreateDbContext();
        (await dbContext.Sins.AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
        await using var settingsContext = database.CreateSettingsDbContext();
        (await settingsContext.Mutes.AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
    }

    private static string[] FieldNames(JsonNode embed)
        => [.. embed["fields"]!.AsArray().Select(field => field!["name"]!.GetValue<string>())];

    private static string Field(JsonNode embed, string name)
        => embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)!["value"]!
            .GetValue<string>();
}
