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

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     The spam filter's channel rules editor, end to end: the slash command, the text launcher, the menus, the stored
///     document, the mod log, and the rules taking effect.
/// </summary>
[Collection(TestCollections.Moderation)]
public sealed class SpamFilterChannelsTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
        {
            guild.SetParent(guild.General, guild.Category);
            guild.SetParent(guild.Announcements, guild.Category);
        });
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.AntiSpam, true);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>
    ///     Never on the category and Always on one channel in it: both stored in one document each, both in the mod log,
    ///     and the editor lists the channel under its category.
    /// </summary>
    [Fact]
    public async Task TheMenus_StoreTheRules_LogThem_AndRedrawTheTree()
    {
        var editor = await OpenAsync();
        ((int)editor["flags"]!.GetValue<long>() & 64).ShouldBe(64);

        editor = await this._bot.AnswerOfAsync(
            this._bot.ChooseChannels(
                Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "spam", "never"),
                Guild.Category
            )
        );
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>()
            == $"{Guild.Admin.Mention} set ✖ Never filter on {Guild.Category.Mention}."
        );
        editor = await this._bot.AnswerOfAsync(
            this._bot.ChooseChannels(
                Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "spam", "always"),
                Guild.General
            )
        );

        var rules = await RulesAsync();
        rules.Count.ShouldBe(2);
        rules[new ChannelId(Guild.Category.Id)].ShouldBe(ChannelRule.Never);
        rules[new ChannelId(Guild.General.Id)].ShouldBe(ChannelRule.Always);
        var text = GrimoireTestBot.TextOf(editor);
        text.ShouldContain($"📁 {Guild.Category.Mention} · ✖ Never filter");
        text.ShouldContain($"└ {Guild.General.Mention} · ✔ Always filter");
        text.ShouldContain($"└ and 1 more channel follows {Guild.Category.Mention}");
        text.ShouldContain($"✔ Always filter set on {Guild.General.Mention}.");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Removing a rule says what the channel follows now, and a second removal changes nothing.</summary>
    [Fact]
    public async Task Remove_SaysWhatTheChannelFollows_AndRepeatingItWritesNothing()
    {
        var editor = await OpenAsync();
        editor = await this._bot.AnswerOfAsync(
            this._bot.ChooseChannels(
                Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "spam", "never"),
                Guild.Category,
                Guild.General
            )
        );

        editor = await this._bot.AnswerOfAsync(
            this._bot.ChooseChannels(
                Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "spam", "clear"),
                Guild.General
            )
        );
        GrimoireTestBot
            .TextOf(editor)
            .ShouldContain(
                $"Removed the rule from {Guild.General.Mention}; it now follows {Guild.Category.Mention} (not filtered)."
            );
        var versions = await VersionCountAsync();

        editor = await this._bot.AnswerOfAsync(
            this._bot.ChooseChannels(
                Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "spam", "clear"),
                Guild.General
            )
        );

        GrimoireTestBot
            .TextOf(editor)
            .ShouldContain(
                $"{Guild.General.Mention} has no rule; it follows {Guild.Category.Mention}"
            );
        (await VersionCountAsync()).ShouldBe(versions);
    }

    /// <summary>The nearest rule wins: Always on a channel in a Never category is still filtered.</summary>
    [Fact]
    public async Task AnAlwaysChannelInANeverCategory_IsStillFiltered()
    {
        var editor = await OpenAsync();
        editor = await this._bot.AnswerOfAsync(
            this._bot.ChooseChannels(
                Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "spam", "never"),
                Guild.Category
            )
        );
        await this._bot.AnswerOfAsync(
            this._bot.ChooseChannels(
                Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "spam", "always"),
                Guild.General
            )
        );

        await this._bot.SettleAsync();
        var before = this._bot.Rest.Requests.Count(this._bot.IsModLogPost);

        for (var i = 0; i < 6; i++)
            this._bot.SendMessage(Guild.User1, Guild.Announcements, "buy cheap gold now");
        await this._bot.SettleAsync();
        this._bot.Rest.Requests.Count(this._bot.IsModLogPost)
            .ShouldBe(before, "the category's Never applies");

        for (var i = 0; i < 6; i++)
            this._bot.SendMessage(Guild.User1, Guild.General, "buy cheap gold now");
        (
            await GrimoireTestBot.EventuallyAsync(
                () => Task.FromResult(this._bot.Rest.Requests.Count(this._bot.IsModLogPost)),
                count => count > before
            )
        ).ShouldBeGreaterThan(before);
    }

    /// <summary>
    ///     The text command posts a public launcher; its button opens a private editor for whoever pressed it, and the
    ///     launcher stays as it was.
    /// </summary>
    [Fact]
    public async Task TheTextCommand_PostsALauncher_WhoseButtonOpensAPrivateEditor()
    {
        this._bot.SendMessage(Guild.Admin, Guild.General, "!spamfilter channels");
        var launcher = await GrimoireTestBot.EventuallyAsync(
            () =>
                Task.FromResult(
                    this._bot.Rest.PostsIn(Guild.General)
                        .FirstOrDefault(post =>
                            GrimoireTestBot.ComponentIds(post).Contains("spam:open:0")
                        )
                ),
            post => post is not null
        );

        var editor = await this._bot.AnswerOfAsync(
            this._bot.ClickButton(Guild.Admin, launcher!, "spam:open:0")
        );

        ((int)editor["flags"]!.GetValue<long>() & 64).ShouldBe(64);
        GrimoireTestBot.ComponentIdOf(editor, "spam", "never").ShouldStartWith("spam:never:0.");
        this._bot.Rest.PostsIn(Guild.General)
            .ShouldContain(post =>
                post["id"]!.ToString() == launcher!["id"]!.ToString()
                && GrimoireTestBot.ComponentIds(post).SequenceEqual(new[] { "spam:open:0" })
            );
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A member without Manage Channels is refused on someone's editor, and nothing is stored.</summary>
    [Fact]
    public async Task AMemberWithoutManageChannels_IsRefusedOnTheEditor()
    {
        var editor = await OpenAsync();

        var press = this._bot.ChooseChannels(
            Guild.User1,
            editor,
            GrimoireTestBot.ComponentIdOf(editor, "spam", "never"),
            Guild.General
        );

        (await this._bot.Rest.WaitForRequestAsync(press.IsCallback)).Json!["data"]!["embeds"]![0]![
            "description"
        ]!
            .GetValue<string>()
            .ShouldBe("You need the Manage Channels permission to do this.");
        (await RulesAsync()).ShouldBeEmpty();
    }

    /// <summary>With the spam filter off, the editor's menus are refused, and nothing is stored.</summary>
    [Fact]
    public async Task WithTheSpamFilterOff_TheMenusAreRefused()
    {
        var editor = await OpenAsync();
        await this._bot.SetModuleAsync(Module.AntiSpam, false);

        var press = this._bot.ChooseChannels(
            Guild.Admin,
            editor,
            GrimoireTestBot.ComponentIdOf(editor, "spam", "never"),
            Guild.General
        );

        await this._bot.Rest.WaitForRequestAsync(press.IsCallback);
        await this._bot.SettleAsync();
        (await RulesAsync()).ShouldBeEmpty();
    }

    /// <summary>View lists the rules as the editor does, and only this server's.</summary>
    [Fact]
    public async Task View_ListsTheTree()
    {
        var editor = await OpenAsync();
        await this._bot.AnswerOfAsync(
            this._bot.ChooseChannels(
                Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "spam", "never"),
                Guild.Forum
            )
        );

        var view = await this._bot.RunSlashCommandAndWaitAsync(
            "spam_filter",
            Guild.Admin,
            SlashOption.Subcommand("view")
        );

        view.Description.ShouldNotBeNull().ShouldContain($"{Guild.Forum.Mention} · ✖ Never filter");
    }

    private Task<JsonObject> OpenAsync() =>
        this._bot.OpenEditorAsync(Guild.Admin, "spam_filter", SlashOption.Subcommand("channels"));

    /// <summary>The rules in the guild's stored document, read past the cache.</summary>
    private async Task<Dictionary<ChannelId, ChannelRule>> RulesAsync()
    {
        return (
            await SettingsRows.LatestDocument(
                database.Rows,
                new GuildId(Guild.Id),
                SettingsDocument.SpamFilterOverrides
            )
        ).Match(
            latest =>
                latest
                    .Parse<SpamFilterOverrides>()
                    .Channels.Pairs.ToDictionary(pair => pair.Key, pair => pair.Value),
            () => []
        );
    }

    private async Task<int> VersionCountAsync()
    {
        return (
            await SettingsRows.LatestDocument(
                database.Rows,
                new GuildId(Guild.Id),
                SettingsDocument.SpamFilterOverrides
            )
        ).Match(latest => latest.Version, () => 0);
    }
}
