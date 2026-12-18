// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using Microsoft.Extensions.DependencyInjection;
using XpOption = Grimoire.Features.Leveling.Awards.XpOption;

namespace Grimoire.IntegrationTests.Leveling;

/// <summary>
///     The leveling <c>/Ignore</c> Add, Remove and View, and <c>/Award</c> and <c>/Reclaim</c>. Ignore's
///     options are mentionable, named <c>items_N</c> for Add and <c>item_N</c> for Remove.
/// </summary>
[Collection(TestCollections.Leveling)]
public sealed class IgnoreAndAwardTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(Guild.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Leveling, true);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>Ignoring a member stops their XP, and it's stored and logged.</summary>
    [Fact]
    public async Task IgnoreAdd_StopsXp_AndIsLogged()
    {
        var expected = $"<@{Guild.User1.Id}> <@&{Guild.KickerRoleId}> are now ignored for XP gain.";

        (await IgnoreAsync("add", SlashOption.MentionableUser("items_0", Guild.User1),
            SlashOption.MentionableRole("items_1", Guild.KickerRoleId))).Description.ShouldBe(expected);

        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                     == $"{Guild.Admin.Mention}: {expected}");
        var ignored =
            (await Settings.GetAllIgnoredItems(GuildId, TestContext.Current.CancellationToken)).ShouldSucceed();
        ignored.OfType<XpTarget.Member>().ShouldHaveSingleItem().Id.ShouldBe(new UserId(Guild.User1.Id));
        ignored.OfType<XpTarget.Role>().ShouldHaveSingleItem().Id.ShouldBe(new RoleId(Guild.KickerRoleId));
        this._bot.SendMessage(Guild.User1, Guild.General, "hello");
        await this._bot.SettleAsync();
        (await XpOfAsync(Guild.User1)).ShouldBe(0);
    }

    [Fact]
    public async Task IgnoreRemove_LetsXpThroughAgain()
    {
        await IgnoreAsync("add", SlashOption.MentionableUser("items_0", Guild.User1));

        await IgnoreAsync("remove", SlashOption.MentionableUser("items_0", Guild.User1));

        (await Settings.GetAllIgnoredItems(GuildId, TestContext.Current.CancellationToken)).ShouldSucceed()
            .ShouldBeEmpty();
        this._bot.SendMessage(Guild.User1, Guild.General, "hello");
        (await XpOfAsync(Guild.User1, 1)).ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task IgnoreRemove_SaysWhatIsNoLongerIgnored()
    {
        await IgnoreAsync("add", SlashOption.MentionableUser("items_0", Guild.User1));

        (await IgnoreAsync("remove", SlashOption.MentionableUser("items_0", Guild.User1))).Description
            .ShouldBe($"<@{Guild.User1.Id}> are no longer ignored for XP gain.");
    }

    /// <summary>Adding what's already ignored changes nothing, says so, and isn't logged.</summary>
    [Fact]
    public async Task IgnoreAdd_OfAnIgnoredItem_SaysSo_AndSavesNothing()
    {
        await IgnoreAsync("add", SlashOption.MentionableUser("items_0", Guild.User1));

        (await IgnoreAsync("add", SlashOption.MentionableUser("items_0", Guild.User1))).Description
            .ShouldBe($"<@{Guild.User1.Id}> were already ignored.");

        await using var settingsContext = database.CreateSettingsDbContext();
        (await SettingsRows.LatestParsed<XpExclusions>(settingsContext, GuildId, TestContext.Current.CancellationToken))
            .Targets.Count.ShouldBe(1);
        await this._bot.SettleAsync();
        this._bot.Rest.Requests.Count(request => this._bot.IsModLogPost(request)
                                                 && request.Body?.Contains("ignored for XP gain",
                                                     StringComparison.Ordinal) == true)
            .ShouldBe(1);
    }

    /// <summary>With a mix, only the real changes are saved and logged, and the rest are named.</summary>
    [Fact]
    public async Task IgnoreAdd_WithSomeAlreadyIgnored_ReportsBoth()
    {
        await IgnoreAsync("add", SlashOption.MentionableUser("items_0", Guild.User1));

        (await IgnoreAsync("add", SlashOption.MentionableUser("items_0", Guild.User1),
                SlashOption.MentionableRole("items_1", Guild.KickerRoleId))).Description
            .ShouldBe(
                $"<@&{Guild.KickerRoleId}> are now ignored for XP gain.\n<@{Guild.User1.Id}> were already ignored.");

        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                     == $"{Guild.Admin.Mention}: <@&{Guild.KickerRoleId}> are now ignored for XP gain.");
        await using var settingsContext = database.CreateSettingsDbContext();
        (await SettingsRows.LatestParsed<XpExclusions>(settingsContext, GuildId, TestContext.Current.CancellationToken))
            .Targets.Count.ShouldBe(2);
    }

    /// <summary>Removing what isn't ignored changes nothing and says so.</summary>
    [Fact]
    public async Task IgnoreRemove_OfAnItemNotIgnored_SaysSo_AndSavesNothing()
    {
        (await IgnoreAsync("remove", SlashOption.MentionableUser("items_0", Guild.User1))).Description
            .ShouldBe($"<@{Guild.User1.Id}> weren't ignored.");

        await using var settingsContext = database.CreateSettingsDbContext();
        (await SettingsRows.LatestParsed<XpExclusions>(settingsContext, GuildId, TestContext.Current.CancellationToken))
            .Targets.Count.ShouldBe(0);
    }

    [Fact]
    public async Task IgnoreView_WithNothingIgnored_SaysSo()
        => (await IgnoreAsync("view")).Description.ShouldBe(
            "This server does not have any ignored channels, roles or users.");

    [Fact]
    public async Task IgnoreView_ListsChannelsRolesAndUsers()
    {
        (await Settings.IgnoreXpAsync(GuildId, new ModeratorId(Guild.Owner.Id),
            new HashSet<XpTarget>
            {
                new XpTarget.Channel(new ChannelId(Guild.General.Id)),
                new XpTarget.Role(new RoleId(Guild.KickerRoleId)),
                new XpTarget.Member(new UserId(Guild.User1.Id))
            }, TestContext.Current.CancellationToken)).ShouldBeSaved();

        var reply = await IgnoreAsync("view");

        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Ignored Channels Roles and Users.");
        reply.Description.ShouldNotBeNull().ShouldContain($"**Channels**\n{Guild.General.Mention}");
        reply.Description.ShouldContain($"**Roles**\n<@&{Guild.KickerRoleId}>");
        reply.Description.ShouldContain($"**Users**\n<@{Guild.User1.Id}>");
    }

    /// <summary>One item per line: the paginator splits a long list across pages.</summary>
    [Fact]
    public async Task IgnoreView_WithHundredsOfItems_IsSplitAcrossPages()
    {
        (await Settings.IgnoreXpAsync(GuildId, new ModeratorId(Guild.Owner.Id), Enumerable.Range(0, 300)
            .Select(i => (XpTarget)new XpTarget.Member(new UserId(1_100_000_000_000_100_000 + (ulong)i)))
            .ToHashSet(), TestContext.Current.CancellationToken)).ShouldBeSaved();

        var reply = await IgnoreAsync("view");

        reply.Description.ShouldNotBeNull().Length.ShouldBeLessThanOrEqualTo(4096);
        reply.Description.ShouldContain("**Users**\n<@1100000000000100");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Add and Remove have their own optional channel option, besides the mentionable ones.</summary>
    [Theory]
    [InlineData("add")]
    [InlineData("remove")]
    public void Ignore_OffersAChannelOption(string subcommand)
    {
        var options = this._bot.Rest.RegisteredCommands["ignore"]["options"]!.AsArray()
            .Single(option => option!["name"]!.GetValue<string>() == subcommand)!["options"]!.AsArray();

        var channel = options.Single(option => option!["name"]!.GetValue<string>() == "channel")!;
        channel["type"]!.GetValue<int>().ShouldBe(7);
        options.ShouldAllBe(option => option!["required"] == null || !option["required"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Ignore_AChannel_CanBeAddedAndRemoved()
    {
        (await IgnoreAsync("add", SlashOption.Channel("channel", Guild.General))).Description
            .ShouldBe($"{Guild.General.Mention} are now ignored for XP gain.");
        (await Settings.GetAllIgnoredItems(GuildId, TestContext.Current.CancellationToken)).ShouldSucceed()
            .ShouldHaveSingleItem()
            .ShouldBeOfType<XpTarget.Channel>();

        (await IgnoreAsync("remove", SlashOption.Channel("channel", Guild.General))).Description
            .ShouldBe($"{Guild.General.Mention} are no longer ignored for XP gain.");
        (await Settings.GetAllIgnoredItems(GuildId, TestContext.Current.CancellationToken)).ShouldSucceed()
            .ShouldBeEmpty();
    }

    [Fact]
    public async Task IgnoreAdd_WithNothingSelected_SaysSo()
        => (await IgnoreAsync("add")).Description.ShouldBe("Name at least one channel, role or member.");

    [Fact]
    public async Task IgnoreAdd_ByAMemberWithoutManageGuild_IsRefused()
        => (await this._bot.RunSlashCommandAndWaitAsync("ignore", Guild.Moderator,
                SlashOption.Subcommand("add", SlashOption.MentionableUser("items_0", Guild.User1))))
            .Description.ShouldBe("You do not have the required permissions to use this command.");

    [Fact]
    public async Task Award_AddsXp_AndIsLogged()
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync("award", Guild.Moderator,
            SlashOption.User("user", Guild.User1), SlashOption.Integer("xp", 50));

        reply.Description.ShouldStartWith($"{Guild.User1.Mention} has been awarded 50 xp.");
        (await XpOfAsync(Guild.User1)).ShouldBe(50);
        await using (var dbContext = database.CreateDbContext())
            (await dbContext.XpHistory.OfType<AwardedXp>().SingleAsync(Token)).AwarderId.ShouldBe(
                new ModeratorId(Guild.Moderator.Id));
        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                     ==
                                                     $"{Guild.User1.Mention} has been awarded 50 xp by {Guild.Moderator.Mention}.");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(XpOption.Amount, 20, 20, 30)]
    [InlineData(XpOption.Amount, 80, 50, 0)]
    [InlineData(XpOption.All, 0, 50, 0)]
    public async Task Reclaim_TakesXp_NeverMoreThanTheyHave(XpOption option, int amount, int taken, int left)
    {
        await SeedXpAsync(Guild.User1, 50);

        var reply = await ReclaimAsync(option, amount);

        reply.Description.ShouldBe($"{taken} xp has been taken from {Guild.User1.Mention}.");
        (await XpOfAsync(Guild.User1)).ShouldBe(left);
        await using (var dbContext = database.CreateDbContext())
            (await dbContext.XpHistory.OfType<ReclaimedXp>().SingleAsync(Token)).ModeratorId
                .ShouldBe(new ModeratorId(Guild.Moderator.Id));
        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                     ==
                                                     $"{taken} xp has been taken from {Guild.User1.Mention} by {Guild.Moderator.Mention}.");
    }

    [Fact]
    public async Task Reclaim_FromAMemberWithNoXp_SaysSo()
        => (await ReclaimAsync(XpOption.All, 0)).Description.ShouldBe($"{Guild.User1.Mention} has no xp to take.");

    [Fact]
    public async Task Reclaim_AnAmountOfZero_IsRejected()
    {
        await SeedXpAsync(Guild.User1, 50);

        (await ReclaimAsync(XpOption.Amount, 0)).Description.ShouldBe("Specify an amount greater than 0");
        (await XpOfAsync(Guild.User1)).ShouldBe(50);
    }

    [Theory]
    [InlineData("award")]
    [InlineData("reclaim")]
    public async Task AwardAndReclaim_NeedManageMessages(string command)
        => (await this._bot.RunSlashCommandAndWaitAsync(command, Guild.User1, command == "award"
                ? [SlashOption.User("user", Guild.Moderator), SlashOption.Integer("xp", 5)]
                : [SlashOption.User("user", Guild.Moderator), SlashOption.Enum("option", XpOption.All)]))
            .Description.ShouldBe("You do not have the required permissions to use this command.");

    private Task<FakeReply> IgnoreAsync(string subcommand, params SlashOption[] options)
        => this._bot.RunSlashCommandAndWaitAsync("ignore", Guild.Admin, SlashOption.Subcommand(subcommand, options));

    private Task<FakeReply> ReclaimAsync(XpOption option, int amount)
        => this._bot.RunSlashCommandAndWaitAsync("reclaim", Guild.Moderator,
        [
            SlashOption.User("user", Guild.User1), SlashOption.Enum("option", option),
            .. amount == 0 ? Array.Empty<SlashOption>() : [SlashOption.Integer("amount", amount)]
        ]);

    private async Task SeedXpAsync(FakeUser user, int xp)
    {
        await using var seed = database.CreateDbContext();
        seed.XpHistory.Add(EarnedXp.Create(PositiveXpAmount.Create(xp).ShouldSucceed(), new UserId(user.Id), GuildId,
            DateTimeOffset.UtcNow.AddMinutes(-10)));
        await seed.SaveChangesAsync(Token);
    }

    private async Task<long> XpOfAsync(FakeUser user, int expectAtLeast = 0)
    {
        var entries = await GrimoireTestBot.EventuallyAsync(async () =>
        {
            await using var dbContext = database.CreateDbContext();
            return await dbContext.XpHistory.Where(xp => xp.UserId == new UserId(user.Id)).ToListAsync(Token);
        }, found => found.Count >= expectAtLeast);
        return entries.Sum(entry => entry switch
        {
            EarnedXp earned => earned.Xp.Value,
            AwardedXp awarded => awarded.Xp.Value,
            ReclaimedXp reclaimed => reclaimed.Xp.Value,
            _ => 0
        });
    }
}
