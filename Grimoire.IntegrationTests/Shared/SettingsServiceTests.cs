// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using Microsoft.Extensions.DependencyInjection;
using Option = Grimoire.Features.Leveling.Settings.LevelSettingsCommandGroup.LevelSettingsOptions;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>Spec 3.1 in the real host: <c>/settings history</c> (C7's smoke test) and the one settings cache.</summary>
[Collection("Test collection")]
public sealed class SettingsServiceTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    private async Task<Fin<A>> RunEffect<A>(Eff<GrimoireRuntime, A> effect)
    {
        using var envIO = EnvIO.New(token: TestContext.Current.CancellationToken);
        return await effect.RunAsync(new GrimoireRuntime(this._bot.Services.GetRequiredService<GrimoireEnv>()), envIO);
    }

    [Fact]
    public async Task History_ShowsEachChange_ByWhoMadeIt_NewestFirst_Privately()
    {
        await this._bot.SetModuleAsync(Module.Leveling, true);
        foreach (var (setting, value) in new[] { (Option.Amount, 10), (Option.Amount, 12) })
            await this._bot.RunSlashCommandAndWaitAsync("level_settings", this.Guild.Admin,
                SlashOption.Subcommand("set", SlashOption.Enum("setting", setting), SlashOption.Integer("value", value)));

        var reply = await this._bot.RunSlashCommandAndWaitAsync("settings", this.Guild.Admin,
            SlashOption.Subcommand("history", SlashOption.Enum("setting", SettingsHistoryChoice.Leveling)));

        reply.IsEphemeral.ShouldBeTrue();
        var page = reply.Description.ShouldNotBeNull();
        page.IndexOf("**v2**", StringComparison.Ordinal).ShouldBeLessThan(page.IndexOf("**v1**", StringComparison.Ordinal));
        page.ShouldContain("XP per message: 10 → 12");
        page.ShouldContain($"<@{this.Guild.Admin.Id}>");
    }

    [Fact]
    public async Task History_OfAnUntouchedDocument_SaysNothingChanged()
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync("settings", this.Guild.Admin,
            SlashOption.Subcommand("history", SlashOption.Enum("setting", SettingsHistoryChoice.Rewards)));

        reply.Description.ShouldBe("Nothing has been changed in the reward settings yet.");
    }

    /// <summary>Old and new code share one cache (plan rule 2): a write through either is seen by the other at once.</summary>
    [Fact]
    public async Task AWriteThroughTheBridge_IsSeenByTheEffect_AndTheReverse()
    {
        var bridge = this._bot.Services.GetRequiredService<SettingsModule>();
        (await bridge.IsModuleEnabled(Module.UserLog, this.GuildId, TestContext.Current.CancellationToken))
            .ShouldSucceed().ShouldBeFalse();
        (await this.RunEffect(Settings<GrimoireRuntime>.IsEnabled(this.GuildId, Module.UserLog))).ShouldSucceed()
            .ShouldBeFalse();

        await bridge.SetModuleState(Module.UserLog, this.GuildId, new ModeratorId(1), true,
            TestContext.Current.CancellationToken);
        (await this.RunEffect(Settings<GrimoireRuntime>.IsEnabled(this.GuildId, Module.UserLog))).ShouldSucceed()
            .ShouldBeTrue();

        await this.RunEffect(Settings<GrimoireRuntime>.Update<ModuleStates>(this.GuildId, new ModeratorId(1),
            modules => modules.With(Module.UserLog, false)));
        (await bridge.IsModuleEnabled(Module.UserLog, this.GuildId, TestContext.Current.CancellationToken))
            .ShouldSucceed().ShouldBeFalse();
    }
}
