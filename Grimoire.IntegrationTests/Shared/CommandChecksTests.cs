// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.Settings;
using Grimoire.Features.Shared.Commands;
using Grimoire.Features.Shared.Modules;
using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     The shared context checks. A failed check is answered straight away with an ephemeral error, before the command
///     defers.
/// </summary>
[Collection(TestCollections.Shared)]
public sealed class CommandChecksTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string PermissionError =
        "You do not have the required permissions to use this command.";
    private const string ModuleDisabledError = "This module is disabled in this server.";

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    private static void ShouldBeModulesView(FakeReply reply)
    {
        var title = reply.Embed?["author"]?["name"]?.GetValue<string>();
        title.ShouldBe("Modules", reply.Message.ToJsonString());
    }

    private Task<FakeReply> ViewModulesAs(FakeUser user) =>
        this._bot.RunSlashCommandAndWaitAsync("modules", user, SlashOption.Subcommand("view"));

    /// <summary>The owner holds no role with ManageGuild, but the owner is always allowed.</summary>
    [Fact]
    public async Task Owner_IsAllowed_WithoutAnyRole() =>
        ShouldBeModulesView(await this.ViewModulesAs(this.Guild.Owner));

    [Fact]
    public async Task Administrator_IsAllowed_WithoutExplicitManageGuild() =>
        ShouldBeModulesView(await this.ViewModulesAs(this.Guild.Admin));

    [Theory]
    [InlineData("mod")]
    [InlineData("user1")]
    public async Task MemberWithoutManageGuild_GetsAnEphemeralPermissionError(string who)
    {
        var reply = await this.ViewModulesAs(
            who == "mod" ? this.Guild.Moderator : this.Guild.User1
        );

        reply.Description.ShouldBe(PermissionError);
        reply.IsEphemeral.ShouldBeTrue();
        reply.WasDeferred.ShouldBeFalse("checks run before the command body defers");
    }

    /// <summary>An exact ManageGuild role is enough, and permissions are read live.</summary>
    [Fact]
    public async Task ManageGuildRole_Allows_AndRemovingItDeniesAgain()
    {
        this.Guild.SetRoles(this.Guild.User1, this.Guild.ManagerRoleId);
        ShouldBeModulesView(await this.ViewModulesAs(this.Guild.User1));

        this.Guild.SetRoles(this.Guild.User1);
        (await this.ViewModulesAs(this.Guild.User1)).Description.ShouldBe(PermissionError);
    }

    /// <summary>No command is offered in DMs, so Discord never sends one from a DM.</summary>
    [Fact]
    public void NoCommand_IsAvailableInDirectMessages() =>
        this
            ._bot.Rest.RegisteredCommands.Where(command =>
                command.Value["dm_permission"]?.GetValue<bool>() != false
            )
            .Select(command => command.Key)
            .ShouldBeEmpty();

    /// <summary>One command per gated module, run by an admin so only the module check fails.</summary>
    [Theory]
    [InlineData("moderation")]
    [InlineData("leveling")]
    [InlineData("commands")]
    [InlineData("message log")]
    [InlineData("user log")]
    public async Task CommandInADisabledModule_GetsTheModuleDisabledError(string module)
    {
        var (command, options) = module switch
        {
            "moderation" => ("ban", [SlashOption.User("user", this.Guild.User1)]),
            "leveling" => ("level", Array.Empty<SlashOption>()),
            "commands" => (
                "commands",
                [SlashOption.Subcommand("stats", SlashOption.String("name", "hello"))]
            ),
            "message log" => (
                "log",
                [
                    SlashOption.Group(
                        "message",
                        SlashOption.Subcommand(
                            "set",
                            SlashOption.Enum("setting", MessageLogSetting.DeleteLog),
                            SlashOption.Enum("option", ChannelOption.Off)
                        )
                    ),
                ]
            ),
            "user log" => (
                "log",
                [
                    SlashOption.Group(
                        "user",
                        SlashOption.Subcommand(
                            "set",
                            SlashOption.Enum("setting", UserLogSetting.JoinLog),
                            SlashOption.Enum("option", ChannelOption.Off)
                        )
                    ),
                ]
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(module), module, null),
        };

        var reply = await this._bot.RunSlashCommandAndWaitAsync(command, this.Guild.Admin, options);

        reply.Description.ShouldBe(ModuleDisabledError);
        reply.IsEphemeral.ShouldBeTrue();
    }

    /// <summary>Enabling a module takes effect straight away, with no restart.</summary>
    [Fact]
    public async Task EnablingAModule_UnblocksItsCommandsImmediately()
    {
        await this._bot.SetModuleAsync(Module.Moderation, false);
        var warn = new[]
        {
            SlashOption.User("user", this.Guild.User1),
            SlashOption.String("reason", "test"),
        };
        (
            await this._bot.RunSlashCommandAndWaitAsync("warn", this.Guild.Moderator, warn)
        ).Description.ShouldBe(ModuleDisabledError);

        await this._bot.SetModuleAsync(Module.Moderation, true);

        var reply = await this._bot.RunSlashCommandAndWaitAsync("warn", this.Guild.Moderator, warn);
        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Warn");
    }

    /// <summary><c>/Modules</c> is not module gated, so it can't lock a guild out.</summary>
    [Fact]
    public async Task ModulesCommands_WorkWithEveryModuleDisabled()
    {
        foreach (
            var module in new[]
            {
                Module.Leveling,
                Module.UserLog,
                Module.Moderation,
                Module.MessageLog,
                Module.Commands,
                Module.AntiSpam,
            }
        )
            await this._bot.SetModuleAsync(module, false);

        ShouldBeModulesView(await this.ViewModulesAs(this.Guild.Admin));
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "modules",
                this.Guild.Admin,
                SlashOption.Subcommand(
                    "set",
                    SlashOption.Enum("module", ModuleChoice.Moderation),
                    SlashOption.Boolean("enable", true)
                )
            )
        ).Description.ShouldBe("Moderation is now on.");
    }
}
