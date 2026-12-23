// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.IntegrationTests.FakeDiscord;
using LanguageExt;

namespace Grimoire.IntegrationTests.CustomCommands;

/// <summary>
///     <c>/Commands</c> Forget, Learn, History, Stats and Leaderboard cases past what
///     <see cref="CustomCommandSettingsTests" /> covers.
/// </summary>
[Collection(TestCollections.CustomCommands)]
public sealed class CustomCommandManageGapTests(GrimoireCoreFactory database) : IAsyncLifetime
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
        await this._bot.SetModuleAsync(Module.Commands, true);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>Forgetting a restricted command removes its roles too.</summary>
    [Fact]
    public async Task Forget_ARestrictedCommand_RemovesItsRoles()
    {
        await LearnAsync("secret", "shh", [Guild.KickerRoleId]);

        (await CommandsAsync("forget", SlashOption.String("name", "secret"))).Description.ShouldBe(
            "Removed command secret"
        );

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
        await LearnAsync("hello", "Hello there!");
        await CommandsAsync("forget", SlashOption.String("name", "hello"));

        this._bot.SendMessage(Guild.User1, Guild.General, "!hello");

        (
            await this._bot.SentAfterSettlingAsync(request =>
                request.Method == HttpMethod.Post
                && request.Path == $"channels/{Guild.General.Id}/messages"
            )
        ).ShouldBeFalse();
    }

    /// <summary>A space in Forget's name is a DSharpPlus parse error.</summary>
    [Fact]
    public async Task Forget_ANameWithASpace_IsAParseError() =>
        (
            await CommandsAsync("forget", SlashOption.String("name", "two words"))
        ).Description.ShouldBe("Failed to parse name.");

    /// <summary>Forget, Learn and History need Manage Guild, which <c>mod</c> lacks.</summary>
    [Theory]
    [InlineData("forget")]
    [InlineData("learn")]
    [InlineData("history")]
    public async Task ManagingSubcommands_NeedManageGuild(string subcommand)
    {
        await LearnAsync("hello", "hi");

        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "commands",
                Guild.Moderator,
                SlashOption.Subcommand(subcommand, OptionsFor(subcommand))
            )
        ).Description.ShouldBe("You do not have the required permissions to use this command.");
        (await VersionsAsync("hello")).Count.ShouldBe(1);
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
        await LearnAsync("hello", "hi");
        await this._bot.SetModuleAsync(Module.Commands, false);

        (await CommandsAsync(subcommand, OptionsFor(subcommand))).Description.ShouldBe(
            "This module is disabled in this server."
        );
        (await VersionsAsync("hello")).Count.ShouldBe(1);
    }

    /// <summary>A member who can't run a restricted command doesn't see its stats.</summary>
    [Fact]
    public async Task Stats_OfARestrictedCommand_AreHiddenFromMembersWhoCannotRunIt()
    {
        await LearnAsync("secret", "shh", [Guild.ModeratorRoleId]);

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "commands",
            Guild.User1,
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
        await LearnAsync("secret", "shh", [Guild.ModeratorRoleId]);
        await LearnAsync("hello", "hi");
        foreach (var name in (string[])["secret", "hello"])
            await database.Rows.RecordUseAsync(
                GuildId,
                name,
                Guild.Moderator.Id,
                DateTimeOffset.UtcNow
            );

        var overall = await this._bot.RunSlashCommandAndWaitAsync(
            "commands",
            Guild.User1,
            SlashOption.Subcommand("leaderboard")
        );
        overall.Description.ShouldBe("**1.** `!hello` — 1 uses");
        overall.Embed!["footer"]!["text"]!.GetValue<string>().ShouldBe("1 commands, 1 uses");
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "commands",
                Guild.User1,
                SlashOption.Subcommand("leaderboard", SlashOption.String("name", "secret"))
            )
        ).Description.ShouldBe("No command named `secret` exists.");
        (await CommandsAsync("leaderboard"))
            .Description.ShouldNotBeNull()
            .ShouldContain("`!secret`");
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "commands",
                Guild.User1,
                SlashOption.Subcommand("leaderboard", SlashOption.String("name", "hello"))
            )
        ).Embed!["footer"]!["text"]!
            .GetValue<string>()
            .ShouldBe("1 total uses · #1 of 1 commands");
        (await CommandsAsync("leaderboard", SlashOption.String("name", "hello"))).Embed!["footer"]![
            "text"
        ]!
            .GetValue<string>()
            .ShouldBe("1 total uses · #1 of 2 commands");
    }

    /// <summary>The leaderboard of a command nobody has used says so.</summary>
    [Fact]
    public async Task Leaderboard_OfAnUnusedCommand_SaysSo()
    {
        await LearnAsync("hello", "hi");

        (
            await CommandsAsync("leaderboard", SlashOption.String("name", "hello"))
        ).Description.ShouldBe("Command `!hello` has not been used yet.");
    }

    private SlashOption[] OptionsFor(string subcommand) =>
        subcommand switch
        {
            "leaderboard" => [],
            _ => [SlashOption.String("name", "hello")],
        };

    private Task<FakeReply> CommandsAsync(string subcommand, params SlashOption[] options) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "commands",
            Guild.Admin,
            SlashOption.Subcommand(subcommand, options)
        );

    private Task LearnAsync(string name, string content, ulong[]? allow = null) =>
        this._bot.LearnCommandAsync(name, content, allow: allow);

    private Task<Seq<LearnedCommand>> VersionsAsync(string name) =>
        database.Rows.VersionsAsync(GuildId, name);
}
