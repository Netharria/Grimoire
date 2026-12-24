// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Modules;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Structs;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared.Modules;

/// <summary>/Modules: the list, turning a module on and off, and the wording.</summary>
public sealed class ModuleTests
{
    private readonly TestEnv _env = new();

    private Task<Fin<Reply>> Set(ModuleChoice module, bool enable) =>
        this._env.Run(
            SetModule<GrimoireRuntime>.Run(
                SetModuleRequest
                    .Validate(Slash("Modules Set"), new SetModuleInput(Call(), module, enable))
                    .ShouldSucceed()
            )
        );

    [Fact]
    public void EveryChoice_IsAToggleableModule_AndEachOnce() =>
        Enum.GetValues<ModuleChoice>()
            .Select(SetModuleRequest.ModuleOf)
            .ShouldBe(Enum.GetValues<ToggleableModule>(), true);

    [Fact]
    public async Task TurningAModuleOn_IsStored_AndLogged()
    {
        var reply = await this.Set(ModuleChoice.UserLog, true).ShouldSucceed();

        reply.Embed.Description.ShouldBe("The user log is now on.");
        reply
            .Log.Map(log => log.Message.Embeds.Single().Description ?? "")
            .ShouldBe(Some($"<@{Moderator}> turned the user log on."));
        this._env.Settings.Versions<ModuleStates>(Guild)
            .Single()
            .Document.IsEnabled(Module.UserLog)
            .ShouldBeTrue();
    }

    [Fact]
    public async Task TurningOffAModuleThatIsOff_SaysSo_InYellow_AndWritesNothing()
    {
        var reply = await this.Set(ModuleChoice.Leveling, false).ShouldSucceed();

        reply.Embed.Description.ShouldBe("Leveling is already off.");
        reply.Embed.Color?.Value.ShouldBe(GrimoireColor.Yellow.Value);
        reply.Log.IsNone.ShouldBeTrue();
        this._env.Settings.Versions<ModuleStates>(Guild).ShouldBeEmpty();
    }

    [Fact]
    public void TheView_ListsEveryModule_OnOrOff() =>
        ViewModules
            .View(ModuleStates.Empty.With(ToggleableModule.AntiSpam, true))
            .Embed.Description.ShouldBe(
                "**Leveling:** Off\n**User log:** Off\n**Moderation:** Off\n**Message log:** Off\n"
                    + "**Custom commands:** Off\n**Spam filter:** On"
            );
}
