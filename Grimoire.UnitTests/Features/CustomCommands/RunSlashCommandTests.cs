// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.CustomCommands;
using Grimoire.Features.CustomCommands.Use;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

/// <summary>/Command's action against the fake runtime.</summary>
public sealed class RunSlashCommandTests
{
    private const string Use = "db " + CustomCommandSql.RecordUseName;
    private static readonly RoleId _blocked = new(77);

    private readonly TestEnv _env = new();

    public RunSlashCommandTests()
    {
        this._env.Database.Affects(CustomCommandSql.RecordUseName, 1);
    }

    private Seq<object> UsesCounted =>
        this._env.Telemetry.Counts.Choose(count =>
            count.Tags.Find(CustomCommandTelemetry.CustomCommandOutcome)
        );

    private Task<Fin<Reply>> Run(string name, string message = "", params RoleId[] roles) =>
        this._env.Run(
            RunSlashCommand<CommandRuntime>.Run(
                SlashUse
                    .Validate(
                        Slash("Command"),
                        Some(Member(Moderator, 5, false, [.. roles.Select(role => (role, 1))])),
                        CustomCommandFixture.Name(name),
                        new CommandArguments(None, message)
                    )
                    .ShouldSucceed()
            )
        );

    [Fact]
    public async Task AKnownCommand_IsTheReply_AndIsCounted()
    {
        this._env.CommandCatalog.Has(Guild, CustomCommandFixture.Plain("hello", "Hello %Message"));

        var reply = (await this.Run("hello", "there")).ShouldSucceed();

        reply.Body.Map(body => body.Content).ShouldBe(Some("Hello there"));
        this._env.Journal.Entries.ShouldContain(Use);
    }

    [Fact]
    public async Task AnUnknownCommand_IsNotFound() =>
        (await this.Run("nothing"))
            .ShouldFail()
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe("No command named `nothing` that you can use.");

    [Fact]
    public async Task AnUnknownCommand_IsCountedAsUnknown()
    {
        await this.Run("nothing");

        this.UsesCounted.ShouldBe(["unknown"]);
    }

    [Fact]
    public void OutsideAServer_IsRefused() =>
        SlashUse
            .Validate(
                Slash("Command") with
                {
                    Guild = None,
                },
                None,
                CustomCommandFixture.Name("hello"),
                new CommandArguments(None, "")
            )
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("This command only works in a server.");

    [Fact]
    public async Task ACommandTheMemberMayNotUse_IsTheSameRefusal()
    {
        this._env.CommandCatalog.Has(
            Guild,
            CustomCommandFixture.Plain("secret", "shh", new CommandAccess([], [_blocked]))
        );

        (await this.Run("secret", "", _blocked))
            .ShouldFail()
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe("No command named `secret` that you can use.");
        this._env.Journal.Entries.ShouldNotContain(Use);
        this.UsesCounted.ShouldBe(["not_allowed"]);
    }

    [Fact]
    public async Task AnEmptyCommand_AsksForAMentionOrMessage()
    {
        this._env.CommandCatalog.Has(Guild, CustomCommandFixture.Plain("x", "%Mention %Message"));

        (await this.Run("x"))
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("This command needs a mention or a message.");
    }

    [Fact]
    public async Task AFailedCount_StillReplies()
    {
        this._env.CommandCatalog.Has(Guild, CustomCommandFixture.Plain("hello", "Hello"));
        this._env.Database.Fails(CustomCommandSql.RecordUseName, new Unavailable("down"));

        (await this.Run("hello")).ShouldSucceed().Body.IsSome.ShouldBeTrue();
    }
}
