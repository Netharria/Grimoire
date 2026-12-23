// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.Features.Shared.Commands;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using ModuleArgument = Grimoire.Features.Shared.Modules.ModuleChoice;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     The user command channel bypass, purging a pinned message, and how general settings and module states survive
///     a restart, a direct database edit, the bot leaving and rejoining, and two writes at once.
/// </summary>
[Collection(TestCollections.Shared)]
public sealed class GeneralLeftoverTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        await StartAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    private async Task StartAsync()
    {
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    /// <summary>Manage Messages bypasses the user command channel, so a moderator's /Level elsewhere is public.</summary>
    [Fact]
    public async Task Level_ByAModerator_OutsideTheUserCommandChannel_IsPublic()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        await this._bot.SetUserCommandChannelAsync(Guild.General);

        (
            await this._bot.RunSlashCommandAndWaitAsync(Guild.ModLog, "level", Guild.Moderator)
        ).IsEphemeral.ShouldBeFalse();
        (
            await this._bot.RunSlashCommandAndWaitAsync(Guild.ModLog, "level", Guild.User1)
        ).IsEphemeral.ShouldBeTrue(
            "a member outside the user command channel gets a private reply"
        );
    }

    /// <summary>Purge has no pin exclusion, so a pinned message in range is deleted with the rest.</summary>
    [Fact]
    public async Task PurgeAll_DeletesPinnedMessagesToo()
    {
        var ids = this._bot.Rest.SeedHistory(
            Guild.General,
            [
                .. Enumerable
                    .Range(0, 5)
                    .Select(i => (Guild.User1, DateTimeOffset.UtcNow.AddMinutes(-60 + i))),
            ]
        );
        this._bot.Rest.PinInHistory(Guild.General, ids[2]);

        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "purge",
                Guild.Moderator,
                SlashOption.Subcommand("all", SlashOption.Integer("count", 5))
            )
        ).Description.ShouldBe("Purged 5 messages.");

        var bulk = this._bot.Rest.Requests.Single(request =>
            request.Method == HttpMethod.Post
            && request.Path == $"channels/{Guild.General.Id}/messages/bulk-delete"
        );
        bulk.Json!["messages"]!
            .AsArray()
            .Select(id => ulong.Parse(id!.ToString()))
            .ShouldContain(ids[2]);
        this._bot.Rest.HistoryIds(Guild.General).ShouldBeEmpty();
    }

    /// <summary>General settings and module states set by command are unchanged after a restart.</summary>
    [Fact]
    public async Task GeneralSettingsAndModules_SurviveARestart()
    {
        (
            await AdminAsync(
                "general_settings",
                SlashOption.Subcommand(
                    "user_commands",
                    SlashOption.Enum("option", ChannelOption.SelectChannel),
                    SlashOption.Channel("channel", Guild.General)
                )
            )
        )
            .Description.ShouldNotBeNull()
            .ShouldContain(Guild.General.Mention);
        await SetModuleAsync(ModuleArgument.Leveling, true);
        var settings = (
            await AdminAsync("general_settings", SlashOption.Subcommand("view"))
        ).Description;
        var modules = await ModulesViewAsync();

        await this._bot.DisposeAsync();
        await StartAsync();

        settings.ShouldBe(
            $"**Moderation log:** {Guild.ModLog.Mention}\n**User command channel:** {Guild.General.Mention}"
        );
        (await AdminAsync("general_settings", SlashOption.Subcommand("view"))).Description.ShouldBe(
            settings
        );
        modules.ShouldContain("**Leveling:** On");
        (await ModulesViewAsync()).ShouldBe(modules);
    }

    /// <summary>
    ///     A setting edited straight in the database isn't seen while the old value is cached, and is seen
    ///     after a restart.
    /// </summary>
    [Fact]
    public async Task AModuleStateEditedInTheDatabase_IsStaleUntilARestart()
    {
        await SetModuleAsync(ModuleArgument.Leveling, true);
        (await ModulesViewAsync()).ShouldContain("**Leveling:** On");

        var guildId = new GuildId(Guild.Id);
        var modules = await SettingsRows.LatestParsed<ModuleStates>(database.Rows, guildId);
        await SettingsRows.AddNextVersion(
            database.Rows,
            guildId,
            modules with
            {
                Leveling = false,
            }
        );

        (await ModulesViewAsync()).ShouldContain(
            "**Leveling:** On",
            customMessage: "the cached value is still read"
        );

        await this._bot.DisposeAsync();
        await StartAsync();

        (await ModulesViewAsync()).ShouldContain("**Leveling:** Off");
    }

    /// <summary>After the bot leaves a guild and is added back, /Modules View works and shows the old state.</summary>
    [Fact]
    public async Task AfterTheBotLeavesAndRejoins_ModulesViewStillWorks()
    {
        await SetModuleAsync(ModuleArgument.Leveling, true);

        this._bot.Gateway.Dispatch(
            "GUILD_DELETE",
            new JsonObject { ["id"] = FakeUser.Snowflake(Guild.Id), ["unavailable"] = false }
        );
        await this._bot.SettleAsync();
        this._bot.Gateway.Dispatch("GUILD_CREATE", Guild.GuildCreatePayload());
        await this._bot.SettleAsync();

        (await ModulesViewAsync()).ShouldContain("**Leveling:** On");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     Two admins setting the same module at once both get an answer, nothing errors, and the module ends
    ///     in the state of the newest stored row.
    /// </summary>
    [Fact]
    public async Task TwoModuleSetsAtOnce_BothComplete_AndTheNewestWriteWins()
    {
        var enable = this._bot.RunSlashCommand(
            "modules",
            Guild.Admin,
            SetOptions(ModuleArgument.Leveling, true)
        );
        var disable = this._bot.RunSlashCommand(
            "modules",
            Guild.Owner,
            SetOptions(ModuleArgument.Leveling, false)
        );

        (await FakeReply.WaitForAsync(this._bot.Rest, enable)).Description.ShouldBe(
            "Leveling is now on."
        );
        (await FakeReply.WaitForAsync(this._bot.Rest, disable)).Description.ShouldBeOneOf(
            "Leveling is now off.",
            "Leveling is already off."
        );

        var enabled = (
            await SettingsRows.LatestParsed<ModuleStates>(database.Rows, new GuildId(Guild.Id))
        ).Leveling;
        (await ModulesViewAsync()).ShouldContain($"**Leveling:** {(enabled ? "On" : "Off")}");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    private static SlashOption SetOptions(ModuleArgument module, bool enable) =>
        SlashOption.Subcommand(
            "set",
            SlashOption.Enum("module", module),
            SlashOption.Boolean("enable", enable)
        );

    private async Task SetModuleAsync(ModuleArgument module, bool enable) =>
        (await AdminAsync("modules", SetOptions(module, enable))).Description.ShouldBe(
            ModuleWording.Turned(module, enable)
        );

    private async Task<string> ModulesViewAsync() =>
        (await AdminAsync("modules", SlashOption.Subcommand("view"))).Description.ShouldNotBeNull();

    private Task<FakeReply> AdminAsync(string command, params SlashOption[] options) =>
        this._bot.RunSlashCommandAndWaitAsync(command, Guild.Admin, options);
}
