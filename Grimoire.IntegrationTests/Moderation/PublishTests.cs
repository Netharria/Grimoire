// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.UserLogging;
using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary><c>/Publish</c> Ban, Unban and Kick.</summary>
[Collection(TestCollections.Moderation)]
public sealed class PublishTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);
    private FakeChannel BanLog => this.Guild.General;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this.ConfigureAsync(this.BanLog);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    private async Task ConfigureAsync(FakeChannel? banLog)
    {
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetLogChannelAsync(GuildLogType.PublicModeration, banLog);
    }

    [Fact]
    public async Task PublishBan_PostsToTheBanLog_RecordsIt_AndLogs()
    {
        var sin = await this.SeedSinAsync(SinType.Ban, "spam");

        (await this.PublishAsync("ban", sin.Id)).Description.ShouldBe(
            $"Successfully published ban : {sin.Id}"
        );

        var post = this._bot.Rest.PostsIn(this.BanLog).ShouldHaveSingleItem();
        var embed = post["embeds"]![0]!;
        embed["title"]!.GetValue<string>().ShouldBe("Ban");
        embed["description"]!
            .GetValue<string>()
            .ShouldBe(
                $"**Date:** <t:{sin.SinOn.ToUnixTimeSeconds()}:f>\n**User:** user1 ({this.Guild.User1.Id})\n**Reason:** spam"
            );
        var published = (
            await database.Rows.Query<ModerationRows.StoredPost>(ModerationRows.Published)
        ).ShouldHaveSingleItem();
        published.Type.ShouldBe(PublishType.Ban);
        published.MessageId.Value.ToString().ShouldBe(post["id"]!.ToString());
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.Moderator.Mention} published ban reason of sin {sin.Id}"
        );
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Publishing again edits the same message.</summary>
    [Fact]
    public async Task PublishBan_Again_EditsTheSameMessage()
    {
        var sin = await this.SeedSinAsync(SinType.Ban, "spam");
        await this.PublishAsync("ban", sin.Id);
        await this._bot.RunSlashCommandAndWaitAsync(
            "reason",
            this.Guild.Moderator,
            SlashOption.Integer("sin_id", sin.Id.Value),
            SlashOption.String("reason", "spam and scams")
        );

        await this.PublishAsync("ban", sin.Id);

        this._bot.Rest.PostsIn(this.BanLog).ShouldHaveSingleItem()["embeds"]![0]!["description"]!
            .GetValue<string>()
            .ShouldEndWith("**Reason:** spam and scams");
        (await database.Rows.CountsAsync()).Published.ShouldBe(1);
    }

    [Fact]
    public async Task PublishBan_AfterThePostWasDeleted_PostsOnceAndKeepsEditingIt()
    {
        var sin = await this.SeedSinAsync(SinType.Ban, "spam");
        await this.PublishAsync("ban", sin.Id);
        this._bot.Rest.DeleteMessageByHand(
            this.BanLog,
            ulong.Parse(this._bot.Rest.PostsIn(this.BanLog).Single()["id"]!.ToString())
        );

        await this.PublishAsync("ban", sin.Id);
        await this.PublishAsync("ban", sin.Id);

        this._bot.Rest.PostsIn(this.BanLog).Count.ShouldBe(1);
    }

    [Fact]
    public async Task PublishBan_OfASinThatIsNotABan_IsNotFound()
    {
        var sin = await this.SeedSinAsync(SinType.Warn, "x");

        (await this.PublishAsync("ban", sin.Id)).Description.ShouldBe(
            "Could not find a ban with that Sin Id."
        );
    }

    /// <summary>With no ban log configured, the reply says so and names the setting.</summary>
    [Fact]
    public async Task PublishBan_WithNoBanLog_SaysNoneIsSet()
    {
        await this.ConfigureAsync(null);
        var sin = await this.SeedSinAsync(SinType.Ban, "spam");

        (await this.PublishAsync("ban", sin.Id)).Description.ShouldBe(
            "No public ban log is set. Use `/ModSettings PublicBanLog` to set one."
        );
    }

    /// <summary>A ban log the bot can't send in is refused by Discord, and the boundary says what it needs.</summary>
    [Fact]
    public async Task PublishBan_ToAChannelTheBotCantSendIn_ShowsTheMissingPermissionsHelp()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
        );
        await this.ConfigureAsync(this.Guild.Private);
        var sin = await this.SeedSinAsync(SinType.Ban, "spam");
        (await this.PublishAsync("ban", sin.Id)).Description.ShouldBe(
            $"I don't have permission to send a message in <#{this.Guild.Private.Id}>. I need **Send Messages**."
        );
    }

    /// <summary>Unban needs a pardon, and then publishes its reason and date.</summary>
    [Fact]
    public async Task PublishUnban_NeedsAPardon_ThenPublishesIt()
    {
        var sin = await this.SeedSinAsync(SinType.Ban, "spam");

        (await this.PublishAsync("unban", sin.Id)).Description.ShouldBe(
            "The ban must be pardoned first before the unban can be published."
        );

        await this._bot.RunSlashCommandAndWaitAsync(
            "pardon",
            this.Guild.Moderator,
            SlashOption.Integer("sin_id", sin.Id.Value),
            SlashOption.String("reason", "appealed")
        );
        var pardon = (
            await database.Rows.Query<ModerationRows.StoredPardon>(ModerationRows.Pardons)
        ).ShouldHaveSingleItem();

        (await this.PublishAsync("unban", sin.Id)).Description.ShouldBe(
            $"Successfully published unban : {sin.Id}"
        );
        var embed = this._bot.Rest.PostsIn(this.BanLog).ShouldHaveSingleItem()["embeds"]![0]!;
        embed["title"]!.GetValue<string>().ShouldBe("Unban");
        embed["description"]!
            .GetValue<string>()
            .ShouldBe(
                $"**Date:** <t:{pardon.SetAt.ToUnixTimeSeconds()}:f>\n**User:** user1 ({this.Guild.User1.Id})\n**Reason:** appealed"
            );
    }

    /// <summary>After a re-pardon, Unban publishes the latest reason with the first pardon's date.</summary>
    [Fact]
    public async Task PublishUnban_AfterARePardon_UsesTheLatestReasonAndTheFirstDate()
    {
        var sin = await this.SeedSinAsync(SinType.Ban, "spam");
        await this._bot.RunSlashCommandAndWaitAsync(
            "pardon",
            this.Guild.Moderator,
            SlashOption.Integer("sin_id", sin.Id.Value),
            SlashOption.String("reason", "appealed")
        );
        var first = (
            await database.Rows.Query<ModerationRows.StoredPardon>(ModerationRows.Pardons)
        ).ShouldHaveSingleItem();
        await database.Rows.Execute(
            ModerationRows.SetFirstPardon(sin.Id, first.Moderator, first.SetAt.AddHours(-1))
        );
        await this._bot.RunSlashCommandAndWaitAsync(
            "pardon",
            this.Guild.Moderator,
            SlashOption.Integer("sin_id", sin.Id.Value),
            SlashOption.String("reason", "appeal accepted")
        );
        var pardon = (
            await database.Rows.Query<ModerationRows.StoredPardon>(ModerationRows.Pardons)
        ).ShouldHaveSingleItem();

        (await this.PublishAsync("unban", sin.Id)).Description.ShouldBe(
            $"Successfully published unban : {sin.Id}"
        );
        this._bot.Rest.PostsIn(this.BanLog).ShouldHaveSingleItem()["embeds"]![0]!["description"]!
            .GetValue<string>()
            .ShouldBe(
                $"**Date:** <t:{pardon.SetAt.ToUnixTimeSeconds()}:f>\n**User:** user1 ({this.Guild.User1.Id})\n**Reason:** appeal accepted"
            );
    }

    /// <summary>A pardon with no reason still publishes, saying no reason was given.</summary>
    [Fact]
    public async Task PublishUnban_ForAPardonWithNoReason_SaysNoReasonGiven()
    {
        var sin = await this.SeedSinAsync(SinType.Ban, "spam");
        var pardonedAt = DateTimeOffset.UtcNow.AddDays(-1);
        await database.Rows.SeedPardonAsync(
            this.GuildId,
            sin.Id,
            new ModeratorId(this.Guild.Moderator.Id),
            pardonedAt
        );

        (await this.PublishAsync("unban", sin.Id)).Description.ShouldBe(
            $"Successfully published unban : {sin.Id}"
        );
        this._bot.Rest.PostsIn(this.BanLog).ShouldHaveSingleItem()["embeds"]![0]!["description"]!
            .GetValue<string>()
            .ShouldEndWith("**Reason:** No reason given");
    }

    [Fact]
    public async Task PublishKick_PostsAKickEmbed()
    {
        var sin = await this.SeedSinAsync(SinType.Kick, "rude");

        (await this.PublishAsync("kick", sin.Id)).Description.ShouldBe(
            $"Successfully published kick : {sin.Id}"
        );

        this._bot.Rest.PostsIn(this.BanLog).ShouldHaveSingleItem()["embeds"]![0]!["title"]!
            .GetValue<string>()
            .ShouldBe("Kick");
        (await database.Rows.Query<ModerationRows.StoredPost>(ModerationRows.Published))
            .ShouldHaveSingleItem()
            .Type.ShouldBe(PublishType.Kick);
    }

    [Fact]
    public async Task PublishBan_ForAUserWithNoUsernameHistory_StillPublishes()
    {
        var sin = await this.SeedSinAsync(
            SinType.Ban,
            "spam",
            new FakeUser(1_100_000_000_000_000_094, "stranger"),
            false
        );

        (await this.PublishAsync("ban", sin.Id)).Description.ShouldBe(
            $"Successfully published ban : {sin.Id}"
        );
    }

    [Theory]
    [InlineData("permission")]
    [InlineData("module")]
    public async Task Publish_NeedsManageMessagesAndTheModule(string missing)
    {
        var sin = await this.SeedSinAsync(SinType.Ban, "spam");
        if (missing == "module")
            await this._bot.SetModuleAsync(Module.Moderation, false);

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "publish",
            missing == "module" ? this.Guild.Moderator : this.Guild.User1,
            SlashOption.Subcommand("ban", SlashOption.Integer("sin_id", sin.Id.Value))
        );

        reply.Description.ShouldBe(
            missing == "module"
                ? "This module is disabled in this server."
                : "You do not have the required permissions to use this command."
        );
        this._bot.Rest.PostsIn(this.BanLog).ShouldBeEmpty();
    }

    private Task<FakeReply> PublishAsync(string type, SinId sinId) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "publish",
            this.Guild.Moderator,
            SlashOption.Subcommand(type, SlashOption.Integer("sin_id", sinId.Value))
        );

    private async Task<ModerationRows.SeededSin> SeedSinAsync(
        SinType type,
        string reason,
        FakeUser? user = null,
        bool withUsername = true
    )
    {
        var target = user ?? this.Guild.User1;
        var sin = await database.Rows.SeedSinAsync(
            type,
            new ModerationActor.Moderator(new ModeratorId(this.Guild.Admin.Id)),
            new UserId(target.Id),
            this.GuildId,
            DateTimeOffset.UtcNow.AddHours(-1),
            reason
        );
        if (withUsername)
            await database.Rows.Execute(
                UserLogSql.RecordUsername(
                    new UserId(target.Id),
                    Username.FromDiscord(target.Username),
                    DateTimeOffset.UtcNow.AddMinutes(1)
                )
            );
        return sin;
    }
}
