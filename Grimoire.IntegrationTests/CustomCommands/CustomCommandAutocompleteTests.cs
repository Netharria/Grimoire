// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.CustomCommands;

/// <summary>
///     The command name autocomplete, <c>CommandNameChoices</c>, driven through <c>INTERACTION_CREATE</c> type 4.
/// </summary>
[Collection(TestCollections.CustomCommands)]
public sealed class CustomCommandAutocompleteTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database, secondGuild: true);
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Commands, true);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>With nothing typed, the first five by name, and placeholders shown in the label.</summary>
    [Fact]
    public async Task NameChoices_WithNothingTyped_AreTheFirstFiveByName_WithPlaceholderHints()
    {
        foreach (var name in new[] { "zeta", "alpha", "hug", "delta", "beta", "gamma", "omega" })
            await this.SeedVersionsAsync(
                this.Guild,
                name,
                1,
                DateTimeOffset.UtcNow.AddDays(-1),
                name == "hug" ? "%Mention gets a hug: %message" : "hi"
            );

        var choices = await this._bot.RunAutocompleteAndWaitAsync(
            "command",
            this.Guild.User1,
            "command_name",
            SlashOption.String("command_name", "")
        );

        choices.ShouldBe([
            new FakeChoice("alpha", "alpha"),
            new FakeChoice("beta", "beta"),
            new FakeChoice("delta", "delta"),
            new FakeChoice("gamma", "gamma"),
            new FakeChoice("hug <Mention> <Message>", "hug"),
        ]);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A typo still finds the command, by edit distance.</summary>
    [Fact]
    public async Task NameChoices_ForATypo_PutTheClosestNameFirst()
    {
        foreach (var name in new[] { "zeta", "alpha", "hug", "delta", "beta", "gamma", "omega" })
            await this.SeedVersionsAsync(this.Guild, name, 1, DateTimeOffset.UtcNow.AddDays(-1));

        var choices = await this._bot.RunAutocompleteAndWaitAsync(
            "command",
            this.Guild.User1,
            "command_name",
            SlashOption.String("command_name", "hgu")
        );

        choices[0].Value.ShouldBe("hug");
    }

    /// <summary>A word over 255 characters is cut before the query, and choices still appear.</summary>
    [Fact]
    public async Task NameChoices_ForA300CharacterWord_StillAppear()
    {
        await this.SeedVersionsAsync(this.Guild, "hello", 1, DateTimeOffset.UtcNow.AddDays(-1));

        var choices = await this._bot.RunAutocompleteAndWaitAsync(
            "command",
            this.Guild.User1,
            "command_name",
            SlashOption.String("command_name", new string('x', 300))
        );

        choices.ShouldBe([new FakeChoice("hello", "hello")]);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>The same provider serves the /Commands subcommands, such as Stats, for any member.</summary>
    [Fact]
    public async Task NameChoices_AreOfferedInTheCommandsSubcommands()
    {
        await this.SeedVersionsAsync(this.Guild, "hello", 1, DateTimeOffset.UtcNow.AddDays(-1));

        (
            await this._bot.RunAutocompleteAndWaitAsync(
                "commands",
                this.Guild.User1,
                "name",
                SlashOption.Subcommand("stats", SlashOption.String("name", "hel"))
            )
        ).ShouldBe([new FakeChoice("hello", "hello")]);
    }

    /// <summary>A forgotten command isn't offered.</summary>
    [Fact]
    public async Task NameChoices_LeaveOutAForgottenCommand()
    {
        await this.SeedVersionsAsync(this.Guild, "hello", 2, DateTimeOffset.UtcNow.AddDays(-1));
        await this.SeedVersionsAsync(this.Guild, "bye", 1, DateTimeOffset.UtcNow.AddDays(-1));
        (
            await this._bot.RunAutocompleteAndWaitAsync(
                "command",
                this.Guild.User1,
                "command_name",
                SlashOption.String("command_name", "")
            )
        )
            .Select(choice => choice.Value)
            .ShouldBe(["bye", "hello"]);

        await this._bot.RunSlashCommandAndWaitAsync(
            "commands",
            this.Guild.Admin,
            SlashOption.Subcommand("forget", SlashOption.String("name", "hello"))
        );

        (
            await this._bot.RunAutocompleteAndWaitAsync(
                "command",
                this.Guild.User1,
                "command_name",
                SlashOption.String("command_name", "")
            )
        )
            .Select(choice => choice.Value)
            .ShouldBe(["bye"]);
    }

    /// <summary>A member who can't run a restricted command isn't offered it.</summary>
    [Fact]
    public async Task NameChoices_LeaveOutRestrictedCommands_TheMemberCannotRun()
    {
        await this.SeedVersionsAsync(this.Guild, "hello", 1, DateTimeOffset.UtcNow.AddDays(-1));
        await this.SeedVersionsAsync(
            this.Guild,
            "secret",
            1,
            DateTimeOffset.UtcNow.AddDays(-1),
            allowRoleIds: [this.Guild.ModeratorRoleId]
        );

        (
            await this._bot.RunAutocompleteAndWaitAsync(
                "command",
                this.Guild.User1,
                "command_name",
                SlashOption.String("command_name", "")
            )
        )
            .Select(choice => choice.Value)
            .ShouldBe(["hello"]);
    }

    /// <summary>Another guild's commands are never offered.</summary>
    [Fact]
    public async Task NameChoices_LeaveOutOtherGuildsCommands()
    {
        await this.SeedVersionsAsync(this.Guild, "hello", 1, DateTimeOffset.UtcNow.AddDays(-1));
        await this.SeedVersionsAsync(
            this._bot.SecondGuild!,
            "elsewhere",
            1,
            DateTimeOffset.UtcNow.AddDays(-1)
        );

        (
            await this._bot.RunAutocompleteAndWaitAsync(
                "command",
                this.Guild.User1,
                "command_name",
                SlashOption.String("command_name", "")
            )
        )
            .Select(choice => choice.Value)
            .ShouldBe(["hello"]);
    }

    /// <summary>Saves <paramref name="count" /> versions an hour apart, by <c>admin</c>, with content "content 1" up.</summary>
    private async Task SeedVersionsAsync(
        FakeGuild guild,
        string name,
        int count,
        DateTimeOffset first,
        string? content = null,
        ulong[]? allowRoleIds = null
    )
    {
        for (var number = 1; number <= count; number++)
            await database.Rows.SaveCommandAsync(
                new GuildId(guild.Id),
                name,
                content ?? $"content {number}",
                new ModeratorId(guild.Admin.Id),
                first.AddHours(number - 1),
                allowRoleIds ?? []
            );
    }
}
