// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.Features.Leveling;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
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

    /// <summary>Ignoring a member and a role stops their XP, and it's stored and logged.</summary>
    [Fact]
    public async Task IgnoreAdd_StopsXp_AndIsLogged()
    {
        var editor = await AddAsync([Guild.User1], Guild.KickerRoleId);

        GrimoireTestBot
            .TextOf(editor)
            .ShouldContain($"Added <@&{Guild.KickerRoleId}>, {Guild.User1.Mention}.");
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{Guild.Admin.Mention} added <@&{Guild.KickerRoleId}>, {Guild.User1.Mention} to the XP ignore list."
        );
        var ignored = await this._bot.IgnoredAsync();
        ignored
            .OfType<XpTarget.Member>()
            .ShouldHaveSingleItem()
            .Id.ShouldBe(new UserId(Guild.User1.Id));
        ignored
            .OfType<XpTarget.Role>()
            .ShouldHaveSingleItem()
            .Id.ShouldBe(new RoleId(Guild.KickerRoleId));
        this._bot.SendMessage(Guild.User1, Guild.General, "hello");
        await this._bot.SettleAsync();
        (await XpOfAsync(Guild.User1)).ShouldBe(0);
    }

    /// <summary>Removing a member lets their XP through again, and the editor says what was removed.</summary>
    [Fact]
    public async Task IgnoreRemove_LetsXpThroughAgain()
    {
        var editor = await AddAsync([Guild.User1]);

        editor = await this._bot.AnswerOfAsync(
            this._bot.ChooseMentionables(
                Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpm", "remove"),
                [Guild.User1]
            )
        );

        GrimoireTestBot.TextOf(editor).ShouldContain($"Removed {Guild.User1.Mention}.");
        (await this._bot.IgnoredAsync()).ShouldBeEmpty();
        this._bot.SendMessage(Guild.User1, Guild.General, "hello");
        (await XpOfAsync(Guild.User1, 1)).ShouldBeGreaterThan(0);
    }

    /// <summary>With a mix, only the real changes are saved and logged, and the rest are named.</summary>
    [Fact]
    public async Task IgnoreAdd_WithSomeAlreadyIgnored_ReportsBoth()
    {
        var editor = await AddAsync([Guild.User1]);

        editor = await this._bot.AnswerOfAsync(
            this._bot.ChooseMentionables(
                Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpm", "add"),
                [Guild.User1],
                Guild.KickerRoleId
            )
        );

        GrimoireTestBot
            .TextOf(editor)
            .ShouldContain(
                $"Added <@&{Guild.KickerRoleId}>.\n{Guild.User1.Mention} was already on the list."
            );
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{Guild.Admin.Mention} added <@&{Guild.KickerRoleId}> to the XP ignore list."
        );
        (
            await SettingsRows.LatestParsed<XpExclusions>(database.Rows, GuildId)
        ).Targets.Count.ShouldBe(2);
    }

    /// <summary>Picking only what's already ignored changes nothing and isn't logged.</summary>
    [Fact]
    public async Task IgnoreAdd_OfAnIgnoredItem_SavesNothing_AndLogsOnce()
    {
        var editor = await AddAsync([Guild.User1]);

        await this._bot.AnswerOfAsync(
            this._bot.ChooseMentionables(
                Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpm", "add"),
                [Guild.User1]
            )
        );

        await this._bot.SettleAsync();
        this._bot.Rest.Requests.Count(request =>
                this._bot.IsModLogPost(request)
                && request.Body?.Contains("XP ignore list", StringComparison.Ordinal) == true
            )
            .ShouldBe(1);
    }

    [Fact]
    public async Task IgnoreView_WithNothingIgnored_SaysSo() =>
        (await ViewAsync()).Description.ShouldBe(
            "This server has no XP channel rules, and ignores no roles or users."
        );

    [Fact]
    public async Task IgnoreView_ListsChannelRulesRolesAndUsers()
    {
        await this._bot.IgnoreXpAsync(
            new XpTarget.Channel(new ChannelId(Guild.General.Id)),
            new XpTarget.Role(new RoleId(Guild.KickerRoleId)),
            new XpTarget.Member(new UserId(Guild.User1.Id))
        );

        var reply = await ViewAsync();

        reply.Embed!["author"]!["name"]!
            .GetValue<string>()
            .ShouldBe("XP channel rules, ignored roles and users");
        reply
            .Description.ShouldNotBeNull()
            .ShouldContain($"**Channels**\n{Guild.General.Mention} · ✖ Never earn");
        reply.Description.ShouldContain($"**Roles**\n<@&{Guild.KickerRoleId}>");
        reply.Description.ShouldContain($"**Users**\n<@{Guild.User1.Id}>");
    }

    /// <summary>One item per line: the paginator splits a long list across pages.</summary>
    [Fact]
    public async Task IgnoreView_WithHundredsOfItems_IsSplitAcrossPages()
    {
        await this._bot.IgnoreXpAsync(
            Enumerable
                .Range(0, 300)
                .Select(i =>
                    (XpTarget)new XpTarget.Member(new UserId(1_100_000_000_000_100_000 + (ulong)i))
                )
        );

        var reply = await ViewAsync();

        reply.Description.ShouldNotBeNull().Length.ShouldBeLessThanOrEqualTo(4096);
        reply.Description.ShouldContain("**Users**\n<@1100000000000100");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A channel can be given a Never earn rule, and the rule removed.</summary>
    [Fact]
    public async Task Ignore_AChannel_CanBeAddedAndRemoved()
    {
        var editor = await this._bot.OpenEditorAsync(
            Guild.Admin,
            "ignore",
            SlashOption.Subcommand("edit")
        );
        editor = await this._bot.AnswerOfAsync(
            this._bot.ChooseChannels(
                Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpch", "never"),
                Guild.General
            )
        );
        (await this._bot.IgnoredAsync()).ShouldHaveSingleItem().ShouldBeOfType<XpTarget.Channel>();

        await this._bot.AnswerOfAsync(
            this._bot.ChooseChannels(
                Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpch", "clear"),
                Guild.General
            )
        );

        (await this._bot.IgnoredAsync()).ShouldBeEmpty();
    }

    /// <summary>Edit needs Manage Server.</summary>
    [Fact]
    public async Task IgnoreEdit_ByAMemberWithoutManageGuild_IsRefused() =>
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "ignore",
                Guild.Moderator,
                SlashOption.Subcommand("edit")
            )
        ).Description.ShouldBe("You do not have the required permissions to use this command.");

    [Fact]
    public async Task Award_AddsXp_AndIsLogged()
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "award",
            Guild.Moderator,
            SlashOption.User("user", Guild.User1),
            SlashOption.Integer("xp", 50)
        );

        reply.Description.ShouldStartWith($"{Guild.User1.Mention} has been awarded 50 xp.");
        (await XpOfAsync(Guild.User1)).ShouldBe(50);
        (await database.Rows.EntriesAsync(GuildId, type: XpSql.Types.Awarded))
            .ShouldHaveSingleItem()
            .Awarder.ShouldBe(new ModeratorId(Guild.Moderator.Id));
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{Guild.User1.Mention} has been awarded 50 xp by {Guild.Moderator.Mention}."
        );
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(XpOption.Amount, 20, 20, 30)]
    [InlineData(XpOption.Amount, 80, 50, 0)]
    [InlineData(XpOption.All, 0, 50, 0)]
    public async Task Reclaim_TakesXp_NeverMoreThanTheyHave(
        XpOption option,
        int amount,
        int taken,
        int left
    )
    {
        await SeedXpAsync(Guild.User1, 50);

        var reply = await ReclaimAsync(option, amount);

        reply.Description.ShouldBe($"{taken} xp has been taken from {Guild.User1.Mention}.");
        (await XpOfAsync(Guild.User1)).ShouldBe(left);
        (await database.Rows.EntriesAsync(GuildId, type: XpSql.Types.Reclaimed))
            .ShouldHaveSingleItem()
            .Awarder.ShouldBe(new ModeratorId(Guild.Moderator.Id));
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{taken} xp has been taken from {Guild.User1.Mention} by {Guild.Moderator.Mention}."
        );
    }

    [Fact]
    public async Task Reclaim_FromAMemberWithNoXp_SaysSo() =>
        (await ReclaimAsync(XpOption.All, 0)).Description.ShouldBe(
            $"{Guild.User1.Mention} has no xp to take."
        );

    [Fact]
    public async Task Reclaim_AnAmountOfZero_IsRejected()
    {
        await SeedXpAsync(Guild.User1, 50);

        (await ReclaimAsync(XpOption.Amount, 0)).Description.ShouldBe(
            "Specify an amount greater than 0"
        );
        (await XpOfAsync(Guild.User1)).ShouldBe(50);
    }

    [Theory]
    [InlineData("award")]
    [InlineData("reclaim")]
    public async Task AwardAndReclaim_NeedManageMessages(string command) =>
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                command,
                Guild.User1,
                command == "award"
                    ? [SlashOption.User("user", Guild.Moderator), SlashOption.Integer("xp", 5)]
                    :
                    [
                        SlashOption.User("user", Guild.Moderator),
                        SlashOption.Enum("option", XpOption.All),
                    ]
            )
        ).Description.ShouldBe("You do not have the required permissions to use this command.");

    private Task<FakeReply> ViewAsync() =>
        this._bot.RunSlashCommandAndWaitAsync(
            "ignore",
            Guild.Admin,
            SlashOption.Subcommand("view")
        );

    /// <summary>Opens the members tab and adds <paramref name="users" /> and <paramref name="roles" />.</summary>
    private async Task<JsonObject> AddAsync(FakeUser[] users, params ulong[] roles)
    {
        var editor = await this._bot.OpenEditorAsync(
            Guild.Admin,
            "ignore",
            SlashOption.Subcommand("edit")
        );
        editor = await this._bot.AnswerOfAsync(
            this._bot.ClickButton(
                Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpm", "page")
            )
        );
        return await this._bot.AnswerOfAsync(
            this._bot.ChooseMentionables(
                Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpm", "add"),
                users,
                roles
            )
        );
    }

    private Task<FakeReply> ReclaimAsync(XpOption option, int amount) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "reclaim",
            Guild.Moderator,
            [
                SlashOption.User("user", Guild.User1),
                SlashOption.Enum("option", option),
                .. amount == 0
                    ? Array.Empty<SlashOption>()
                    : [SlashOption.Integer("amount", amount)],
            ]
        );

    private async Task SeedXpAsync(FakeUser user, int xp) =>
        await database.Rows.EarnAsync(GuildId, new UserId(user.Id), xp);

    private async Task<long> XpOfAsync(FakeUser user, int expectAtLeast = 0)
    {
        var entries = await GrimoireTestBot.EventuallyAsync(
            () => database.Rows.EntriesAsync(GuildId, new UserId(user.Id)),
            found => found.Count >= expectAtLeast
        );
        return entries.Sum(entry => entry.Xp);
    }
}
