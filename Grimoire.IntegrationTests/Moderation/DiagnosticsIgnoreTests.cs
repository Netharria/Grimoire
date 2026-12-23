// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using LanguageExt;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     <c>/Diagnostics Ignore Add|Remove|View</c>. The basic add, remove and view cases are in
///     <see cref="DiagnosticsTests" />; these cover the mixed inputs, the gates, the list's limits and failures.
/// </summary>
[Collection(TestCollections.Moderation)]
public sealed partial class DiagnosticsIgnoreTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string PermissionError =
        "You do not have the required permissions to use this command.";
    private const string ModuleDisabledError = "This module is disabled in this server.";

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>One pick is stored as one row, written by the presser, and logged.</summary>
    [Fact]
    public async Task Add_OfOneItem_StoresOneRow_AndLogs()
    {
        var editor = await AddAsync([Guild.User1]);

        GrimoireTestBot.TextOf(editor).ShouldContain($"Added {Guild.User1.Mention}.");
        ((int)editor["flags"]!.GetValue<long>() & 64).ShouldBe(64);
        (await StoredAsync()).Single().ShouldBeOfType<DiagnosticsTarget.Member>();
        (await LastChangedByAsync()).ShouldBe(new ModeratorId(Guild.Admin.Id));
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{Guild.Admin.Mention} added {Guild.User1.Mention} to the diagnostics ignore list."
        );
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>@everyone is dropped, and the rest is added.</summary>
    [Fact]
    public async Task Add_WithEveryoneAmongOthers_SkipsIt()
    {
        var editor = await AddAsync([], Guild.Id, Guild.ModeratorRoleId);

        GrimoireTestBot.TextOf(editor).ShouldContain($"Added <@&{Guild.ModeratorRoleId}>.");
        (await StoredAsync())
            .Single()
            .ShouldBeOfType<DiagnosticsTarget.Role>()
            .Id.ShouldBe(new RoleId(Guild.ModeratorRoleId));
    }

    /// <summary>Only what isn't ignored yet is added, and the rest is named as already there.</summary>
    [Fact]
    public async Task Add_WithOneAlreadyIgnored_AddsOnlyTheNewOne()
    {
        await AddAsync([Guild.User1]);

        var editor = await AddAsync([Guild.User1, Guild.Higher]);

        GrimoireTestBot
            .TextOf(editor)
            .ShouldContain(
                $"Added {Guild.Higher.Mention}.\n{Guild.User1.Mention} was already on the list."
            );
        (await StoredAsync())
            .OfType<DiagnosticsTarget.Member>()
            .Select(member => member.Id.Value)
            .ShouldBe([Guild.User1.Id, Guild.Higher.Id], true);
    }

    /// <summary>The same member twice in one pick is added once.</summary>
    [Fact]
    public async Task Add_OfTheSameMemberTwice_AddsItOnce()
    {
        await AddAsync([Guild.User1, Guild.User1]);

        (await StoredAsync()).Count.ShouldBe(1);
    }

    /// <summary>An Administrator role is accepted and saved, though the report lists it only once.</summary>
    [Fact]
    public async Task Add_OfAnAdministratorRole_IsAccepted()
    {
        await AddAsync([], Guild.AdminRoleId);

        (await StoredAsync())
            .Single()
            .ShouldBeOfType<DiagnosticsTarget.Role>()
            .Id.ShouldBe(new RoleId(Guild.AdminRoleId));
    }

    /// <summary>Removing only @everyone says it can't be on the list, and posts no mod log.</summary>
    [Fact]
    public async Task Remove_OfOnlyEveryone_Warns()
    {
        var editor = await this._bot.DiagnosticsIgnoreAsync(Guild.Admin, "remove", [], Guild.Id);

        GrimoireTestBot.TextOf(editor).ShouldContain("@everyone can't be on the list.");
        (await this._bot.SentAfterSettlingAsync(this._bot.IsModLogPost)).ShouldBeFalse();
    }

    /// <summary>An empty list shows None for both.</summary>
    [Fact]
    public async Task View_OfAnEmptyList_ShowsNoneForBoth()
    {
        var view = await IgnoreAsync("view");

        view.IsEphemeral.ShouldBeFalse();
        Fields(view)
            .ShouldBe(new Dictionary<string, string> { ["Roles"] = "None", ["Members"] = "None" });
    }

    /// <summary>Edit and View need Manage Guild and the Moderation module.</summary>
    [Theory]
    [InlineData("edit", "permission")]
    [InlineData("view", "permission")]
    [InlineData("edit", "module")]
    [InlineData("view", "module")]
    public async Task Ignore_NeedsManageGuildAndTheModule(string subcommand, string missing)
    {
        if (missing == "module")
            await this._bot.SetModuleAsync(Module.Moderation, false);

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "diagnostics",
            missing == "module" ? Guild.Admin : Guild.Moderator,
            SlashOption.Group("ignore", SlashOption.Subcommand(subcommand))
        );

        reply.Description.ShouldBe(missing == "module" ? ModuleDisabledError : PermissionError);
        reply.IsEphemeral.ShouldBeTrue();
        (await StoredAsync()).ShouldBeEmpty();
    }

    /// <summary>A member without Manage Server is refused on someone's editor, privately, and nothing is stored.</summary>
    [Fact]
    public async Task APressWithoutManageGuild_IsRefused()
    {
        var editor = await this._bot.OpenEditorAsync(
            Guild.Admin,
            "diagnostics",
            SlashOption.Group("ignore", SlashOption.Subcommand("edit"))
        );

        var press = this._bot.ChooseMentionables(
            Guild.Moderator,
            editor,
            GrimoireTestBot.ComponentIdOf(editor, "diag", "add"),
            [Guild.User1]
        );

        (await this._bot.Rest.WaitForRequestAsync(press.IsCallback)).Json!["data"]!["embeds"]![0]![
            "description"
        ]!
            .GetValue<string>()
            .ShouldBe("You need the Manage Server permission to do this.");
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
        await GrimoireTestBot.EventuallyAsync(
            () => Task.FromResult(Guild.HasRole(roleId)),
            found => found
        );
        await AddAsync([Guild.User1], roleId);
        await this._bot.SetModuleAsync(Module.Leveling, true);
        await this._bot.UpdateSettingAsync<LevelRewards>(rewards =>
            rewards
                .Set(
                    new RewardEntry(
                        new RoleId(roleId),
                        Level.FromDatabase(20),
                        Option<RewardMessage>.None
                    )
                )
                .Document
        );

        this._bot.Rest.DeleteRole(roleId);

        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == "The reward role for level 20 (@Temporary) was deleted, so I removed the reward, and it's no longer "
                + "ignored by the diagnostics."
        );
        (await StoredAsync())
            .ShouldHaveSingleItem()
            .ShouldBeOfType<DiagnosticsTarget.Member>()
            .Id.ShouldBe(new UserId(Guild.User1.Id));
        (
            await SettingsRows.LatestParsed<LevelRewards>(database.Rows, GuildId)
        ).Entries.ShouldBeEmpty();
        Fields(await IgnoreAsync("view"))["Roles"].ShouldBe("None");
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Deleting a role that isn't ignored changes nothing and posts nothing.</summary>
    [Fact]
    public async Task DeletingARoleThatIsNotIgnored_PostsNothing()
    {
        var roleId = this._bot.Rest.CreateRole("Temporary");
        await GrimoireTestBot.EventuallyAsync(
            () => Task.FromResult(Guild.HasRole(roleId)),
            found => found
        );
        await AddAsync([Guild.User1]);

        this._bot.Rest.DeleteRole(roleId);

        (
            await this._bot.SentAfterSettlingAsync(request =>
                this._bot.IsModLogPost(request)
                && request
                    .Json?["embeds"]?[0]?["description"]?.GetValue<string>()
                    .Contains("no longer ignored", StringComparison.Ordinal) == true
            )
        ).ShouldBeFalse();
        (await StoredAsync()).ShouldHaveSingleItem();
    }

    /// <summary>When the list can't be saved, a pick gives the generic reply privately and logs nothing.</summary>
    [Fact]
    public async Task Add_WhenTheListCannotBeSaved_GivesTheGenericReplyPrivately()
    {
        var editor = await this._bot.OpenEditorAsync(
            Guild.Admin,
            "diagnostics",
            SlashOption.Group("ignore", SlashOption.Subcommand("edit"))
        );
        await using (await database.RefuseSettingsInsertsAsync(SettingsTable.Documents))
        {
            var pick = this._bot.ChooseMentionables(
                Guild.Admin,
                editor,
                GrimoireTestBot.ComponentIdOf(editor, "diag", "add"),
                [Guild.User1]
            );
            var answer = (await this._bot.Rest.WaitForRequestAsync(pick.IsCallback)).Json!;

            answer["data"]!["embeds"]![0]!["description"]!
                .GetValue<string>()
                .ShouldStartWith("Something went wrong. It's been reported.");
            ((int)answer["data"]!["flags"]!.GetValue<long>() & 64).ShouldBe(64);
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
        await AddAsync([], Guild.ModeratorRoleId);

        var view = await this._bot.RunSlashCommandAndWaitAsync(
            second.General,
            "diagnostics",
            Guild.Admin,
            SlashOption.Group("ignore", SlashOption.Subcommand("view"))
        );

        Fields(view)["Roles"].ShouldBe("None");
        Fields(await IgnoreAsync("view"))["Roles"].ShouldBe($"<@&{Guild.ModeratorRoleId}>");
    }

    private Task<FakeReply> IgnoreAsync(string subcommand) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "diagnostics",
            Guild.Admin,
            SlashOption.Group("ignore", SlashOption.Subcommand(subcommand))
        );

    private Task<JsonObject> AddAsync(FakeUser[] users, params ulong[] roles) =>
        this._bot.DiagnosticsIgnoreAsync(Guild.Admin, "add", users, roles);

    /// <summary>The ignore list in the stored document, read past the cache.</summary>
    private async Task<IReadOnlySet<DiagnosticsTarget>> StoredAsync() =>
        (await SettingsRows.LatestParsed<DiagnosticsIgnoreList>(database.Rows, GuildId)).Targets;

    /// <summary>Who wrote the latest version of the ignore list.</summary>
    private async Task<ModeratorId?> LastChangedByAsync()
    {
        return (
            await SettingsRows.LatestDocument(
                database.Rows,
                GuildId,
                SettingsDocument.DiagnosticsIgnores
            )
        ).Match(latest => (ModeratorId?)latest.SetBy, () => null);
    }

    private static Dictionary<string, string> Fields(FakeReply reply) =>
        reply.Embed!["fields"]!
            .AsArray()
            .ToDictionary(
                field => field!["name"]!.GetValue<string>(),
                field => field!["value"]!.GetValue<string>()
            );

    [GeneratedRegex(@"<@&\d+>")]
    private static partial Regex WholeRoleMention();
}
