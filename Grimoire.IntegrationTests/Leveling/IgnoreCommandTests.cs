// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.IntegrationTests.Database.SettingsLayer;
using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Leveling;

/// <summary>
///     <c>/Ignore</c> cases that <see cref="IgnoreAndAwardTests" /> doesn't cover: the option names, repeats, removing
///     what wasn't ignored, the empty View headings and the module
///     gate.
/// </summary>
[Collection(TestCollections.Leveling)]
public sealed class IgnoreCommandTests(GrimoireCoreFactory database) : IAsyncLifetime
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

    /// <summary>
    ///     Add and Remove register their user and role list under the same name, <c>items_0</c> to
    ///     <c>items_23</c>, read from the registration the bot sends at startup.
    /// </summary>
    [Fact]
    public void AddAndRemove_NameTheirListTheSame()
    {
        var add = MentionableOptionNames("add");
        var remove = MentionableOptionNames("remove");

        add.ShouldBe(Enumerable.Range(0, 24).Select(i => $"items_{i}"));
        remove.ShouldBe(add);
    }

    /// <summary>Ignoring someone already ignored says so and adds no row.</summary>
    [Fact]
    public async Task Add_SomeoneAlreadyIgnored_SaysSo_AndAddsNoRow()
    {
        (await AddAsync(Guild.User1)).Description.ShouldBe($"<@{Guild.User1.Id}> are now ignored for XP gain.");

        (await AddAsync(Guild.User1)).Description.ShouldBe($"<@{Guild.User1.Id}> were already ignored.");

        (await TrackedRowsAsync(Guild.User1.Id)).ShouldHaveSingleItem().ShouldBeOfType<XpTarget.Member>();
        (await Settings.GetAllIgnoredItems(GuildId, TestContext.Current.CancellationToken)).ShouldSucceed()
            .ShouldHaveSingleItem();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Removing someone who wasn't ignored says so and records nothing.</summary>
    [Fact]
    public async Task Remove_SomeoneNotIgnored_SaysSo_AndRecordsNothing()
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync("ignore", Guild.Admin,
            SlashOption.Subcommand("remove", SlashOption.MentionableUser("items_0", Guild.Moderator)));

        reply.Description.ShouldBe($"<@{Guild.Moderator.Id}> weren't ignored.");
        (await TrackedRowsAsync(Guild.Moderator.Id)).ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     Text <c>!ignore add</c> takes a channel, a role and a bare member id in one go, in any order.
    /// </summary>
    [Fact]
    public async Task TextAdd_TakesAChannelARoleAndAnId()
    {
        var embed = await TextAsync(
            $"!ignore add {Guild.LevelLog.Mention} <@&{Guild.ModeratorRoleId}> {Guild.User1.Id}");

        embed["description"]!.GetValue<string>().ShouldBe(
            $"{Guild.LevelLog.Mention} <@&{Guild.ModeratorRoleId}> <@{Guild.User1.Id}> are now ignored for XP gain.");
        var ignored = (await Settings.GetAllIgnoredItems(GuildId, TestContext.Current.CancellationToken))
            .ShouldSucceed();
        ignored.Count.ShouldBe(3);
    }

    /// <summary>With only users ignored, only the Users heading is shown.</summary>
    [Fact]
    public async Task View_WithOnlyUsers_ShowsOnlyTheUsersHeading()
    {
        await AddAsync(Guild.User1);

        var reply = await this._bot.RunSlashCommandAndWaitAsync("ignore", Guild.Admin, SlashOption.Subcommand("view"));

        reply.Description.ShouldBe($"**Users**\n<@{Guild.User1.Id}>");
    }

    /// <summary>With Leveling off, Add, Remove and View are refused.</summary>
    [Theory]
    [InlineData("add")]
    [InlineData("remove")]
    [InlineData("view")]
    public async Task WithLevelingDisabled_IsRefused(string subcommand)
    {
        await this._bot.SetModuleAsync(Module.Leveling, false);

        var reply = await this._bot.RunSlashCommandAndWaitAsync("ignore", Guild.Admin, subcommand == "view"
            ? SlashOption.Subcommand("view")
            : SlashOption.Subcommand(subcommand, SlashOption.MentionableUser("items_0", Guild.User1)));

        reply.Description.ShouldBe("This module is disabled in this server.");
        (await TrackedRowsAsync(Guild.User1.Id)).ShouldBeEmpty();
    }

    private Task<FakeReply> AddAsync(FakeUser user)
        => this._bot.RunSlashCommandAndWaitAsync("ignore", Guild.Admin,
            SlashOption.Subcommand("add", SlashOption.MentionableUser("items_0", user)));

    private string[] MentionableOptionNames(string subcommand)
        =>
        [
            .. this._bot.Rest.RegisteredCommands["ignore"]["options"]!.AsArray()
                .Single(option => option!["name"]!.GetValue<string>() == subcommand)!["options"]!.AsArray()
                .Where(option => option!["type"]!.GetValue<int>() == 9)
                .Select(option => option!["name"]!.GetValue<string>())
        ];

    /// <summary>The member's entry in the stored XP exclusions document, read past the cache.</summary>
    private async Task<List<XpTarget>> TrackedRowsAsync(ulong id)
    {
        await using var settings = database.CreateSettingsDbContext();
        return (await SettingsRows.LatestParsed<XpExclusions>(settings, GuildId, Token)).Targets
            .Where(target => target == new XpTarget.Member(new UserId(id)))
            .ToList();
    }

    private async Task<JsonNode> TextAsync(string content)
    {
        this._bot.SendMessage(Guild.Admin, Guild.General, content);
        var post = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post && request.Path == $"channels/{Guild.General.Id}/messages"
                                              && request.Json?["embeds"]?[0] is not null);
        return post.Json!["embeds"]![0]!;
    }
}
