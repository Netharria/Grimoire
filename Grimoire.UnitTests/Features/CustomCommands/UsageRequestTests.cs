// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using DSharpPlus.Entities;
using Grimoire.Features.CustomCommands;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

public sealed class UsageRequestTests
{
    [Fact]
    public void A_request_in_a_server_keeps_the_guild_viewer_name_and_time()
    {
        var name = CustomCommandFixture.Name("hello");

        var request = UsageRequest
            .Validate(Slash("Stats"), Some(TheModerator), Some(name))
            .ShouldSucceed();

        request.Guild.ShouldBe(Guild);
        request.Viewer.ShouldBe(new CommandViewer(TheModerator.Roles, false));
        request.Name.ShouldBe(Some(name));
        request.At.ShouldBe(At);
    }

    [Fact]
    public void Outside_a_server_is_refused() =>
        UsageRequest
            .Validate(Slash("Stats") with { Guild = None }, None, None)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("This command only works in a server.");

    [Theory]
    [InlineData(DiscordPermission.ManageGuild)]
    [InlineData(DiscordPermission.Administrator)]
    public void Manage_server_or_administrator_sees_every_command(DiscordPermission permission) =>
        CommandViewer
            .Of(
                Slash("Stats") with
                {
                    Permissions = new DiscordPermissions(permission),
                },
                TheModerator
            )
            .ManagesServer.ShouldBeTrue();

    [Fact]
    public void Anyone_else_sees_by_role() =>
        CommandViewer.Of(Slash("Stats"), TheModerator).ManagesServer.ShouldBeFalse();
}
