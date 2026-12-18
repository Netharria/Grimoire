// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.RegularExpressions;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     <c>/Diagnostics Ignore Add|Remove|View</c>. The basic add, remove and view cases are in
///     <see cref="DiagnosticsTests" />; these cover the mixed inputs, the gates, the list's limits and failures.
/// </summary>
[Collection(TestCollections.Moderation)]
public sealed partial class DiagnosticsIgnoreTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string PermissionError = "You do not have the required permissions to use this command.";
    private const string ModuleDisabledError = "This module is disabled in this server.";

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>One item gets the singular reply, one row and a mod log line.</summary>
    [Fact]
    public async Task Add_OfOneItem_SaysIs_AndStoresOneRow()
    {
        var reply = await IgnoreAsync("add", SlashOption.MentionableUser("items_0", Guild.User1));

        var expected = $"{Guild.User1.Mention} is now ignored by the diagnostics.";
        reply.Description.ShouldBe(expected);
        reply.IsEphemeral.ShouldBeFalse();
        (await StoredAsync()).Single().ShouldBeOfType<DiagnosticsTarget.Member>();
        (await LastChangedByAsync()).ShouldBe(new ModeratorId(Guild.Admin.Id));
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>() == $"<@{Guild.Admin.Id}>: {expected}");
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>@everyone is skipped, the rest is added, and the reply says how many were skipped.</summary>
    [Fact]
    public async Task Add_WithEveryoneAmongOthers_SkipsIt_AndSaysSo()
    {
        var reply = await IgnoreAsync("add",
            SlashOption.MentionableRole("items_0", Guild.Id),
            SlashOption.MentionableRole("items_1", Guild.ModeratorRoleId));

        reply.Description.ShouldBe($"<@&{Guild.ModeratorRoleId}> is now ignored by the diagnostics.\n"
                                   + "Skipped 1 item(s) that are not roles or members.");
        (await StoredAsync()).Single().ShouldBeOfType<DiagnosticsTarget.Role>().Id
            .ShouldBe(new RoleId(Guild.ModeratorRoleId));
    }

    /// <summary>Only what isn't ignored yet is added and named.</summary>
    [Fact]
    public async Task Add_WithOneAlreadyIgnored_AddsAndNamesOnlyTheNewOne()
    {
        await IgnoreAsync("add", SlashOption.MentionableUser("items_0", Guild.User1));

        var reply = await IgnoreAsync("add",
            SlashOption.MentionableUser("items_0", Guild.User1), SlashOption.MentionableUser("items_1", Guild.Higher));

        reply.Description.ShouldBe($"{Guild.Higher.Mention} is now ignored by the diagnostics.");
        (await StoredAsync()).OfType<DiagnosticsTarget.Member>().Select(member => member.Id.Value)
            .ShouldBe([Guild.User1.Id, Guild.Higher.Id], true);
    }

    /// <summary>The same member twice in one call is added once.</summary>
    [Fact]
    public async Task Add_OfTheSameMemberTwice_AddsItOnce()
    {
        var reply = await IgnoreAsync("add",
            SlashOption.MentionableUser("items_0", Guild.User1), SlashOption.MentionableUser("items_1", Guild.User1));

        reply.Description.ShouldBe($"{Guild.User1.Mention} is now ignored by the diagnostics.");
        (await StoredAsync()).Count.ShouldBe(1);
    }

    /// <summary>An Administrator role is accepted and saved, though the report lists it only once.</summary>
    [Fact]
    public async Task Add_OfAnAdministratorRole_IsAccepted()
    {
        var reply = await IgnoreAsync("add", SlashOption.MentionableRole("items_0", Guild.AdminRoleId));

        reply.Description.ShouldBe($"<@&{Guild.AdminRoleId}> is now ignored by the diagnostics.");
        (await StoredAsync()).Single().ShouldBeOfType<DiagnosticsTarget.Role>().Id
            .ShouldBe(new RoleId(Guild.AdminRoleId));
    }

    /// <summary>Removing only @everyone is a private warning, with no mod log.</summary>
    [Fact]
    public async Task Remove_OfOnlyEveryone_Warns()
    {
        var reply = await IgnoreAsync("remove", SlashOption.MentionableRole("items_0", Guild.Id));

        reply.Description.ShouldBe("Only roles and members can be on the ignore list.");
        reply.IsEphemeral.ShouldBeTrue();
        (await this._bot.SentAfterSettlingAsync(this._bot.IsModLogPost)).ShouldBeFalse();
    }

    /// <summary>An empty list shows None for both.</summary>
    [Fact]
    public async Task View_OfAnEmptyList_ShowsNoneForBoth()
    {
        var view = await IgnoreAsync("view");

        view.IsEphemeral.ShouldBeFalse();
        Fields(view).ShouldBe(new Dictionary<string, string> { ["Roles"] = "None", ["Members"] = "None" });
    }

    /// <summary>Every Ignore subcommand needs Manage Guild and the Moderation module.</summary>
    [Theory]
    [InlineData("add", "permission")]
    [InlineData("remove", "permission")]
    [InlineData("view", "permission")]
    [InlineData("add", "module")]
    [InlineData("remove", "module")]
    [InlineData("view", "module")]
    public async Task Ignore_NeedsManageGuildAndTheModule(string subcommand, string missing)
    {
        if (missing == "module")
            await this._bot.SetModuleAsync(Module.Moderation, false);
        SlashOption[] items = subcommand == "view" ? [] : [SlashOption.MentionableUser("items_0", Guild.User1)];

        var reply = await this._bot.RunSlashCommandAndWaitAsync("diagnostics",
            missing == "module" ? Guild.Admin : Guild.Moderator,
            SlashOption.Group("ignore", SlashOption.Subcommand(subcommand, items)));

        reply.Description.ShouldBe(missing == "module" ? ModuleDisabledError : PermissionError);
        reply.IsEphemeral.ShouldBeTrue();
        (await StoredAsync()).ShouldBeEmpty();
    }

    /// <summary>
    ///     When Discord deletes an ignored role that is also a level reward, both come off, written by the bot, and the
    ///     mod log is told in one line. Other ignored items stay.
    /// </summary>
    [Fact]
    public async Task AnIgnoredRoleDeletedInDiscord_IsTakenOffTheList_AndTheModLogTold()
    {
        var roleId = this._bot.Rest.CreateRole("Temporary");
        await GrimoireTestBot.EventuallyAsync(() => Task.FromResult(Guild.HasRole(roleId)), found => found);
        await IgnoreAsync("add",
            SlashOption.MentionableRole("items_0", roleId), SlashOption.MentionableUser("items_1", Guild.User1));
        await this._bot.SetModuleAsync(Module.Leveling, true);
        (await Settings.SetRewardAsync(GuildId, new ModeratorId(Guild.Owner.Id), new RewardEntry(new RoleId(roleId), Level.FromDatabase(20), null), TestContext.Current.CancellationToken)).ShouldSucceed();

        this._bot.Rest.DeleteRole(roleId);

        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                     ==
                                                     "The reward role for level 20 (@Temporary) was deleted, so I removed the reward, and it's no longer "
                                                     + "ignored by the diagnostics.");
        (await StoredAsync()).ShouldHaveSingleItem().ShouldBeOfType<DiagnosticsTarget.Member>().Id
            .ShouldBe(new UserId(Guild.User1.Id));
        (await Settings.GetLevelingRewardsAsync(GuildId, TestContext.Current.CancellationToken))
            .ShouldSucceed().ShouldBeEmpty();
        Fields(await IgnoreAsync("view"))["Roles"].ShouldBe("None");
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Deleting a role that isn't ignored changes nothing and posts nothing.</summary>
    [Fact]
    public async Task DeletingARoleThatIsNotIgnored_PostsNothing()
    {
        var roleId = this._bot.Rest.CreateRole("Temporary");
        await GrimoireTestBot.EventuallyAsync(() => Task.FromResult(Guild.HasRole(roleId)), found => found);
        await IgnoreAsync("add", SlashOption.MentionableUser("items_0", Guild.User1));

        this._bot.Rest.DeleteRole(roleId);

        (await this._bot.SentAfterSettlingAsync(request => this._bot.IsModLogPost(request)
                                                           && request.Json?["embeds"]?[0]?["description"]
                                                               ?.GetValue<string>().Contains("no longer ignored",
                                                                   StringComparison.Ordinal) == true)).ShouldBeFalse();
        (await StoredAsync()).ShouldHaveSingleItem();
    }

    /// <summary>When the list can't be saved, Add gives the generic reply privately and logs nothing.</summary>
    [Fact]
    public async Task Add_WhenTheListCannotBeSaved_GivesTheGenericReplyPrivately()
    {
        await using (await database.RefuseSettingsInsertsAsync("GuildSettingRow"))
        {
            var reply = await IgnoreAsync("add", SlashOption.MentionableUser("items_0", Guild.User1));

            reply.Description.ShouldStartWith("Something went wrong while running `/Diagnostics Ignore Add`.");
            reply.IsEphemeral.ShouldBeTrue();
        }

        (await this._bot.SentAfterSettlingAsync(this._bot.IsModLogPost)).ShouldBeFalse();
        (await StoredAsync()).ShouldBeEmpty();
    }

    /// <summary>Each guild has its own list.</summary>
    [Fact]
    public async Task View_InAnotherGuild_ShowsThatGuildsList()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, secondGuild: true);
        await this._bot.ConfigureModerationAsync();
        var second = this._bot.SecondGuild!;
        await this._bot.ConfigureModerationAsync(second);
        await IgnoreAsync("add", SlashOption.MentionableRole("items_0", Guild.ModeratorRoleId));

        var view = await this._bot.RunSlashCommandAndWaitAsync(second.General, "diagnostics", Guild.Admin,
            SlashOption.Group("ignore", SlashOption.Subcommand("view")));

        Fields(view)["Roles"].ShouldBe("None");
        Fields(await IgnoreAsync("view"))["Roles"].ShouldBe($"<@&{Guild.ModeratorRoleId}>");
    }

    private Task<FakeReply> IgnoreAsync(string subcommand, params SlashOption[] items)
        => this._bot.RunSlashCommandAndWaitAsync("diagnostics", Guild.Admin,
            SlashOption.Group("ignore", SlashOption.Subcommand(subcommand, items)));

    /// <summary>The ignore list in the stored document, read past the cache.</summary>
    private async Task<IReadOnlySet<DiagnosticsTarget>> StoredAsync()
    {
        await using var context = database.CreateSettingsDbContext();
        return (await SettingsRows.LatestParsed<DiagnosticsIgnoreList>(context, GuildId,
            TestContext.Current.CancellationToken)).Targets;
    }

    /// <summary>Who wrote the latest version of the ignore list.</summary>
    private async Task<ModeratorId?> LastChangedByAsync()
    {
        await using var context = database.CreateSettingsDbContext();
        return (await SettingsRows.LatestDocument(context, GuildId, SettingsDocument.DiagnosticsIgnores,
            TestContext.Current.CancellationToken))?.SetBy;
    }

    private static Dictionary<string, string> Fields(FakeReply reply)
        => reply.Embed!["fields"]!.AsArray()
            .ToDictionary(field => field!["name"]!.GetValue<string>(), field => field!["value"]!.GetValue<string>());

    [GeneratedRegex(@"<@&\d+>")]
    private static partial Regex WholeRoleMention();
}
