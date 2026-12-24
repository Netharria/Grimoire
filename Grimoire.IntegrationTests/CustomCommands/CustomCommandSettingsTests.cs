// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.FakeDiscord;
using LanguageExt;

namespace Grimoire.IntegrationTests.CustomCommands;

/// <summary>
///     <c>/Commands</c> Forget, Stats and Leaderboard, and what Learn and History refuse before opening (the editor
///     and the picker are <see cref="CommandEditorTests" />). Commands are saved as the editor's Save does, and usage
///     rows are seeded directly.
/// </summary>
[Collection(TestCollections.CustomCommands)]
public sealed class CustomCommandSettingsTests(GrimoireCoreFactory database) : IAsyncLifetime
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
        await this._bot.SetModuleAsync(Module.Commands, true);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    [Fact]
    public async Task History_OfAnUnknownCommand_SaysSo() =>
        (
            await this.CommandsAsync("history", SlashOption.String("name", "nope"))
        ).Description.ShouldBe("No command named `nope` exists.");

    [Fact]
    public async Task Forget_DeletesEveryVersionAndItsUsage()
    {
        await this.LearnAsync("hello", "first");
        await this.LearnAsync("hello", "second");
        await this.SeedUsageAsync("hello", (this.Guild.User1, 0));

        (
            await this.CommandsAsync("forget", SlashOption.String("name", "hello"))
        ).Description.ShouldBe("Removed command hello");

        (await this.VersionsAsync("hello")).ShouldBeEmpty();
        (
            await database.Rows.CountAsync(CustomCommandRows.CommandTable.CustomCommandUsages)
        ).ShouldBe(0);
    }

    [Fact]
    public async Task Forget_AnUnknownCommand_SaysItWasAlreadyForgotten() =>
        (
            await this.CommandsAsync("forget", SlashOption.String("name", "nope"))
        ).Description.ShouldBe("Command `nope` was already forgotten.");

    [Fact]
    public async Task Forget_IsLoggedWithTheBotsMention()
    {
        await this.LearnAsync("hello", "first");

        await this.CommandsAsync("forget", SlashOption.String("name", "hello"));

        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} asked {this.Guild.Bot.Mention} to forget command `hello`."
        );
    }

    [Fact]
    public async Task Stats_CountsUsesByPeriod_ListsTopUsers_AndRanksTheCommand()
    {
        await this.LearnAsync("hello", "hi");
        await this.LearnAsync("popular", "hey");
        await this.SeedUsageAsync(
            "hello",
            (this.Guild.User1, 0),
            (this.Guild.User1, 1),
            (this.Guild.User1, 40),
            (this.Guild.Moderator, 400)
        );
        await this.SeedUsageAsync(
            "popular",
            (this.Guild.User1, 0),
            (this.Guild.User1, 0),
            (this.Guild.User1, 0),
            (this.Guild.User1, 0),
            (this.Guild.User1, 0)
        );

        var embed = (
            await this._bot.RunSlashCommandAndWaitAsync(
                "commands",
                this.Guild.User1,
                SlashOption.Subcommand("stats", SlashOption.String("name", "hello"))
            )
        ).Embed!;

        embed["author"]!["name"]!.GetValue<string>().ShouldBe("Stats for !hello");
        (
            Field(embed, "Total Uses"),
            Field(embed, "Last 30 Days"),
            Field(embed, "Last Year")
        ).ShouldBe(("4", "2", "3"));
        Field(embed, "Last Used").ShouldStartWith("<t:");
        Field(embed, "Top Users").ShouldBe("**1.** user1 — 3 uses\n**2.** mod — 1 uses");
        Field(embed, "Popularity").ShouldBe("#2 of 2 commands");
    }

    [Fact]
    public async Task Stats_ForAnUnusedCommand_ShowsZeros()
    {
        await this.LearnAsync("hello", "hi");

        var embed = (await this.CommandsAsync("stats", SlashOption.String("name", "hello"))).Embed!;

        Field(embed, "Total Uses").ShouldBe("0");
        Field(embed, "Last Used").ShouldBe("Never");
        Field(embed, "Top Users").ShouldBe("No usage data yet.");
        Field(embed, "Popularity").ShouldBe("Not ranked until used");
    }

    [Fact]
    public async Task Leaderboard_RanksCommands_OrUsersOfOneCommand()
    {
        await this.LearnAsync("a", "a");
        await this.LearnAsync("b", "b");
        await this.SeedUsageAsync(
            "a",
            (this.Guild.User1, 0),
            (this.Guild.User1, 0),
            (this.Guild.Moderator, 0)
        );
        await this.SeedUsageAsync("b", (this.Guild.User1, 0));

        var overall = await this.CommandsAsync("leaderboard");
        overall.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Command Leaderboard");
        overall.Description.ShouldBe("**1.** `!a` — 3 uses\n**2.** `!b` — 1 uses");
        overall.Embed!["footer"]!["text"]!.GetValue<string>().ShouldBe("2 commands, 4 uses");

        var forA = await this.CommandsAsync("leaderboard", SlashOption.String("name", "a"));
        forA.Description.ShouldBe("**1.** user1 — 2 uses\n**2.** mod — 1 uses");
        forA.Embed!["footer"]!["text"]!
            .GetValue<string>()
            .ShouldBe("3 total uses · #1 of 2 commands");
        (await this.CommandsAsync("leaderboard", SlashOption.String("name", "b"))).Embed![
            "footer"
        ]!["text"]!
            .GetValue<string>()
            .ShouldBe("1 total uses · #2 of 2 commands");
    }

    [Fact]
    public async Task Leaderboard_WithNoUsage_SaysSo() =>
        (await this.CommandsAsync("leaderboard")).Description.ShouldBe(
            "No commands have been used yet."
        );

    [Theory]
    [InlineData("permission")]
    [InlineData("module")]
    public async Task Learn_NeedsManageGuildAndTheModule(string missing)
    {
        if (missing == "module")
            await this._bot.SetModuleAsync(Module.Commands, false);

        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "commands",
                missing == "module" ? this.Guild.Admin : this.Guild.Moderator,
                SlashOption.Subcommand("learn", SlashOption.String("name", "hello"))
            )
        ).Description.ShouldBe(
            missing == "module"
                ? "This module is disabled in this server."
                : "You do not have the required permissions to use this command."
        );
        (await this.VersionsAsync("hello")).ShouldBeEmpty();
    }

    /// <summary>Learn says what's wrong with a name, before opening anything.</summary>
    [Fact]
    public async Task Learn_WithABadName_SaysWhatIsWrong()
    {
        var interaction = this._bot.RunSlashCommand(
            "commands",
            this.Guild.Admin,
            SlashOption.Subcommand("learn", SlashOption.String("name", "two words"))
        );

        (await this._bot.Rest.WaitForRequestAsync(interaction.IsCallback)).Json!["data"]![
            "embeds"
        ]![0]!["description"]!
            .GetValue<string>()
            .ShouldBe("A command name cannot contain spaces.");
        this._bot.ModalOf(interaction).ShouldBeNull();
        (await database.Rows.CountAsync(CustomCommandRows.CommandTable.CustomCommands)).ShouldBe(0);
    }

    /// <summary>The name is registered as a string of 1 to 24 characters, which Discord's client enforces.</summary>
    [Fact]
    public void Learn_RegistersTheNameLength()
    {
        var name = this._bot.Rest.RegisteredCommands["commands"]["options"]!
            .AsArray()
            .Single(option => option!["name"]!.GetValue<string>() == "learn")!["options"]!
            .AsArray()
            .Single(option => option!["name"]!.GetValue<string>() == "name")!;

        (name["min_length"]!.GetValue<int>(), name["max_length"]!.GetValue<int>()).ShouldBe(
            (1, 24)
        );
    }

    /// <summary>Learn takes only the name: the text, format and roles are set in the editor.</summary>
    [Fact]
    public void Learn_RegistersOnlyTheName() =>
        this._bot.Rest.RegisteredCommands["commands"]["options"]!
            .AsArray()
            .Single(option => option!["name"]!.GetValue<string>() == "learn")!["options"]!
            .AsArray()
            .Select(option => option!["name"]!.GetValue<string>())
            .ShouldBe(["name"]);

    /// <summary>Revert is gone: History's picker restores a version.</summary>
    [Fact]
    public void Revert_IsNotRegistered() =>
        this._bot.Rest.RegisteredCommands["commands"]["options"]!
            .AsArray()
            .Select(option => option!["name"]!.GetValue<string>())
            .ShouldBe(["learn", "forget", "history", "stats", "leaderboard"], true);

    /// <summary>Forgetting a command that isn't there changes nothing and posts nothing to the mod log.</summary>
    [Fact]
    public async Task Forget_AnUnknownCommand_LogsNothing()
    {
        await this._bot.ConfigureModerationAsync();

        await this.CommandsAsync("forget", SlashOption.String("name", "nope"));

        (await this._bot.SentAfterSettlingAsync(this._bot.IsModLogPost)).ShouldBeFalse();
    }

    /// <summary>Stats for a name that was never created say so, as History does.</summary>
    [Fact]
    public async Task Stats_ForAnUnknownCommand_SaysSo() =>
        (
            await this.CommandsAsync("stats", SlashOption.String("name", "nope"))
        ).Description.ShouldBe("No command named `nope` exists.");

    /// <summary>The leaderboard of a name that was never created says it doesn't exist, not "not used yet".</summary>
    [Fact]
    public async Task Leaderboard_ForAnUnknownCommand_SaysItDoesNotExist() =>
        (
            await this.CommandsAsync("leaderboard", SlashOption.String("name", "nope"))
        ).Description.ShouldBe("No command named `nope` exists.");

    /// <summary>The footers count everything, not only the fifteen rows shown.</summary>
    [Fact]
    public async Task Leaderboard_Footers_CountPastTheFifteenShown()
    {
        var users = Enumerable
            .Range(0, 20)
            .Select(i => new FakeUser(1_100_000_000_000_011_000 + (ulong)i, $"u{i}"))
            .ToArray();
        await this.LearnAsync("hello", "hi");
        await this.SeedUsageAsync("hello", [.. users.Select(user => (user, 1))]);
        foreach (var i in Enumerable.Range(0, 20))
            await this.SeedUsageAsync($"cmd{i}", (this.Guild.User1, 1));

        (await this.CommandsAsync("leaderboard")).Embed!["footer"]!["text"]!
            .GetValue<string>()
            .ShouldBe("21 commands, 40 uses");
        (await this.CommandsAsync("leaderboard", SlashOption.String("name", "hello"))).Embed![
            "footer"
        ]!["text"]!
            .GetValue<string>()
            .ShouldBe("20 total uses · #1 of 21 commands");
    }

    /// <summary>Forgetting a restricted command removes its roles too.</summary>
    [Fact]
    public async Task Forget_ARestrictedCommand_RemovesItsRoles()
    {
        await this.LearnAsync("secret", "shh", [this.Guild.KickerRoleId]);

        (
            await this.CommandsAsync("forget", SlashOption.String("name", "secret"))
        ).Description.ShouldBe("Removed command secret");

        (await database.Rows.CountAsync(CustomCommandRows.CommandTable.CustomCommands)).ShouldBe(0);
        (
            await database.Rows.CountAsync(CustomCommandRows.CommandTable.CustomCommandsRole)
        ).ShouldBe(0);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A forgotten command doesn't run from text.</summary>
    [Fact]
    public async Task Forget_ThenTheTextTrigger_PostsNothing()
    {
        await this.LearnAsync("hello", "Hello there!");
        await this.CommandsAsync("forget", SlashOption.String("name", "hello"));

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "!hello");

        (
            await this._bot.SentAfterSettlingAsync(request =>
                request.Method == HttpMethod.Post
                && request.Path == $"channels/{this.Guild.General.Id}/messages"
            )
        ).ShouldBeFalse();
    }

    /// <summary>A space in Forget's name is a DSharpPlus parse error.</summary>
    [Fact]
    public async Task Forget_ANameWithASpace_IsAParseError() =>
        (
            await this.CommandsAsync("forget", SlashOption.String("name", "two words"))
        ).Description.ShouldBe("Failed to parse name.");

    /// <summary>Forget, Learn and History need Manage Guild, which <c>mod</c> lacks.</summary>
    [Theory]
    [InlineData("forget")]
    [InlineData("learn")]
    [InlineData("history")]
    public async Task ManagingSubcommands_NeedManageGuild(string subcommand)
    {
        await this.LearnAsync("hello", "hi");

        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "commands",
                this.Guild.Moderator,
                SlashOption.Subcommand(subcommand, OptionsFor(subcommand))
            )
        ).Description.ShouldBe("You do not have the required permissions to use this command.");
        (await this.VersionsAsync("hello")).Count.ShouldBe(1);
    }

    /// <summary>Every subcommand needs the Commands module.</summary>
    [Theory]
    [InlineData("forget")]
    [InlineData("learn")]
    [InlineData("history")]
    [InlineData("stats")]
    [InlineData("leaderboard")]
    public async Task EverySubcommand_NeedsTheModule(string subcommand)
    {
        await this.LearnAsync("hello", "hi");
        await this._bot.SetModuleAsync(Module.Commands, false);

        (await this.CommandsAsync(subcommand, OptionsFor(subcommand))).Description.ShouldBe(
            "This module is disabled in this server."
        );
        (await this.VersionsAsync("hello")).Count.ShouldBe(1);
    }

    /// <summary>A member who can't run a restricted command doesn't see its stats.</summary>
    [Fact]
    public async Task Stats_OfARestrictedCommand_AreHiddenFromMembersWhoCannotRunIt()
    {
        await this.LearnAsync("secret", "shh", [this.Guild.ModeratorRoleId]);

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "commands",
            this.Guild.User1,
            SlashOption.Subcommand("stats", SlashOption.String("name", "secret"))
        );

        reply.Embed?["author"]?["name"]?.GetValue<string>().ShouldNotBe("Stats for !secret");
        reply.Description.ShouldBe("No command named `secret` exists.");
    }

    /// <summary>
    ///     The leaderboard leaves out a restricted command for a member who can't run it, overall and by name, but
    ///     a member with Manage Guild still sees it.
    /// </summary>
    [Fact]
    public async Task Leaderboard_OfARestrictedCommand_IsHiddenFromMembersWhoCannotRunIt()
    {
        await this.LearnAsync("secret", "shh", [this.Guild.ModeratorRoleId]);
        await this.LearnAsync("hello", "hi");
        foreach (var name in (string[])["secret", "hello"])
            await database.Rows.RecordUseAsync(
                this.GuildId,
                name,
                this.Guild.Moderator.Id,
                DateTimeOffset.UtcNow
            );

        var overall = await this._bot.RunSlashCommandAndWaitAsync(
            "commands",
            this.Guild.User1,
            SlashOption.Subcommand("leaderboard")
        );
        overall.Description.ShouldBe("**1.** `!hello` — 1 uses");
        overall.Embed!["footer"]!["text"]!.GetValue<string>().ShouldBe("1 commands, 1 uses");
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "commands",
                this.Guild.User1,
                SlashOption.Subcommand("leaderboard", SlashOption.String("name", "secret"))
            )
        ).Description.ShouldBe("No command named `secret` exists.");
        (await this.CommandsAsync("leaderboard"))
            .Description.ShouldNotBeNull()
            .ShouldContain("`!secret`");
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "commands",
                this.Guild.User1,
                SlashOption.Subcommand("leaderboard", SlashOption.String("name", "hello"))
            )
        ).Embed!["footer"]!["text"]!
            .GetValue<string>()
            .ShouldBe("1 total uses · #1 of 1 commands");
        (await this.CommandsAsync("leaderboard", SlashOption.String("name", "hello"))).Embed![
            "footer"
        ]!["text"]!
            .GetValue<string>()
            .ShouldBe("1 total uses · #1 of 2 commands");
    }

    /// <summary>The leaderboard of a command nobody has used says so.</summary>
    [Fact]
    public async Task Leaderboard_OfAnUnusedCommand_SaysSo()
    {
        await this.LearnAsync("hello", "hi");

        (
            await this.CommandsAsync("leaderboard", SlashOption.String("name", "hello"))
        ).Description.ShouldBe("Command `!hello` has not been used yet.");
    }

    private Task<FakeReply> CommandsAsync(string subcommand, params SlashOption[] options) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "commands",
            this.Guild.Admin,
            SlashOption.Subcommand(subcommand, options)
        );

    private Task LearnAsync(string name, string content, ulong[]? allow = null) =>
        this._bot.LearnCommandAsync(name, content, allow: allow);

    private Task<Seq<LearnedCommand>> VersionsAsync(string name) =>
        database.Rows.VersionsAsync(this.GuildId, name);

    private async Task SeedUsageAsync(string name, params (FakeUser User, int DaysAgo)[] uses)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (use, index) in uses.Select((use, index) => (use, index)))
            await database.Rows.RecordUseAsync(
                this.GuildId,
                name,
                use.User.Id,
                now.AddDays(-use.DaysAgo).AddSeconds(-1).AddMilliseconds(-index)
            );
    }

    private static string Field(JsonNode embed, string name) =>
        embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)![
            "value"
        ]!.GetValue<string>();

    private static SlashOption[] OptionsFor(string subcommand) =>
        subcommand switch
        {
            "leaderboard" => [],
            _ => [SlashOption.String("name", "hello")],
        };
}
