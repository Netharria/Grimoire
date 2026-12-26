// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Diagnostics.DiagnosticsTestData;

namespace Grimoire.UnitTests.Features.Shared;

public sealed class ManualStepsTests
{
    private static readonly TextStyle _named = TextStyle.File(Guild([]));

    [Fact]
    public void The_file_names_the_bots_role() => _named.MyRole.ShouldBe("**Grimoire** (my role)");

    [Fact]
    public void The_embed_mentions_the_bots_role_in_its_layout() =>
        TextStyle.MarkdownIn(Guild([])).MyRole.ShouldBe($"**<@&{BotRole.Value}>** (my role)");

    [Fact]
    public void Without_a_layout_the_bots_role_is_my_role() =>
        TextStyle.Markdown.MyRole.ShouldBe("my role");

    [Fact]
    public void Another_bots_role_is_not_mine() =>
        TextStyle
            .File(Guild([], Roles(), bot: null) with { Bot = Bot() with { Roles = [] } })
            .MyRole.ShouldBe("my role");

    [Fact]
    public void A_server_step_names_where_to_click() =>
        ManualSteps
            .InServer([DiscordPermission.ManageRoles, DiscordPermission.ManageChannels], _named)
            .ShouldBe(
                "in **Server Settings > Roles**, open **Grimoire** (my role), then **Permissions**, and turn on "
                    + "**Manage Roles** and **Manage Channels**"
            );

    [Fact]
    public void A_channel_step_calls_manage_roles_manage_permissions() =>
        ManualSteps
            .Grant("#voice", [DiscordPermission.Connect, DiscordPermission.ManageRoles], _named)
            .ShouldBe(
                "in #voice, open **Edit Channel > Permissions**, select **Grimoire** (my role), adding it with **+** "
                    + "if it isn't listed, and set **Connect** and **Manage Permissions** to allow (**✓**)"
            );

    [Fact]
    public void A_clearing_step_sets_the_permissions_to_neutral() =>
        ManualSteps
            .Clear("each channel listed", "each role named", _named)
            .ShouldBe(
                "in each channel listed, open **Edit Channel > Permissions**, select each role named, and set each "
                    + "permission named to neutral (**/**)"
            );

    [Fact]
    public void A_role_order_step_names_both_roles() =>
        ManualSteps
            .RoleOrder("**Muted**", _named)
            .ShouldBe(
                "in **Server Settings > Roles**, drag **Grimoire** (my role) above **Muted**"
            );

    [Fact]
    public void A_nested_list_puts_each_permission_under_its_target_under_its_channel() =>
        ManualSteps
            .Nested([
                new NestedChannel(
                    "#general",
                    [
                        new NestedTarget(
                            "Moderator",
                            [DiscordPermission.SendMessages, DiscordPermission.AddReactions]
                        ),
                        new NestedTarget("Events", [DiscordPermission.SendMessages]),
                    ]
                ),
                new NestedChannel(
                    "#voice",
                    [new NestedTarget("**Grimoire** (my role)", [DiscordPermission.ManageRoles])]
                ),
            ])
            .ShouldBe(
                "- #general\n  - Moderator\n    - Send Messages\n    - Add Reactions\n  - Events\n"
                    + "    - Send Messages\n- #voice\n  - **Grimoire** (my role)\n    - Manage Permissions\n"
            );
}
