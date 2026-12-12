// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.DependencyInjection;
using Grimoire.Settings.Domain.Documents;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     <c>/Diagnostics</c> Check and Ignore (Add, Remove, View), and the report that follows <c>/Mutes Create</c>.
///     The analysis itself is unit tested in <c>Features/Moderation/Diagnostics/</c>; these tests cover the commands,
///     the attached report file and the stored ignore list.
/// </summary>
[Collection("Test collection")]
public sealed class DiagnosticsTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string ReportFile = "server-diagnostics.txt";

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(this.Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>Check replies privately with a summary embed and the full report as a text file.</summary>
    [Fact]
    public async Task Check_RepliesPrivately_WithTheReportAttached()
    {
        var interaction = this._bot.RunSlashCommand("diagnostics", this.Guild.Admin, SlashOption.Subcommand("check"));

        var reply = await FakeReply.WaitForFinalAsync(this._bot.Rest, interaction,
            request => request.Files.ContainsKey(ReportFile));

        reply.IsEphemeral.ShouldBeTrue();
        reply.Embed!["title"]!.GetValue<string>().ShouldBe("Server diagnostics");
        var edits = this._bot.Rest.Requests.Where(interaction.IsOriginalResponseEdit).ToList();
        var steps = edits.Select(edit => edit.Json!["embeds"]![0]!["description"]!.GetValue<string>()).Take(3).ToList();
        steps[0].ShouldBe("Step 1 of 3: reading this server's settings, channels and roles…");
        steps[1].ShouldStartWith("Step 2 of 3: checking ");
        steps[2].ShouldBe("Step 3 of 3: working out what /Diagnostics Fix can do…");
        edits.Last().Files[ReportFile].ShouldNotBeNullOrWhiteSpace();
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>The report that follows /Mutes Create carries the same file.</summary>
    [Fact]
    public async Task MutesCreate_FollowsUpWithTheReport()
    {
        var interaction = this._bot.RunSlashCommand("mutes", this.Guild.Admin, SlashOption.Subcommand("create"));

        var followUp = await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Post
                                                                           && request.Path.EndsWith($"/{interaction.Token}", StringComparison.Ordinal),
            TimeSpan.FromSeconds(15));

        followUp.Json!["embeds"]![0]!["title"]!.GetValue<string>().ShouldBe("Server diagnostics");
        followUp.Files[ReportFile].ShouldNotBeNullOrWhiteSpace();
    }

    /// <summary>Add stores roles and members, confirms them, and logs it.</summary>
    [Fact]
    public async Task IgnoreAdd_StoresRolesAndMembers_AndLogs()
    {
        var reply = await this.IgnoreAsync("add",
            SlashOption.MentionableRole("items_0", this.Guild.ModeratorRoleId), SlashOption.MentionableUser("items_1", this.Guild.User1));

        var expected = $"<@&{this.Guild.ModeratorRoleId}> <@{this.Guild.User1.Id}> are now ignored by the diagnostics.";
        reply.Description.ShouldBe(expected);
        var stored = await this.StoredIgnoresAsync();
        stored.OfType<DiagnosticsTarget.Role>().Select(role => role.Id).ShouldBe([new RoleId(this.Guild.ModeratorRoleId)]);
        stored.OfType<DiagnosticsTarget.Member>().Select(member => member.Id).ShouldBe([new UserId(this.Guild.User1.Id)]);
        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>() == $"<@{this.Guild.Admin.Id}>: {expected}");
    }

    /// <summary>@everyone can't be ignored, and with nothing else given there's nothing to do.</summary>
    [Fact]
    public async Task IgnoreAdd_OfOnlyEveryone_Warns()
    {
        (await this.IgnoreAsync("add", SlashOption.MentionableRole("items_0", this.Guild.Id))).Description
            .ShouldBe("Only roles and members can be ignored. Administrator roles are always left out and @everyone cannot be.");
        (await this.StoredIgnoresAsync()).ShouldBeEmpty();
    }

    /// <summary>Adding what's already ignored, or removing what isn't, says so.</summary>
    [Fact]
    public async Task IgnoreAddAgain_AndRemoveOfSomethingNotIgnored_Explain()
    {
        await this.IgnoreAsync("add", SlashOption.MentionableUser("items_0", this.Guild.User1));

        (await this.IgnoreAsync("add", SlashOption.MentionableUser("items_0", this.Guild.User1))).Description
            .ShouldBe("Those roles and members are already ignored.");
        (await this.IgnoreAsync("remove", SlashOption.MentionableUser("items_0", this.Guild.Moderator))).Description
            .ShouldBe("None of those roles or members are ignored.");
    }

    /// <summary>Remove takes items off the list, and View shows what's left.</summary>
    [Fact]
    public async Task IgnoreRemove_TakesThemOff_AndViewShowsTheList()
    {
        await this.IgnoreAsync("add",
            SlashOption.MentionableRole("items_0", this.Guild.ModeratorRoleId), SlashOption.MentionableUser("items_1", this.Guild.User1));

        (await this.IgnoreAsync("remove", SlashOption.MentionableUser("items_0", this.Guild.User1))).Description
            .ShouldBe($"<@{this.Guild.User1.Id}> is no longer ignored by the diagnostics.");

        var view = await this._bot.RunSlashCommandAndWaitAsync("diagnostics", this.Guild.Admin,
            SlashOption.Group("ignore", SlashOption.Subcommand("view")));
        view.Embed!["title"]!.GetValue<string>().ShouldBe("Ignored by the diagnostics");
        var fields = view.Embed!["fields"]!.AsArray().ToDictionary(f => f!["name"]!.GetValue<string>(), f => f!["value"]!.GetValue<string>());
        fields["Roles"].ShouldBe($"<@&{this.Guild.ModeratorRoleId}>");
        fields["Members"].ShouldBe("None");
    }

    /// <summary>Every subcommand needs Manage Guild; the Ignore group also needs Moderation.</summary>
    [Fact]
    public async Task Diagnostics_NeedsManageGuild()
        => (await this._bot.RunSlashCommandAndWaitAsync("diagnostics", this.Guild.Moderator, SlashOption.Subcommand("check")))
            .Description.ShouldBe("You do not have the required permissions to use this command.");

    /// <summary>With Moderation off, Check runs and says it skipped Moderation; the Ignore group is refused.</summary>
    [Fact]
    public async Task WithModerationOff_CheckSkipsIt_AndIgnoreIsRefused()
    {
        await this._bot.SetModuleAsync(Module.Moderation, false);

        var interaction = this._bot.RunSlashCommand("diagnostics", this.Guild.Admin, SlashOption.Subcommand("check"));
        (await FakeReply.WaitForFinalAsync(this._bot.Rest, interaction, request => request.Files.ContainsKey(ReportFile)))
            .Description.ShouldBe("Moderation is off, so its checks were skipped.");
        (await this.IgnoreAsync("view")).Description.ShouldBe("This module is disabled in this server.");
    }

    /// <summary>The report is private, so run as text it only reacts 🔒.</summary>
    [Fact]
    public async Task Check_AsText_ReactsWithALock_AndSendsNothing()
    {
        var messageId = this._bot.SendMessage(this.Guild.Admin, this.Guild.General, "!diagnostics check");

        await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Put
            && request.Path == $"channels/{this.Guild.General.Id}/messages/{messageId}/reactions/🔒/@me");
    }

    /// <summary>The layout of a server the bot isn't in is NotFound, through DSharpPlus's API methods.</summary>
    [Fact]
    public async Task GetLayout_OfAServerTheBotIsNotIn_IsNotFound()
        => (await this._bot.RunEffectAsync(Functional.Effects.Effect.OrNone(
                Functional.Effects.Discord<Functional.Runtime.GrimoireRuntime>.GetLayout(new GuildId(this.Guild.Id + 12_345)))))
            .IsNone.ShouldBeTrue();

    private Task<FakeReply> IgnoreAsync(string subcommand, params SlashOption[] items)
        => this._bot.RunSlashCommandAndWaitAsync("diagnostics", this.Guild.Admin,
            SlashOption.Group("ignore", SlashOption.Subcommand(subcommand, items)));

    private async Task<IReadOnlySet<DiagnosticsTarget>> StoredIgnoresAsync()
        => (await this.Settings.GetDiagnosticsIgnoredItemsAsync(this.GuildId)).ShouldSucceed();
}
