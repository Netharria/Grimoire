// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     <c>/Diagnostics</c> Check and Ignore (Add, Remove, View); Fix is in <c>DiagnosticsFixTests</c>.
///     The analysis itself is unit tested in <c>Features/Moderation/Diagnostics/</c>; these tests cover the commands,
///     the attached report file and the stored ignore list.
/// </summary>
[Collection(TestCollections.Moderation)]
public sealed class DiagnosticsTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string ReportFile = "server-diagnostics.md";
    private const ulong SendMessages = 1UL << 11;

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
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
        var interaction = this._bot.RunSlashCommand(
            "diagnostics",
            this.Guild.Admin,
            SlashOption.Subcommand("check")
        );

        var reply = await FakeReply.WaitForFinalAsync(this._bot.Rest, interaction, request =>
            request.Files.ContainsKey(ReportFile)
        );

        reply.IsEphemeral.ShouldBeTrue();
        reply.Embed!["title"]!.GetValue<string>().ShouldBe("Server diagnostics");
        var edits = this._bot.Rest.Requests.Where(interaction.IsOriginalResponseEdit).ToList();
        var steps = edits
            .Select(edit => edit.Json!["embeds"]![0]!["description"]!.GetValue<string>())
            .Take(3)
            .ToList();
        steps[0].ShouldBe("Step 1 of 3: reading this server's settings, channels and roles…");
        steps[1].ShouldStartWith("Step 2 of 3: checking ");
        steps[2].ShouldBe("Step 3 of 3: working out what /Diagnostics Fix can do…");
        edits.Last().Files[ReportFile].ShouldNotBeNullOrWhiteSpace();
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>The editor's add menu stores roles and members, says so, and logs it.</summary>
    [Fact]
    public async Task IgnoreAdd_StoresRolesAndMembers_AndLogs()
    {
        var editor = await this._bot.DiagnosticsIgnoreAsync(
            this.Guild.Admin,
            "add",
            [this.Guild.User1],
            this.Guild.ModeratorRoleId
        );

        GrimoireTestBot
            .TextOf(editor)
            .ShouldContain($"Added <@&{this.Guild.ModeratorRoleId}>, {this.Guild.User1.Mention}.");
        var stored = await this.StoredIgnoresAsync();
        stored
            .OfType<DiagnosticsTarget.Role>()
            .Select(role => role.Id)
            .ShouldBe([new RoleId(this.Guild.ModeratorRoleId)]);
        stored
            .OfType<DiagnosticsTarget.Member>()
            .Select(member => member.Id)
            .ShouldBe([new UserId(this.Guild.User1.Id)]);
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} added <@&{this.Guild.ModeratorRoleId}>, {this.Guild.User1.Mention} to the diagnostics ignore list."
        );
    }

    /// <summary>@everyone can't be ignored, and with nothing else picked there's nothing to do.</summary>
    [Fact]
    public async Task IgnoreAdd_OfOnlyEveryone_Warns()
    {
        var editor = await this._bot.DiagnosticsIgnoreAsync(
            this.Guild.Admin,
            "add",
            [],
            this.Guild.Id
        );

        GrimoireTestBot.TextOf(editor).ShouldContain("@everyone can't be on the list.");
        (await this.StoredIgnoresAsync()).ShouldBeEmpty();
    }

    /// <summary>Adding what's already ignored, or removing what isn't, says so.</summary>
    [Fact]
    public async Task IgnoreAddAgain_AndRemoveOfSomethingNotIgnored_Explain()
    {
        await this._bot.DiagnosticsIgnoreAsync(this.Guild.Admin, "add", [this.Guild.User1]);

        GrimoireTestBot
            .TextOf(
                await this._bot.DiagnosticsIgnoreAsync(this.Guild.Admin, "add", [this.Guild.User1])
            )
            .ShouldContain($"{this.Guild.User1.Mention} was already on the list.");
        GrimoireTestBot
            .TextOf(
                await this._bot.DiagnosticsIgnoreAsync(
                    this.Guild.Admin,
                    "remove",
                    [this.Guild.Moderator]
                )
            )
            .ShouldContain($"{this.Guild.Moderator.Mention} wasn't on the list.");
    }

    /// <summary>Remove takes items off the list, and View shows what's left.</summary>
    [Fact]
    public async Task IgnoreRemove_TakesThemOff_AndViewShowsTheList()
    {
        await this._bot.DiagnosticsIgnoreAsync(
            this.Guild.Admin,
            "add",
            [this.Guild.User1],
            this.Guild.ModeratorRoleId
        );

        GrimoireTestBot
            .TextOf(
                await this._bot.DiagnosticsIgnoreAsync(
                    this.Guild.Admin,
                    "remove",
                    [this.Guild.User1]
                )
            )
            .ShouldContain($"Removed {this.Guild.User1.Mention}.");

        var view = await this._bot.RunSlashCommandAndWaitAsync(
            "diagnostics",
            this.Guild.Admin,
            SlashOption.Group("ignore", SlashOption.Subcommand("view"))
        );
        view.Embed!["title"]!.GetValue<string>().ShouldBe("Ignored by the diagnostics");
        var fields = view.Embed!["fields"]!
            .AsArray()
            .ToDictionary(
                f => f!["name"]!.GetValue<string>(),
                f => f!["value"]!.GetValue<string>()
            );
        fields["Roles"].ShouldBe($"<@&{this.Guild.ModeratorRoleId}>");
        fields["Members"].ShouldBe("None");
    }

    /// <summary>Every subcommand needs Manage Guild; the Ignore group also needs Moderation.</summary>
    [Fact]
    public async Task Diagnostics_NeedsManageGuild() =>
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "diagnostics",
                this.Guild.Moderator,
                SlashOption.Subcommand("check")
            )
        ).Description.ShouldBe("You do not have the required permissions to use this command.");

    /// <summary>With Moderation off, Check runs and says it skipped Moderation; the Ignore group is refused.</summary>
    [Fact]
    public async Task WithModerationOff_CheckSkipsIt_AndIgnoreIsRefused()
    {
        await this._bot.SetModuleAsync(Module.Moderation, false);

        var interaction = this._bot.RunSlashCommand(
            "diagnostics",
            this.Guild.Admin,
            SlashOption.Subcommand("check")
        );
        (
            await FakeReply.WaitForFinalAsync(this._bot.Rest, interaction, request =>
                request.Files.ContainsKey(ReportFile)
            )
        ).Description!.ShouldContain("Moderation is off, so its checks were skipped.");
        (await this.IgnoreAsync("view")).Description.ShouldBe(
            "This module is disabled in this server."
        );
    }

    /// <summary>
    ///     A log channel whose overwrite denies the bot Embed Links is reported under General as automatic; a recorded
    ///     problem that still holds is shown, and one that is fixed is cleared from the database.
    /// </summary>
    [Fact]
    public async Task Check_ShowsALogTheBotCannotPostIn_AndRecentProblems()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
        {
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.EmbedLinksPermission
                | FakeGuild.ManageRolesPermission
                | SendMessages;
            guild.SetOverwrite(guild.ModLog.Id, guild.Bot.Id, 1, 0, FakeGuild.EmbedLinksPermission);
        });
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Moderation, false);
        var guild = new GuildId(this.Guild.Id);
        var at = DateTimeOffset.UtcNow.AddHours(-1);
        await this._bot.RunEffectAsync(
            Db<GrimoireRuntime>.Execute(
                GuildIssueSql.Record(GuildIssueCatalog.CannotReadAuditLog(guild), at)
            )
        );
        await this._bot.RunEffectAsync(
            Db<GrimoireRuntime>.Execute(
                GuildIssueSql.Record(
                    GuildIssueCatalog.CannotSendInChannel(
                        guild,
                        new ChannelId(this.Guild.General.Id)
                    ),
                    at
                )
            )
        );

        var interaction = this._bot.RunSlashCommand(
            "diagnostics",
            this.Guild.Admin,
            SlashOption.Subcommand("check")
        );
        var report = (
            await FakeReply.WaitForFinalAsync(this._bot.Rest, interaction, request =>
                request.Files.ContainsKey(ReportFile)
            )
        ).Description;

        report.ShouldStartWith(
            $"### General\n- I can't post the moderation log in <#{this.Guild.ModLog.Id}>: I need "
                + "**Embed Links** there. *Fix automatically:* run `/Diagnostics Fix`."
        );
        report.ShouldContain(
            "### Recent problems\nProblems I ran into in the past week that are still there, newest "
                + "first. I cleared 1 that is fixed now."
        );
        report.ShouldContain(GuildIssueCatalog.CannotReadAuditLog(guild).Summary);
        (
            await this._bot.RunEffectAsync(
                Db<GrimoireRuntime>.Query<RecordedIssueRow>(
                    GuildIssueSql.Recent(guild, at.AddDays(-1))
                )
            )
        )
            .Map(row => row.Code)
            .ShouldBe([GuildIssueCatalog.CannotReadAuditLog(guild).Code]);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>The report is private, so run as text it only reacts 🔒.</summary>
    [Fact]
    public async Task Check_AsText_ReactsWithALock_AndSendsNothing()
    {
        var messageId = this._bot.SendMessage(
            this.Guild.Admin,
            this.Guild.General,
            "!diagnostics check"
        );

        await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Put
            && request.Path
                == $"channels/{this.Guild.General.Id}/messages/{messageId}/reactions/🔒/@me"
        );
    }

    /// <summary>The layout of a server the bot isn't in is NotFound, through DSharpPlus's API methods.</summary>
    [Fact]
    public async Task GetLayout_OfAServerTheBotIsNotIn_IsNotFound() =>
        (
            await this._bot.RunEffectAsync(
                Effect.OrNone(
                    Discord<GrimoireRuntime>.GetLayout(new GuildId(this.Guild.Id + 12_345))
                )
            )
        ).IsNone.ShouldBeTrue();

    private Task<FakeReply> IgnoreAsync(string subcommand) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "diagnostics",
            this.Guild.Admin,
            SlashOption.Group("ignore", SlashOption.Subcommand(subcommand))
        );

    private async Task<IReadOnlySet<DiagnosticsTarget>> StoredIgnoresAsync() =>
        (
            await this._bot.RunEffectAsync(
                Settings<GrimoireRuntime>.Read<DiagnosticsIgnoreList>(this.GuildId)
            )
        ).Targets;
}
