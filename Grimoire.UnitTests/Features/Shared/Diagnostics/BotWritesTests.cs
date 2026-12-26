// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Discord;
using static Grimoire.UnitTests.Features.Moderation.Diagnostics.DiagnosticsTestData;

namespace Grimoire.UnitTests.Features.Shared.Diagnostics;

public sealed class BotWritesTests
{
    private static readonly ChannelId _category = new(200);
    private static readonly ChannelId _inside = new(201);

    private static readonly DiscordPermissions _edits = Only(
        DiscordPermission.ViewChannel,
        DiscordPermission.ManageRoles
    );

    private static DiscordPermissions CanWrite(GuildLayout layout, int index = 0) =>
        BotWrites.CanWrite(layout, layout.Channels[index]);

    [Fact]
    public void An_administrator_may_write_everything() =>
        CanWrite(Guild([Channel(DiscordChannelType.Voice)])).ShouldBe(DiscordPermissions.All);

    [Fact]
    public void A_manage_roles_allow_on_its_member_or_one_of_its_roles_is_everything()
    {
        CanWrite(
                Guild(
                    [Channel(overwrites: BotMember(Only(DiscordPermission.ManageRoles)))],
                    bot: _edits
                )
            )
            .ShouldBe(DiscordPermissions.All);
        CanWrite(
                Guild(
                    [Channel(overwrites: Role(BotRole, Only(DiscordPermission.ManageRoles)))],
                    bot: _edits
                )
            )
            .ShouldBe(DiscordPermissions.All);
    }

    [Fact]
    public void Otherwise_only_what_it_holds_in_the_server() =>
        CanWrite(Guild([Channel()], bot: _edits | Only(DiscordPermission.SendMessages)))
            .ShouldBe(_edits | Only(DiscordPermission.SendMessages));

    [Fact]
    public void A_bit_allowed_in_the_category_counts_but_not_one_in_the_channel_itself()
    {
        var inCategory = Role(BotRole, Only(DiscordPermission.Speak));
        var layout = Guild(
            [
                Channel(_category, DiscordChannelType.Category, None, inCategory),
                Channel(_inside, DiscordChannelType.Text, Some(_category), inCategory),
            ],
            bot: _edits
        );

        CanWrite(layout, 1).HasPermission(DiscordPermission.Speak).ShouldBeTrue();
        CanWrite(layout).HasPermission(DiscordPermission.Speak).ShouldBeFalse();
    }

    [Fact]
    public void Nothing_on_a_voice_channel_without_connect_there()
    {
        CanWrite(Guild([Channel(DiscordChannelType.Voice)], bot: _edits))
            .ShouldBe(DiscordPermissions.None);
        CanWrite(
                Guild(
                    [Channel(DiscordChannelType.Stage)],
                    bot: _edits | Only(DiscordPermission.Connect)
                )
            )
            .HasPermission(DiscordPermission.Connect)
            .ShouldBeTrue();
    }

    [Fact]
    public void A_group_may_write_only_what_every_channel_in_it_may()
    {
        var inCategory = Role(BotRole, Only(DiscordPermission.Speak));
        var layout = Guild(
            [
                Channel(_category, DiscordChannelType.Category, None, inCategory),
                Channel(_inside, DiscordChannelType.Text, Some(_category), inCategory),
            ],
            bot: _edits
        );

        BotWrites
            .CanWriteAll(layout, layout.Channels)
            .HasPermission(DiscordPermission.Speak)
            .ShouldBeFalse();
    }

    [Fact]
    public void Trim_keeps_the_unwritable_bits_as_they_were()
    {
        var before = new Overwrite(Only(DiscordPermission.Speak), DiscordPermissions.None);
        var after = new Overwrite(
            DiscordPermissions.None,
            Only(DiscordPermission.Speak, DiscordPermission.SendMessages)
        );

        BotWrites
            .Trim(before, after, Only(DiscordPermission.SendMessages))
            .ShouldBe(
                new Overwrite(Only(DiscordPermission.Speak), Only(DiscordPermission.SendMessages))
            );
        BotWrites
            .Changed(before, after)
            .ShouldBe(Only(DiscordPermission.Speak, DiscordPermission.SendMessages));
    }
}
