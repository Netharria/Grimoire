// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.CustomCommands;
using Grimoire.Features.CustomCommands.Forget;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.CustomCommands.EditorFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

public sealed class ForgetCommandTests
{
    private readonly TestEnv _env = new();

    private Task<Fin<Reply>> Forget(int versions)
    {
        this._env.Database.Returns<int>(CustomCommandSql.ForgetName, versions);
        return this._env.Run(
            ForgetCommand<GrimoireRuntime>.Run(
                new ForgetRequest(Call(), CustomCommandFixture.Name("hello"))
            )
        );
    }

    [Fact]
    public async Task A_command_with_versions_is_removed_logged_and_dropped_from_the_catalog()
    {
        var reply = await this.Forget(3).ShouldSucceed();

        reply.Embed.Description.ShouldBe("Removed command hello");
        reply
            .Log.ShouldBeSome()
            .Message.Embeds.ShouldHaveSingleItem()
            .Description.ShouldBe(
                $"<@{CallFixture.Moderator}> asked <@{CallFixture.BotId}> to forget command `hello`."
            );
        this._env.CommandCatalog.Forgotten.ShouldBe([Call().Guild]);
    }

    [Fact]
    public async Task A_name_with_nothing_to_delete_was_already_forgotten()
    {
        var reply = await this.Forget(0).ShouldSucceed();

        reply.Embed.Description.ShouldBe("Command `hello` was already forgotten.");
        reply.Log.IsNone.ShouldBeTrue();
        this._env.CommandCatalog.Forgotten.ShouldBeEmpty();
    }
}
