// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;

namespace Grimoire.IntegrationTests.Leveling;

/// <summary>
///     <c>/Ignore</c> cases that <see cref="IgnoreAndAwardTests" /> doesn't cover: the option names, repeats, removing
///     what wasn't ignored, the empty View headings and the module
///     gate.
/// </summary>
[Collection(TestCollections.Leveling)]
/// <summary>The XP ignore editors: channel rules, and the members and roles list.</summary>
public sealed class IgnoreCommandTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.SetParent(guild.General, guild.Category)
        );
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Leveling, true);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>
    ///     The members tab adds a member and a role in one pick, and a second pick of the member says so and writes
    ///     nothing.
    /// </summary>
    [Fact]
    public async Task Members_AddOnce_AndSayWhatWasAlreadyThere()
    {
        var editor = await this.MembersAsync();

        editor = await this._bot.AnswerOfAsync(
            this._bot.ChooseMentionables(
                this.Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpm", "add"),
                [this.Guild.User1],
                this.Guild.ModeratorRoleId
            )
        );
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} added <@&{this.Guild.ModeratorRoleId}>, {this.Guild.User1.Mention} to the XP ignore list."
        );
        var version = await this.VersionAsync();

        editor = await this._bot.AnswerOfAsync(
            this._bot.ChooseMentionables(
                this.Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpm", "add"),
                [this.Guild.User1]
            )
        );

        GrimoireTestBot
            .TextOf(editor)
            .ShouldContain($"{this.Guild.User1.Mention} was already on the list.");
        (await this.VersionAsync()).ShouldBe(version);
        (await this.TrackedRowsAsync(this.Guild.User1.Id)).ShouldHaveSingleItem();
        (await this._bot.IgnoredAsync()).Count.ShouldBe(2);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Removing someone who wasn't ignored says so and records nothing.</summary>
    [Fact]
    public async Task Members_RemovingSomeoneNotIgnored_SaysSo_AndRecordsNothing()
    {
        var editor = await this.MembersAsync();

        editor = await this._bot.AnswerOfAsync(
            this._bot.ChooseMentionables(
                this.Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpm", "remove"),
                [this.Guild.Moderator]
            )
        );

        GrimoireTestBot
            .TextOf(editor)
            .ShouldContain($"{this.Guild.Moderator.Mention} wasn't on the list.");
        (await this.VersionAsync()).ShouldBe(0);
    }

    /// <summary>
    ///     Never earn on a category and Always earn on a channel in it are stored as rules, and the channel no longer
    ///     earns where its category doesn't.
    /// </summary>
    [Fact]
    public async Task Channels_StoreNeverAndAlwaysRules()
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
                this.Guild.Category
            )
        );
        editor = await this._bot.AnswerOfAsync(
            this._bot.ChooseChannels(
                this.Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpch", "always"),
                this.Guild.General
            )
        );

        (
            await SettingsRows.LatestParsed<XpExclusions>(database.Rows, this.GuildId)
        ).Channels.ShouldBe(
            Prelude.Map(
                (new ChannelId(this.Guild.Category.Id), ChannelRule.Never),
                (new ChannelId(this.Guild.General.Id), ChannelRule.Always)
            )
        );
        GrimoireTestBot
            .TextOf(editor)
            .ShouldContain($"└ {this.Guild.General.Mention} · ✔ Always earn");
    }

    /// <summary>The text command posts a public launcher whose button opens the editor privately.</summary>
    [Fact]
    public async Task TheTextCommand_PostsALauncher()
    {
        this._bot.SendMessage(this.Guild.Admin, this.Guild.General, "!ignore edit");
        var launcher = await GrimoireTestBot.EventuallyAsync(
            () =>
                Task.FromResult(
                    this._bot.Rest.PostsIn(this.Guild.General)
                        .FirstOrDefault(post =>
                            GrimoireTestBot.ComponentIds(post).Contains("xpch:open:0")
                        )
                ),
            post => post is not null
        );

        var editor = await this._bot.AnswerOfAsync(
            this._bot.ClickButton(this.Guild.Admin, launcher!, "xpch:open:0")
        );

        ((int)editor["flags"]!.GetValue<long>() & 64).ShouldBe(64);
        GrimoireTestBot.ComponentIdOf(editor, "xpch", "never").ShouldStartWith("xpch:never:0.");
    }

    /// <summary>View lists who is ignored.</summary>
    [Fact]
    public async Task View_ListsTheIgnoredMembers()
    {
        var editor = await this.MembersAsync();
        await this._bot.AnswerOfAsync(
            this._bot.ChooseMentionables(
                this.Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpm", "add"),
                [this.Guild.User1]
            )
        );

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "ignore",
            this.Guild.Admin,
            SlashOption.Subcommand("view")
        );

        reply.Description.ShouldNotBeNull().ShouldContain(this.Guild.User1.Mention);
    }

    /// <summary>With Leveling off, Edit and View are refused.</summary>
    [Theory]
    [InlineData("edit")]
    [InlineData("view")]
    public async Task WithLevelingDisabled_IsRefused(string subcommand)
    {
        await this._bot.SetModuleAsync(Module.Leveling, false);

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "ignore",
            this.Guild.Admin,
            SlashOption.Subcommand(subcommand)
        );

        reply.Description.ShouldBe("This module is disabled in this server.");
    }

    /// <summary>Opens the editor and switches to its members tab.</summary>
    private async Task<JsonObject> MembersAsync()
    {
        var editor = await this._bot.OpenEditorAsync(
            this.Guild.Admin,
            "ignore",
            SlashOption.Subcommand("edit")
        );
        return await this._bot.AnswerOfAsync(
            this._bot.ClickButton(
                this.Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "xpm", "page")
            )
        );
    }

    private async Task<int> VersionAsync() =>
        (
            await SettingsRows.LatestDocument(
                database.Rows,
                this.GuildId,
                SettingsDocument.XpExclusions
            )
        ).Match(row => row.Version, () => 0);

    /// <summary>The member's entry in the stored XP exclusions document, read past the cache.</summary>
    private async Task<List<XpTarget>> TrackedRowsAsync(ulong id)
    {
        return (await SettingsRows.LatestParsed<XpExclusions>(database.Rows, this.GuildId))
            .Targets.Where(target => target == new XpTarget.Member(new UserId(id)))
            .ToList();
    }
}
