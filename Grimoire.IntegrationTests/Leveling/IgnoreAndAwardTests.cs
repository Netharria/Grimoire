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
    private GuildId GuildId => new(this.Guild.Id);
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
        var editor = await this.AddAsync([this.Guild.User1], this.Guild.KickerRoleId);

        GrimoireTestBot
            .TextOf(editor)
            .ShouldContain($"Added <@&{this.Guild.KickerRoleId}>, {this.Guild.User1.Mention}.");
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} added <@&{this.Guild.KickerRoleId}>, {this.Guild.User1.Mention} to the XP ignore list."
        );
        var ignored = await this._bot.IgnoredAsync();
        ignored
            .OfType<XpTarget.Member>()
            .ShouldHaveSingleItem()
            .Id.ShouldBe(new UserId(this.Guild.User1.Id));
        ignored
            .OfType<XpTarget.Role>()
            .ShouldHaveSingleItem()
            .Id.ShouldBe(new RoleId(this.Guild.KickerRoleId));
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "hello");
        await this._bot.SettleAsync();
        (await this.XpOfAsync(this.Guild.User1)).ShouldBe(0);
    }

    /// <summary>Removing a member lets their XP through again, and the editor says what was removed.</summary>
    [Fact]
    public async Task IgnoreRemove_LetsXpThroughAgain()
    {
        var editor = await this.AddAsync([this.Guild.User1]);

        editor = await this._bot.AnswerOfAsync(
            this._bot.ChooseMentionables(
                this.Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpm", "remove"),
                [this.Guild.User1]
            )
        );

        GrimoireTestBot.TextOf(editor).ShouldContain($"Removed {this.Guild.User1.Mention}.");
        (await this._bot.IgnoredAsync()).ShouldBeEmpty();
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "hello");
        (await this.XpOfAsync(this.Guild.User1, 1)).ShouldBeGreaterThan(0);
    }

    /// <summary>With a mix, only the real changes are saved and logged, and the rest are named.</summary>
    [Fact]
    public async Task IgnoreAdd_WithSomeAlreadyIgnored_ReportsBoth()
    {
        var editor = await this.AddAsync([this.Guild.User1]);

        editor = await this._bot.AnswerOfAsync(
            this._bot.ChooseMentionables(
                this.Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpm", "add"),
                [this.Guild.User1],
                this.Guild.KickerRoleId
            )
        );

        GrimoireTestBot
            .TextOf(editor)
            .ShouldContain(
                $"Added <@&{this.Guild.KickerRoleId}>.\n{this.Guild.User1.Mention} was already on the list."
            );
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} added <@&{this.Guild.KickerRoleId}> to the XP ignore list."
        );
        (
            await SettingsRows.LatestParsed<XpExclusions>(database.Rows, this.GuildId)
        ).Targets.Count.ShouldBe(2);
    }

    /// <summary>Picking only what's already ignored changes nothing and isn't logged.</summary>
    [Fact]
    public async Task IgnoreAdd_OfAnIgnoredItem_SavesNothing_AndLogsOnce()
    {
        var editor = await this.AddAsync([this.Guild.User1]);

        await this._bot.AnswerOfAsync(
            this._bot.ChooseMentionables(
                this.Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpm", "add"),
                [this.Guild.User1]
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
        (await this.ViewAsync()).Description.ShouldBe(
            "This server has no XP channel rules, and ignores no roles or users."
        );

    [Fact]
    public async Task IgnoreView_ListsChannelRulesRolesAndUsers()
    {
        await this._bot.IgnoreXpAsync(
            new XpTarget.Channel(new ChannelId(this.Guild.General.Id)),
            new XpTarget.Role(new RoleId(this.Guild.KickerRoleId)),
            new XpTarget.Member(new UserId(this.Guild.User1.Id))
        );

        var reply = await this.ViewAsync();

        reply.Embed!["author"]!["name"]!
            .GetValue<string>()
            .ShouldBe("XP channel rules, ignored roles and users");
        reply
            .Description.ShouldNotBeNull()
            .ShouldContain($"**Channels**\n{this.Guild.General.Mention} · ✖ Never earn");
        reply.Description.ShouldContain($"**Roles**\n<@&{this.Guild.KickerRoleId}>");
        reply.Description.ShouldContain($"**Users**\n<@{this.Guild.User1.Id}>");
    }

    /// <summary>One item per line: the paginator splits a long list across pages.</summary>
    [Fact]
    public async Task IgnoreView_WithHundredsOfItems_IsSplitAcrossPages()
    {
        await this._bot.IgnoreXpAsync(
            Enumerable
                .Range(0, 300)
                .Select(i =>
                    new XpTarget.Member(new UserId(1_100_000_000_000_100_000 + (ulong)i)).As()
                )
        );

        var reply = await this.ViewAsync();

        reply.Description.ShouldNotBeNull().Length.ShouldBeLessThanOrEqualTo(4096);
        reply.Description.ShouldContain("**Users**\n<@1100000000000100");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A channel can be given a Never earn rule, and the rule removed.</summary>
    [Fact]
    public async Task Ignore_AChannel_CanBeAddedAndRemoved()
    {
        var editor = await this._bot.OpenEditorAsync(
            this.Guild.Admin,
            "ignore",
            SlashOption.Subcommand("edit")
        );
        editor = await this._bot.AnswerOfAsync(
            this._bot.ChooseChannels(
                this.Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpch", "never"),
                this.Guild.General
            )
        );
        (await this._bot.IgnoredAsync()).ShouldHaveSingleItem().ShouldBeOfType<XpTarget.Channel>();

        await this._bot.AnswerOfAsync(
            this._bot.ChooseChannels(
                this.Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpch", "clear"),
                this.Guild.General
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
                this.Guild.Moderator,
                SlashOption.Subcommand("edit")
            )
        ).Description.ShouldBe("You do not have the required permissions to use this command.");

    [Fact]
    public async Task Award_AddsXp_AndIsLogged()
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "award",
            this.Guild.Moderator,
            SlashOption.User("user", this.Guild.User1),
            SlashOption.Integer("xp", 50)
        );

        reply.Description.ShouldStartWith($"{this.Guild.User1.Mention} has been awarded 50 xp.");
        (await this.XpOfAsync(this.Guild.User1)).ShouldBe(50);
        (await database.Rows.EntriesAsync(this.GuildId, type: XpSql.Types.Awarded))
            .ShouldHaveSingleItem()
            .Awarder.ShouldBe(new ModeratorId(this.Guild.Moderator.Id));
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.User1.Mention} has been awarded 50 xp by {this.Guild.Moderator.Mention}."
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
        await this.SeedXpAsync(this.Guild.User1, 50);

        var reply = await this.ReclaimAsync(option, amount);

        reply.Description.ShouldBe($"{taken} xp has been taken from {this.Guild.User1.Mention}.");
        (await this.XpOfAsync(this.Guild.User1)).ShouldBe(left);
        (await database.Rows.EntriesAsync(this.GuildId, type: XpSql.Types.Reclaimed))
            .ShouldHaveSingleItem()
            .Awarder.ShouldBe(new ModeratorId(this.Guild.Moderator.Id));
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{taken} xp has been taken from {this.Guild.User1.Mention} by {this.Guild.Moderator.Mention}."
        );
    }

    [Fact]
    public async Task Reclaim_FromAMemberWithNoXp_SaysSo() =>
        (await this.ReclaimAsync(XpOption.All, 0)).Description.ShouldBe(
            $"{this.Guild.User1.Mention} has no xp to take."
        );

    [Fact]
    public async Task Reclaim_AnAmountOfZero_IsRejected()
    {
        await this.SeedXpAsync(this.Guild.User1, 50);

        (await this.ReclaimAsync(XpOption.Amount, 0)).Description.ShouldBe(
            "Specify an amount greater than 0"
        );
        (await this.XpOfAsync(this.Guild.User1)).ShouldBe(50);
    }

    [Theory]
    [InlineData("award")]
    [InlineData("reclaim")]
    public async Task AwardAndReclaim_NeedManageMessages(string command) =>
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                command,
                this.Guild.User1,
                command == "award"
                    ? [SlashOption.User("user", this.Guild.Moderator), SlashOption.Integer("xp", 5)]
                    :
                    [
                        SlashOption.User("user", this.Guild.Moderator),
                        SlashOption.Enum("option", XpOption.All),
                    ]
            )
        ).Description.ShouldBe("You do not have the required permissions to use this command.");

    private Task<FakeReply> ViewAsync() =>
        this._bot.RunSlashCommandAndWaitAsync(
            "ignore",
            this.Guild.Admin,
            SlashOption.Subcommand("view")
        );

    /// <summary>Opens the members tab and adds <paramref name="users" /> and <paramref name="roles" />.</summary>
    private async Task<JsonObject> AddAsync(FakeUser[] users, params ulong[] roles)
    {
        var editor = await this._bot.OpenEditorAsync(
            this.Guild.Admin,
            "ignore",
            SlashOption.Subcommand("edit")
        );
        editor = await this._bot.AnswerOfAsync(
            this._bot.ClickButton(
                this.Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpm", "page")
            )
        );
        return await this._bot.AnswerOfAsync(
            this._bot.ChooseMentionables(
                this.Guild.Admin,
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
            this.Guild.Moderator,
            [
                SlashOption.User("user", this.Guild.User1),
                SlashOption.Enum("option", option),
                .. amount == 0
                    ? Array.Empty<SlashOption>()
                    : [SlashOption.Integer("amount", amount)],
            ]
        );

    private async Task SeedXpAsync(FakeUser user, int xp) =>
        await database.Rows.EarnAsync(this.GuildId, new UserId(user.Id), xp);

    private async Task<long> XpOfAsync(FakeUser user, int expectAtLeast = 0)
    {
        var entries = await GrimoireTestBot.EventuallyAsync(
            () => database.Rows.EntriesAsync(this.GuildId, new UserId(user.Id)),
            found => found.Count >= expectAtLeast
        );
        return entries.Sum(entry => entry.Xp);
    }
}
