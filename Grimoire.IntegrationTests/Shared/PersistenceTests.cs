// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.Features.Leveling;
using Grimoire.Features.Shared.Commands;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.IntegrationTests.Leveling;
using Grimoire.IntegrationTests.Logging;
using LevelOption = Grimoire.Features.Leveling.Settings.LevelSettingsOptions;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     Settings cache invalidation and restart persistence. Each cache test reads a setting first, so
///     the cache holds it, changes it through a command, and checks the next read sees the change. The module cache is
///     covered by <c>ModuleCommandsTests</c>.
/// </summary>
[Collection(TestCollections.SharedSettings)]
public sealed class PersistenceTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        await this.StartAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    private async Task StartAsync()
    {
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    [Fact]
    public async Task ChangingTheXpAmount_AppliesToTheNextMessage()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "first");
        (await this.WaitForXpAsync(this.Guild.User1)).ShouldBe(5);

        await this.AdminAsync(
            "level_settings",
            SlashOption.Subcommand(
                "set",
                SlashOption.Enum("setting", LevelOption.Amount),
                SlashOption.Integer("value", 12)
            )
        );
        this._bot.SendMessage(this.Guild.Moderator, this.Guild.General, "second");

        (await this.WaitForXpAsync(this.Guild.Moderator)).ShouldBe(12);
    }

    [Fact]
    public async Task AddingAReward_ShowsInTheNextLevelCheck()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        Field(await this.LevelEmbedAsync(), "Next Reward").ShouldBe("None");

        await this.AdminAsync(
            "rewards",
            SlashOption.Subcommand(
                "add",
                SlashOption.Role("role", this.Guild.KickerRoleId),
                SlashOption.Integer("level", 4)
            )
        );

        Field(await this.LevelEmbedAsync(), "Next Reward")
            .ShouldStartWith($"<@&{this.Guild.KickerRoleId}>");
    }

    [Fact]
    public async Task IgnoringAMember_AppliesToTheirNextMessage()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "first");
        (await this.WaitForXpAsync(this.Guild.User1)).ShouldBe(5);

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
        await this._bot.AnswerOfAsync(
            this._bot.ChooseMentionables(
                this.Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpm", "add"),
                [this.Guild.Moderator]
            )
        );
        this._bot.SendMessage(this.Guild.Moderator, this.Guild.General, "ignored");

        (await this._bot.AfterSettlingAsync(() => this.XpAsync(this.Guild.Moderator))).ShouldBe(0);
    }

    [Fact]
    public async Task ANeverLogRule_AppliesToTheNextMessage()
    {
        await this._bot.ConfigureMessageLogAsync();
        (
            await this.WaitForSavedAsync(
                this._bot.SendMessage(this.Guild.User1, this.Guild.General, "logged")
            )
        ).ShouldBeTrue();

        var editor = await this._bot.OpenEditorAsync(
            this.Guild.Admin,
            "log",
            SlashOption.Group("message", SlashOption.Subcommand("channels"))
        );
        await this._bot.AnswerOfAsync(
            this._bot.ChooseChannels(
                this.Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "mlog", "never"),
                this.Guild.General
            )
        );

        var hidden = this._bot.SendMessage(this.Guild.User1, this.Guild.General, "hidden");
        (await this._bot.AfterSettlingAsync(() => this.SavedAsync(hidden))).ShouldBeFalse();
    }

    /// <summary>Settings made through commands are still there after the bot restarts on the same database.</summary>
    [Fact]
    public async Task Settings_SurviveARestart()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        await this.AdminAsync(
            "level_settings",
            SlashOption.Subcommand(
                "set",
                SlashOption.Enum("setting", LevelOption.Base),
                SlashOption.Integer("value", 30)
            )
        );
        await this.AdminAsync(
            "level_settings",
            SlashOption.Subcommand(
                "log_set",
                SlashOption.Enum("option", ChannelOption.SelectChannel),
                SlashOption.Channel("channel", this.Guild.General)
            )
        );
        await this.AdminAsync(
            "rewards",
            SlashOption.Subcommand(
                "add",
                SlashOption.Role("role", this.Guild.KickerRoleId),
                SlashOption.Integer("level", 4)
            )
        );
        var before = (
            await this.AdminAsync("level_settings", SlashOption.Subcommand("view"))
        ).Description;

        await this._bot.DisposeAsync();
        await this.StartAsync();

        (
            await this.AdminAsync("level_settings", SlashOption.Subcommand("view"))
        ).Description.ShouldBe(before);
        before.ShouldNotBeNull().ShouldContain($"**Level-up log:** {this.Guild.General.Mention}");
        (await this.AdminAsync("rewards", SlashOption.Subcommand("view")))
            .Description.ShouldNotBeNull()
            .ShouldContain($"Level:4 Role:<@&{this.Guild.KickerRoleId}>");
    }

    private Task<FakeReply> AdminAsync(string command, params SlashOption[] options) =>
        this._bot.RunSlashCommandAndWaitAsync(command, this.Guild.Admin, options);

    private async Task<JsonNode> LevelEmbedAsync() =>
        (await this._bot.RunSlashCommandAndWaitAsync("level", this.Guild.User1)).Embed!;

    private Task<long> WaitForXpAsync(FakeUser user) =>
        GrimoireTestBot.EventuallyAsync(() => this.XpAsync(user), xp => xp > 0);

    private async Task<long> XpAsync(FakeUser user)
    {
        return (
            await database.Rows.EntriesAsync(
                new GuildId(this.Guild.Id),
                new UserId(user.Id),
                XpSql.Types.Earned
            )
        ).Sum(xp => xp.Xp);
    }

    private Task<bool> WaitForSavedAsync(ulong messageId) =>
        GrimoireTestBot.EventuallyAsync(() => this.SavedAsync(messageId), saved => saved);

    private async Task<bool> SavedAsync(ulong messageId) =>
        await database.Rows.IsSavedAsync(messageId);

    private static string Field(JsonNode embed, string name) =>
        embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)![
            "value"
        ]!.GetValue<string>();
}
