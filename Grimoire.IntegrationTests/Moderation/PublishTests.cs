// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary><c>/Publish</c> Ban, Unban and Kick.</summary>
[Collection(TestCollections.Moderation)]
public sealed class PublishTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(Guild.Id);
    private FakeChannel BanLog => Guild.General;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await ConfigureAsync(BanLog);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    private async Task ConfigureAsync(FakeChannel? banLog)
    {
        await this._bot.ConfigureModerationAsync();
        (await Settings.SetLogChannelSetting(GuildLogType.PublicModeration, GuildId, new ModeratorId(Guild.Owner.Id),
            banLog is null ? null : new ChannelId(banLog.Id))).ShouldBeSetOrUnchanged();
    }

    [Fact]
    public async Task PublishBan_PostsToTheBanLog_RecordsIt_AndLogs()
    {
        var sin = await SeedSinAsync(SinType.Ban, "spam");

        (await PublishAsync("ban", sin.Id)).Description.ShouldBe($"Successfully published ban : {sin.Id}");

        var post = this._bot.Rest.PostsIn(BanLog).ShouldHaveSingleItem();
        var embed = post["embeds"]![0]!;
        embed["title"]!.GetValue<string>().ShouldBe("Ban");
        embed["description"]!.GetValue<string>().ShouldBe(
            $"**Date:** <t:{sin.SinOn.ToUnixTimeSeconds()}:f>\n**User:** user1 ({Guild.User1.Id})\n**Reason:** spam");
        await using var dbContext = database.CreateDbContext();
        var published = await dbContext.PublishedMessages.SingleAsync(TestContext.Current.CancellationToken);
        published.PublishType.ShouldBe(PublishType.Ban);
        published.MessageId.Value.ToString().ShouldBe(post["id"]!.ToString());
        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                     ==
                                                     $"{Guild.Moderator.Mention} published ban reason of sin {sin.Id}");
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Publishing again edits the same message.</summary>
    [Fact]
    public async Task PublishBan_Again_EditsTheSameMessage()
    {
        var sin = await SeedSinAsync(SinType.Ban, "spam");
        await PublishAsync("ban", sin.Id);
        await this._bot.RunSlashCommandAndWaitAsync("reason", Guild.Moderator,
            SlashOption.Integer("sin_id", sin.Id.Value), SlashOption.String("reason", "spam and scams"));

        await PublishAsync("ban", sin.Id);

        this._bot.Rest.PostsIn(BanLog).ShouldHaveSingleItem()["embeds"]![0]!["description"]!.GetValue<string>()
            .ShouldEndWith("**Reason:** spam and scams");
        await using var dbContext = database.CreateDbContext();
        (await dbContext.PublishedMessages.CountAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
    }

    [Fact]
    public async Task PublishBan_AfterThePostWasDeleted_PostsOnceAndKeepsEditingIt()
    {
        var sin = await SeedSinAsync(SinType.Ban, "spam");
        await PublishAsync("ban", sin.Id);
        this._bot.Rest.DeleteMessageByHand(BanLog,
            ulong.Parse(this._bot.Rest.PostsIn(BanLog).Single()["id"]!.ToString()));

        await PublishAsync("ban", sin.Id);
        await PublishAsync("ban", sin.Id);

        this._bot.Rest.PostsIn(BanLog).Count.ShouldBe(1);
    }

    [Fact]
    public async Task PublishBan_OfASinThatIsNotABan_IsNotFound()
    {
        var sin = await SeedSinAsync(SinType.Warn, "x");

        (await PublishAsync("ban", sin.Id)).Description.ShouldBe("Could not find a ban with that Sin Id.");
    }

    /// <summary>With no ban log configured, the reply says so and names the setting.</summary>
    [Fact]
    public async Task PublishBan_WithNoBanLog_SaysNoneIsSet()
    {
        await ConfigureAsync(null);
        var sin = await SeedSinAsync(SinType.Ban, "spam");

        (await PublishAsync("ban", sin.Id)).Description.ShouldBe(
            "No public ban log is set. Use `/ModSettings PublicBanLog` to set one.");
    }

    /// <summary>A ban log the bot can't send in is refused by Discord, and the boundary says what it needs.</summary>
    [Fact]
    public async Task PublishBan_ToAChannelTheBotCantSendIn_ShowsTheMissingPermissionsHelp()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild => guild.BotPermissions =
            FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission | FakeGuild.EmbedLinksPermission);
        await ConfigureAsync(Guild.Private);
        var sin = await SeedSinAsync(SinType.Ban, "spam");
        (await PublishAsync("ban", sin.Id)).Description.ShouldBe(
            $"I don't have permission to send a message in <#{Guild.Private.Id}>. I need **Send Messages**.");
    }

    /// <summary>Unban needs a pardon, and then publishes its reason and date.</summary>
    [Fact]
    public async Task PublishUnban_NeedsAPardon_ThenPublishesIt()
    {
        var sin = await SeedSinAsync(SinType.Ban, "spam");

        (await PublishAsync("unban", sin.Id)).Description
            .ShouldBe("The ban must be pardoned first before the unban can be published.");

        await this._bot.RunSlashCommandAndWaitAsync("pardon", Guild.Moderator,
            SlashOption.Integer("sin_id", sin.Id.Value), SlashOption.String("reason", "appealed"));
        await using var dbContext = database.CreateDbContext();
        var pardon = await dbContext.Pardons.SingleAsync(TestContext.Current.CancellationToken);

        (await PublishAsync("unban", sin.Id)).Description.ShouldBe($"Successfully published unban : {sin.Id}");
        var embed = this._bot.Rest.PostsIn(BanLog).ShouldHaveSingleItem()["embeds"]![0]!;
        embed["title"]!.GetValue<string>().ShouldBe("Unban");
        embed["description"]!.GetValue<string>().ShouldBe(
            $"**Date:** <t:{pardon.SetAt.ToUnixTimeSeconds()}:f>\n**User:** user1 ({Guild.User1.Id})\n**Reason:** appealed");
    }

    /// <summary>After a re-pardon, Unban publishes the latest reason with the first pardon's date.</summary>
    [Fact]
    public async Task PublishUnban_AfterARePardon_UsesTheLatestReasonAndTheFirstDate()
    {
        var sin = await SeedSinAsync(SinType.Ban, "spam");
        await this._bot.RunSlashCommandAndWaitAsync("pardon", Guild.Moderator,
            SlashOption.Integer("sin_id", sin.Id.Value), SlashOption.String("reason", "appealed"));
        await using (var dbContext = database.CreateDbContext())
            await dbContext.Pardons.ExecuteUpdateAsync(p => p.SetProperty(x => x.SetAt, x => x.SetAt.AddHours(-1)),
                TestContext.Current.CancellationToken);
        await this._bot.RunSlashCommandAndWaitAsync("pardon", Guild.Moderator,
            SlashOption.Integer("sin_id", sin.Id.Value), SlashOption.String("reason", "appeal accepted"));
        await using var read = database.CreateDbContext();
        var pardon = await read.Pardons.SingleAsync(TestContext.Current.CancellationToken);

        (await PublishAsync("unban", sin.Id)).Description.ShouldBe($"Successfully published unban : {sin.Id}");
        this._bot.Rest.PostsIn(BanLog).ShouldHaveSingleItem()["embeds"]![0]!["description"]!.GetValue<string>()
            .ShouldBe(
                $"**Date:** <t:{pardon.SetAt.ToUnixTimeSeconds()}:f>\n**User:** user1 ({Guild.User1.Id})\n**Reason:** appeal accepted");
    }

    /// <summary>A pardon with no reason still publishes, saying no reason was given.</summary>
    [Fact]
    public async Task PublishUnban_ForAPardonWithNoReason_SaysNoReasonGiven()
    {
        var sin = await SeedSinAsync(SinType.Ban, "spam");
        var pardonedAt = DateTimeOffset.UtcNow.AddDays(-1);
        await using (var seed = database.CreateDbContext())
        {
            seed.Pardons.Add(new Pardon
            {
                SinId = sin.Id, ModeratorId = new ModeratorId(Guild.Moderator.Id), SetAt = pardonedAt
            });
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        (await PublishAsync("unban", sin.Id)).Description.ShouldBe($"Successfully published unban : {sin.Id}");
        this._bot.Rest.PostsIn(BanLog).ShouldHaveSingleItem()["embeds"]![0]!["description"]!.GetValue<string>()
            .ShouldEndWith("**Reason:** No reason given");
    }

    [Fact]
    public async Task PublishKick_PostsAKickEmbed()
    {
        var sin = await SeedSinAsync(SinType.Kick, "rude");

        (await PublishAsync("kick", sin.Id)).Description.ShouldBe($"Successfully published kick : {sin.Id}");

        this._bot.Rest.PostsIn(BanLog).ShouldHaveSingleItem()["embeds"]![0]!["title"]!.GetValue<string>()
            .ShouldBe("Kick");
        await using var dbContext = database.CreateDbContext();
        (await dbContext.PublishedMessages.SingleAsync(TestContext.Current.CancellationToken)).PublishType.ShouldBe(
            PublishType.Kick);
    }

    [Fact]
    public async Task PublishBan_ForAUserWithNoUsernameHistory_StillPublishes()
    {
        var sin = await SeedSinAsync(SinType.Ban, "spam", new FakeUser(1_100_000_000_000_000_094, "stranger"), false);

        (await PublishAsync("ban", sin.Id)).Description.ShouldBe($"Successfully published ban : {sin.Id}");
    }

    [Theory]
    [InlineData("permission")]
    [InlineData("module")]
    public async Task Publish_NeedsManageMessagesAndTheModule(string missing)
    {
        var sin = await SeedSinAsync(SinType.Ban, "spam");
        if (missing == "module")
            await this._bot.SetModuleAsync(Module.Moderation, false);

        var reply = await this._bot.RunSlashCommandAndWaitAsync("publish",
            missing == "module" ? Guild.Moderator : Guild.User1,
            SlashOption.Subcommand("ban", SlashOption.Integer("sin_id", sin.Id.Value)));

        reply.Description.ShouldBe(missing == "module"
            ? "This module is disabled in this server."
            : "You do not have the required permissions to use this command.");
        this._bot.Rest.PostsIn(BanLog).ShouldBeEmpty();
    }

    private Task<FakeReply> PublishAsync(string type, SinId sinId)
        => this._bot.RunSlashCommandAndWaitAsync("publish", Guild.Moderator,
            SlashOption.Subcommand(type, SlashOption.Integer("sin_id", sinId.Value)));

    private async Task<Sin> SeedSinAsync(SinType type, string reason, FakeUser? user = null, bool withUsername = true)
    {
        var target = user ?? Guild.User1;
        var actor = new ModerationActor.Moderator(new ModeratorId(Guild.Admin.Id));
        var at = DateTimeOffset.UtcNow.AddHours(-1);
        var userId = new UserId(target.Id);
        var sin = (type switch
            {
                SinType.Ban => SinRows.Ban(actor, userId, GuildId, at),
                SinType.Kick => SinRows.Kick(actor, userId, GuildId, at),
                _ => SinRows.Warn(actor, userId, GuildId, at)
            }) with
            {
                ReasonHistory =
                [
                    new SinReasonHistory
                    {
                        SinId = default,
                        Reason = ModerationReason.Create(reason).ShouldSucceed(),
                        Actor = actor,
                        SetAt = at
                    }
                ]
            };
        await using var seed = database.CreateDbContext();
        seed.Sins.Add(sin);
        if (withUsername)
            seed.UsernameHistory.Add(new UsernameHistory
            {
                UserId = userId,
                Username = Username.Create(target.Username),
                Timestamp = DateTimeOffset.UtcNow.AddMinutes(1)
            });
        await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        return sin;
    }
}
