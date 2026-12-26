// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text.Json.Nodes;
using Grimoire.Functional.Discord;
using Grimoire.IntegrationTests.FakeDiscord;
using LanguageExt;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     <c>/Ban</c>, <c>/Unban</c> and the ban gateway events through the real host: the smoke tests, the registration
///     and DSharpPlus checks, and the live Discord operations; the rules (rank, reasons, attribution, the handoff) are
///     unit tests in <c>Grimoire.UnitTests/Features/Moderation/Ban</c>. The fake acts like Discord: it refuses bans of
///     anyone ranked at or above the bot, writes the audit log, and sends <c>GUILD_BAN_ADD</c> and
///     <c>GUILD_BAN_REMOVE</c>.
/// </summary>
[Collection(TestCollections.Moderation)]
public sealed class BanTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string PermissionError =
        "You do not have the required permissions to use this command.";

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>
    ///     Discord takes at most 512 characters of audit-log reason: the header is cut, and the sin keeps the whole
    ///     reason.
    /// </summary>
    [Fact]
    public async Task Ban_WithAReasonOverTheAuditLogLimit_CutsOnlyTheAuditLogReason()
    {
        var reason = new string('r', 600);

        await this.BanAsync(
            this.Guild.Admin,
            this.Guild.User1,
            SlashOption.String("reason", reason)
        );

        var sent = this._bot.Rest.Requests.Single(this.IsBanOf(this.Guild.User1)).AuditLogReason;
        sent.ShouldBe(new string('r', AuditLogReason.MaxLength - 1) + "…");
        (await this.SingleSinAsync()).Reasons.ShouldHaveSingleItem().ShouldBe(reason);
    }

    /// <summary>
    ///     The smoke test for <c>/Ban</c> and <c>BanAdded</c>: the DM before the ban, the ban with no messages deleted,
    ///     one sin written by the event, the reply with its id, and exactly one mod-log embed, the same as the reply.
    /// </summary>
    [Fact]
    public async Task Ban_BansRecordsTheSinRepliesAndLogsOnce()
    {
        var reply = await this.BanAsync(
            this.Guild.Admin,
            this.Guild.User1,
            SlashOption.String("reason", "spam")
        );

        var embed = reply.Embed!;
        embed["author"]!["name"]!.GetValue<string>().ShouldBe("Banned");
        Field(embed, "User").ShouldBe(this.Guild.User1.Mention);
        Field(embed, "Moderator").ShouldBe(this.Guild.Admin.Mention);
        Field(embed, "Reason").ShouldBe("spam");
        Field(embed, "Notified").ShouldBe("By DM");

        var requests = this._bot.Rest.Requests.ToList();
        var ban = requests.FindIndex(request => this.IsBanOf(this.Guild.User1)(request));
        requests[ban].AuditLogReason.ShouldBe("spam");
        (requests[ban].QueryValue("delete_message_seconds") ?? "0").ShouldBe(
            "0",
            "a ban deletes no messages"
        );
        requests
            .FindIndex(request =>
                request.Method == HttpMethod.Post && request.Path == "users/@me/channels"
            )
            .ShouldBeLessThan(
                ban,
                "the DM goes before the ban, while the bot can still reach them"
            );
        this._bot.Rest.Banned.ShouldContain(this.Guild.User1.Id);

        var sin = await this.SingleSinAsync();
        sin.SinType.ShouldBe(SinType.Ban);
        sin.Actor.ShouldBe(new ModerationActor.Moderator(new ModeratorId(this.Guild.Admin.Id)));
        sin.Reasons.ShouldHaveSingleItem().ShouldBe("spam");
        Field(embed, "Sin Id")
            .ShouldBe($"**{sin.Id.Value.ToString(CultureInfo.InvariantCulture)}**");

        var logged = await this._bot.WaitForModLogEmbedAsync(IsBannedEmbed);
        Field(logged, "Sin Id")
            .ShouldBe($"**{sin.Id.Value.ToString(CultureInfo.InvariantCulture)}**");
        Field(logged, "Moderator").ShouldBe($"<@{this.Guild.Admin.Id}>");
        Field(logged, "Reason").ShouldBe("spam");
        Field(logged, "Notified").ShouldBe("By DM");
        (await this.ModLogEmbedCountAsync(IsBannedEmbed)).ShouldBe(1);
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Discord's client enforces the reason length. There are no message-deletion options.</summary>
    [Fact]
    public void Ban_IsRegisteredWithOnlyTheUserAndTheReason()
    {
        var options = this._bot.Rest.RegisteredCommands["ban"]["options"]!.AsArray();

        options.Select(option => option!["name"]!.GetValue<string>()).ShouldBe(["user", "reason"]);
        options.Single(option => option!["name"]!.GetValue<string>() == "reason")!["max_length"]!
            .GetValue<int>()
            .ShouldBe(1000);
    }

    /// <summary>
    ///     A text ban replies publicly and keeps the whole reason.
    /// </summary>
    [Fact]
    public async Task Ban_AsText_RepliesPublicly_WithTheWholeReason()
    {
        this._bot.SendMessageMentioning(
            this.Guild.Admin,
            this.Guild.General,
            $"!ban {this.Guild.User1.Mention} spamming links",
            this.Guild.User1
        );

        var post = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post
            && request.Path == $"channels/{this.Guild.General.Id}/messages"
            && request.Json?["embeds"]?[0]?["author"]?["name"] is not null
        );
        var embed = post.Json!["embeds"]![0]!;
        embed["author"]!["name"]!.GetValue<string>().ShouldBe("Banned", post.Body);
        Field(embed, "Reason").ShouldBe("spamming links");
        this._bot.Rest.Requests.Single(this.IsBanOf(this.Guild.User1))
            .AuditLogReason.ShouldBe("spamming links");
    }

    /// <summary>
    ///     Discord sends no second event for someone already banned, so there's no second sin, and the reply says the
    ///     sin isn't recorded yet.
    /// </summary>
    [Fact]
    public async Task Ban_OfSomeoneAlreadyBanned_RecordsOneSin_AndLogsOnce()
    {
        await this.BanAsync(this.Guild.Admin, this.Guild.User1);
        await this._bot.WaitForModLogEmbedAsync(IsBannedEmbed);

        Field((await this.BanAsync(this.Guild.Admin, this.Guild.User1)).Embed!, "Sin Id")
            .ShouldBe("Not recorded yet: it will appear in the mod log.");

        (await database.Rows.SinsAsync()).Count.ShouldBe(1);
        (await this.ModLogEmbedCountAsync(IsBannedEmbed)).ShouldBe(1);
    }

    /// <summary>The gate is Manage Messages: neither no permissions nor Ban Members alone is enough.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ban_WithoutManageMessages_IsDenied(bool hasBanMembers)
    {
        if (hasBanMembers)
            this.Guild.SetRoles(this.Guild.User1, this.Guild.BannerRoleId);

        (await this.BanAsync(this.Guild.User1, this.Guild.Admin)).Description.ShouldBe(
            PermissionError
        );

        await this.ShouldHaveNoSinsOrBansAsync();
    }

    /// <summary>Manage Messages, the owner and Administrator are each enough.</summary>
    [Theory]
    [InlineData("manage messages")]
    [InlineData("owner")]
    [InlineData("admin")]
    public async Task Ban_WithManageMessagesOrABypass_IsAllowed(string who)
    {
        var moderator = who switch
        {
            "owner" => this.Guild.Owner,
            "admin" => this.Guild.Admin,
            _ => this.Guild.Moderator,
        };

        (await this.BanAsync(moderator, this.Guild.User1)).Embed!["author"]!["name"]!
            .GetValue<string>()
            .ShouldBe("Banned");

        (await this.SingleSinAsync()).Actor.ShouldBe(
            new ModerationActor.Moderator(new ModeratorId(moderator.Id))
        );
    }

    /// <summary>
    ///     The live snapshot carries the role positions the rank check compares. The other rank cases are unit tests
    ///     (<c>ModerationRankTests</c>). The refusal is ephemeral.
    /// </summary>
    [Fact]
    public async Task Ban_OfSomeoneAboveTheBot_IsRefusedPrivately_WithNoSin()
    {
        var reply = await this.BanAsync(this.Guild.Admin, this.Guild.Higher);

        reply.Description.ShouldBe("I do not have permissions to ban that user.");
        reply.IsEphemeral.ShouldBeTrue();
        await this.ShouldHaveNoSinsOrBansAsync();
    }

    [Theory]
    [InlineData("ban")]
    [InlineData("unban")]
    public async Task WhenTheBotLacksBanMembers_IsRefused(string command)
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
        );
        await this._bot.ConfigureModerationAsync();

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            command,
            this.Guild.Admin,
            SlashOption.User("user", this.Guild.User1)
        );

        reply.Description.ShouldBe(
            "The bot did not have the needed permissions to execute this command."
        );
        await this.ShouldHaveNoSinsOrBansAsync();
    }

    /// <summary>The smoke test for a client ban: the audit log supplies the moderator and the reason.</summary>
    [Fact]
    public async Task ClientBan_IsRecordedFromTheAuditLog()
    {
        this._bot.BanFromClient(this.Guild.Moderator, this.Guild.User1, "manual");

        var logged = await this._bot.WaitForModLogEmbedAsync(IsBannedEmbed);
        Field(logged, "Moderator").ShouldBe($"<@{this.Guild.Moderator.Id}>");
        Field(logged, "Reason").ShouldBe("manual");
        logged["fields"]!
            .AsArray()
            .Select(field => field!["name"]!.GetValue<string>())
            .ShouldNotContain("Notified");

        var sin = await this.SingleSinAsync();
        sin.Actor.ShouldBe(new ModerationActor.Moderator(new ModeratorId(this.Guild.Moderator.Id)));
        sin.Reasons.ShouldBe(["manual"]);
    }

    /// <summary>
    ///     With no audit log entry, the ban is recorded as System with the ban's own reason. It pins the live
    ///     <c>FindAuditLogEntry</c> (None for no match) and <c>GetBan</c> (its reason).
    /// </summary>
    [Fact]
    public async Task ClientBan_TheAuditLogCannotAttribute_KeepsTheBansReason()
    {
        this._bot.Rest.RememberUser(this.Guild.User1);
        this._bot.Rest.MarkBanned(this.Guild.User1.Id, "spam bot");
        this._bot.Gateway.Dispatch(
            "GUILD_BAN_ADD",
            new JsonObject
            {
                ["guild_id"] = FakeUser.Snowflake(this.Guild.Id),
                ["user"] = this.Guild.User1.ToJson(),
            }
        );

        var logged = await this._bot.WaitForModLogEmbedAsync(IsBannedEmbed);
        Field(logged, "Reason").ShouldBe("spam bot");
        logged["fields"]!
            .AsArray()
            .Select(field => field!["name"]!.GetValue<string>())
            .ShouldNotContain("Moderator");
        var sin = await this.SingleSinAsync();
        sin.Actor.ShouldBe(new ModerationActor.System());
        sin.Reasons.ShouldBe(["spam bot"]);
    }

    /// <summary>
    ///     Without View Audit Log nobody can be named, so an issue is posted and the ban is recorded as System. It
    ///     pins the live audit lookup's 403.
    /// </summary>
    [Fact]
    public async Task ClientBan_WithoutViewAuditLog_ReportsAnIssue_AndRecordsItAsSystem()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
        );
        await this._bot.ConfigureModerationAsync();

        this._bot.BanFromClient(this.Guild.Moderator, this.Guild.User1, "manual");

        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]
                ?.GetValue<string>()
                .Contains("cannot read the audit log", StringComparison.Ordinal) == true
        );
        Field(await this._bot.WaitForModLogEmbedAsync(IsBannedEmbed), "Reason").ShouldBe("manual");
        var sin = await this.SingleSinAsync();
        sin.Actor.ShouldBe(new ModerationActor.System());
        sin.Reasons.ShouldBe(["manual"]);
    }

    /// <summary>A ban soon after the last one is still a ban of its own, through two real events.</summary>
    [Fact]
    public async Task ClientBan_SoonAfterTheLastBan_GetsItsOwnSin()
    {
        await this.BanAsync(
            this.Guild.Admin,
            this.Guild.User1,
            SlashOption.String("reason", "first")
        );
        await this._bot.WaitForModLogEmbedAsync(IsBannedEmbed);
        this._bot.UnbanFromClient(this.Guild.Admin, this.Guild.User1);

        this._bot.BanFromClient(this.Guild.Moderator, this.Guild.User1, "second");

        var embeds = await GrimoireTestBot.EventuallyAsync(
            () => Task.FromResult(this.ModLogEmbeds(IsBannedEmbed)),
            found => found.Count >= 2
        );
        embeds.Count.ShouldBe(2);
        Field(embeds[1], "Moderator").ShouldBe($"<@{this.Guild.Moderator.Id}>");
        Field(embeds[1], "Reason").ShouldBe("second");
        (await database.Rows.SinsAsync()).Count.ShouldBe(2);
    }

    /// <summary>
    ///     The smoke test for <c>/Unban</c> and <c>BanRemoved</c>: the reply names the moderator, and the mod log names
    ///     both the banner and the unbanner.
    /// </summary>
    [Fact]
    public async Task Unban_LiftsTheBan_AndLogsTheBansSin()
    {
        await this.BanAsync(this.Guild.Admin, this.Guild.User1);
        var sin = await this.SingleSinAsync();

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "unban",
            this.Guild.Moderator,
            SlashOption.User("user", this.Guild.User1)
        );

        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Unbanned");
        Field(reply.Embed!, "User").ShouldBe(this.Guild.User1.Mention);
        Field(reply.Embed!, "Moderator").ShouldBe(this.Guild.Moderator.Mention);
        this._bot.Rest.Banned.ShouldNotContain(this.Guild.User1.Id);

        var logged = await this._bot.WaitForModLogEmbedAsync(IsUnbannedEmbed);
        Field(logged, "Sin Id")
            .ShouldBe($"**{sin.Id.Value.ToString(CultureInfo.InvariantCulture)}**");
        Field(logged, "Banned by").ShouldBe($"<@{this.Guild.Admin.Id}>");
        Field(logged, "Unbanned by").ShouldBe($"<@{this.Guild.Moderator.Id}>");
        (await this.SingleSinAsync()).Id.ShouldBe(sin.Id);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>The smoke test for a client unban: it logs the newest ban sin.</summary>
    [Fact]
    public async Task ClientUnban_LogsTheNewestBanSin()
    {
        await this.SeedBanSinsAsync(
            DateTimeOffset.UtcNow.AddDays(-2),
            DateTimeOffset.UtcNow.AddDays(-1)
        );
        this._bot.Rest.RememberUser(this.Guild.User1);
        this._bot.Rest.MarkBanned(this.Guild.User1.Id);
        var newest = (await database.Rows.SinsAsync()).OrderByDescending(sin => sin.SinOn).First();

        this._bot.UnbanFromClient(this.Guild.Moderator, this.Guild.User1);

        var logged = await this._bot.WaitForModLogEmbedAsync(IsUnbannedEmbed);
        Field(logged, "Sin Id")
            .ShouldBe($"**{newest.Id.Value.ToString(CultureInfo.InvariantCulture)}**");
        Field(logged, "Unbanned by").ShouldBe($"<@{this.Guild.Moderator.Id}>");
    }

    /// <summary>The live 404 is <c>NotFound</c>, shown privately in yellow.</summary>
    [Fact]
    public async Task Unban_OfSomeoneNotBanned_SaysSoPrivately()
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "unban",
            this.Guild.Admin,
            SlashOption.User("user", this.Guild.User1)
        );

        reply.Description.ShouldBe("user1 was not unbanned because user is not banned.");
        reply.IsEphemeral.ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unban_NeedsManageMessages(bool hasManageMessages)
    {
        this._bot.BanFromClient(this.Guild.Admin, this.Guild.Higher);
        if (hasManageMessages)
            this.Guild.SetRoles(this.Guild.User1, this.Guild.ModeratorRoleId);

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "unban",
            this.Guild.User1,
            SlashOption.User("user", this.Guild.Higher)
        );

        if (hasManageMessages)
            reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Unbanned");
        else
            reply.Description.ShouldBe(PermissionError);
    }

    private Task<FakeReply> BanAsync(
        FakeUser moderator,
        FakeUser target,
        params SlashOption[] extra
    ) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "ban",
            moderator,
            [SlashOption.User("user", target), .. extra]
        );

    private Func<RecordedRequest, bool> IsBanOf(FakeUser target) =>
        request =>
            request.Method == HttpMethod.Put
            && request.Path == $"guilds/{this.Guild.Id}/bans/{target.Id}";

    private static bool IsBannedEmbed(JsonNode embed) =>
        embed["author"]?["name"]?.GetValue<string>() == "Banned";

    private static bool IsUnbannedEmbed(JsonNode embed) =>
        embed["author"]?["name"]?.GetValue<string>() == "Unbanned";

    private List<JsonNode> ModLogEmbeds(Func<JsonNode, bool> match) =>
        [
            .. this
                ._bot.Rest.Requests.Where(this._bot.IsModLogPost)
                .Select(request => request.Json?["embeds"]?[0])
                .OfType<JsonNode>()
                .Where(match),
        ];

    /// <summary>Counts matching mod-log embeds once the bot has finished posting.</summary>
    private async Task<int> ModLogEmbedCountAsync(Func<JsonNode, bool> match)
    {
        await this._bot.SettleAsync();
        return this.ModLogEmbeds(match).Count;
    }

    private Task<ModerationRows.RecordedSin> SingleSinAsync() => database.Rows.SingleSinAsync();

    private async Task ShouldHaveNoSinsOrBansAsync()
    {
        (await database.Rows.SinsAsync()).ShouldBeEmpty();
        this._bot.Rest.Banned.ShouldBeEmpty();
    }

    private async Task SeedBanSinsAsync(params DateTimeOffset[] times)
    {
        var actor = new ModerationActor.Moderator(new ModeratorId(this.Guild.Admin.Id));
        foreach (var at in times)
            await database.Rows.AddSinAsync(
                NewSin.Ban(
                    actor,
                    new UserId(this.Guild.User1.Id),
                    new GuildId(this.Guild.Id),
                    at,
                    Option<ModerationReason>.None
                )
            );
    }

    private static string Field(JsonNode embed, string name) =>
        embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)![
            "value"
        ]!.GetValue<string>();
}
