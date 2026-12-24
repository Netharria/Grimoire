// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.CustomCommands.History;
using Grimoire.Features.CustomCommands.Learn;
using Grimoire.Features.Shared.Editors;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Functional.Fakes;
using static Grimoire.UnitTests.Features.CustomCommands.EditorFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

/// <summary>Text Learn and History: the public launcher, and its button opening the editor for whoever pressed it.</summary>
public sealed class LauncherTests
{
    private readonly TestEnv _env = new();

    public LauncherTests()
    {
        CallFixture.Seed(this._env.Discord);
    }

    private static Interaction Pressed(string action, string name) =>
        new(
            CallFixture.Slash("interaction") with
            {
                Permissions = DiscordPermissions.All,
            },
            new InteractionId(EditorIds.Feature, action, name),
            InteractionSource.Component,
            true,
            [],
            [],
            Some(CallFixture.TheModerator)
        );

    private static ReplyMessage Body(Reply reply) => reply.Body.ShouldBeSome();

    [Fact]
    public void TheLearnLauncher_IsPublicWithOneButtonNamingTheCommand()
    {
        var request = LearnRequest.Of(Call(), "hello").ShouldSucceed();

        var body = Body(OpenEditor<CommandRuntime>.Launcher(request));

        body.Embed.ShouldBeSome().Author!.Name.ShouldBe("!hello");
        body.Embed.ShouldBeSome()
            .Description.ShouldBe(
                $"<@{CallFixture.Moderator}> asked to edit it.\n{EditorLauncher.Note}"
            );
        body.Buttons.Map(button => button.CustomId).ShouldBe(["cc:open:hello"]);
        body.Mentions.IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void TheHistoryLauncher_NamesTheCommandAndSendsTheHistoryRoute()
    {
        var body = Body(
            OpenPicker<CommandRuntime>.Launcher(
                new HistoryRequest(Call(), CustomCommandName.Create("hello").ShouldSucceed())
            )
        );

        body.Embed.ShouldBeSome().Author!.Name.ShouldBe("!hello's versions");
        body.Embed.ShouldBeSome()
            .Description.ShouldBe(
                $"<@{CallFixture.Moderator}> asked to browse them.\n{EditorLauncher.Note}"
            );
        body.Buttons.Map(button => (button.CustomId, button.Label))
            .ShouldBe([("cc:history:hello", "🕘 Browse versions")]);
    }

    [Fact]
    public void TheRoutes_AnswerBothLaunchers()
    {
        EditorRoutes<GrimoireRuntime>
            .Of(new InteractionId("cc", EditorIds.Open, "hello"), [])
            .ShouldBeSome()
            .Name.ShouldBe("open");
        EditorRoutes<GrimoireRuntime>
            .Of(new InteractionId("cc", EditorIds.History, "hello"), [])
            .ShouldBeSome()
            .Name.ShouldBe("history");
    }

    [Fact]
    public async Task PressingForANewName_AnswersWithTheTextModal()
    {
        var answer = await this
            ._env.Run(
                OpenEditor<GrimoireRuntime>.Launched(Pressed(EditorIds.Open, "hello"), Call())
            )
            .ShouldSucceed();

        answer.ShouldBeOfType<Answer.Modal>().Form.CustomId.ShouldBe("cc:submit:token001");
    }

    [Fact]
    public async Task PressingForAnExistingName_AnswersWithANewPrivateEditor()
    {
        this._env.CommandCatalog.Has(CallFixture.Guild, Command("hello", "Hi there"));

        var answer = await this
            ._env.Run(
                OpenEditor<GrimoireRuntime>.Launched(Pressed(EditorIds.Open, "hello"), Call())
            )
            .ShouldSucceed();

        PreviewText(answer.ShouldBeOfType<Answer.Private>().Message).ShouldBe("Hi there");
    }

    [Fact]
    public void AnOpening_IsTheSameAnswerForAButton()
    {
        var form = new DiscordModalBuilder();
        var message = new DiscordInteractionResponseBuilder();

        Answer.Of(new Opening.Modal(form)).ShouldBe(new Answer.Modal(form));
        Answer.Of(new Opening.Message(message)).ShouldBe(new Answer.Private(message));
    }
}
