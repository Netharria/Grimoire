// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.ComponentModel;
using DSharpPlus.Commands;
using DSharpPlus.Commands.ContextChecks;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Structs;
using LanguageExt;

namespace Grimoire.IntegrationTests.Shared.Boundary;

/// <summary>
///     A test-only ported command group, gated on its class, so the runner has to find the gate on the subcommand's
///     parent.
/// </summary>
[Command("gate_probe")]
[RequireGuild]
[ModuleGate(Module.Leveling)]
internal sealed class ModuleGateProbeCommands(CommandRunner runner)
{
    public const string Ran = "gate probe ran";

    [Command("run")]
    [Description("Test probe for the module gate.")]
    public Task RunAsync(CommandContext ctx)
        => runner.Run(ctx, _ => Eff<CommandRuntime, Reply>.Pure(Reply.Of(GrimoireColor.Green, Ran)));
}

/// <summary>The runner's module gate inside the real host.</summary>
[Collection(TestCollections.Serial)]
public sealed class ModuleGateTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database, unregisteredCommands: [typeof(ModuleGateProbeCommands)]);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    [Fact]
    public async Task AModuleThatIsOff_IsRefusedEphemerally_InRed_AndTheCommandDoesNotRun()
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync("gate_probe", Guild.User1,
            SlashOption.Subcommand("run"));

        reply.Description.ShouldBe("This module is disabled in this server.");
        reply.IsEphemeral.ShouldBeTrue();
        reply.WasDeferred.ShouldBeFalse();
    }

    [Fact]
    public async Task AModuleThatIsOn_LetsTheCommandRun()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);

        var reply = await this._bot.RunSlashCommandAndWaitAsync("gate_probe", Guild.User1,
            SlashOption.Subcommand("run"));

        reply.Description.ShouldBe(ModuleGateProbeCommands.Ran);
    }

    [Fact]
    public async Task AsText_AModuleThatIsOff_IsRefusedPublicly()
    {
        this._bot.SendMessage(Guild.User1, Guild.General, "!gate_probe run");

        var post = await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Post
                                                                       && request.Path ==
                                                                       $"channels/{Guild.General.Id}/messages");
        post.Json?["embeds"]?.AsArray().FirstOrDefault()?["description"]?.GetValue<string>()
            .ShouldBe("This module is disabled in this server.");
    }

    [Fact]
    public async Task AsText_AModuleThatIsOn_LetsTheCommandRun()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        this._bot.SendMessage(Guild.User1, Guild.General, "!gate_probe run");

        var post = await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Post
                                                                       && request.Path ==
                                                                       $"channels/{Guild.General.Id}/messages");
        post.Json?["embeds"]?.AsArray().FirstOrDefault()?["description"]?.GetValue<string>()
            .ShouldBe(ModuleGateProbeCommands.Ran);
    }
}
