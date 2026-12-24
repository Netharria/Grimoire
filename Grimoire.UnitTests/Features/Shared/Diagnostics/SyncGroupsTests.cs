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

public sealed class SyncGroupsTests
{
    private static readonly ChannelId _category = new(200);
    private static readonly ChannelId _inside = new(201);
    private static readonly ChannelId _other = new(202);

    private static GuildLayout Layout(params ChannelLayout[] channels) => Guild(channels);

    private static ChannelLayout CategoryWith(params OverwriteSnapshot[] overwrites) =>
        Channel(_category, DiscordChannelType.Category, None, overwrites);

    private static ChannelLayout InsideWith(params OverwriteSnapshot[] overwrites) =>
        Channel(_inside, DiscordChannelType.Text, Some(_category), overwrites);

    [Fact]
    public void A_channel_with_the_same_overwrites_in_another_order_is_synced()
    {
        var layout = Layout(
            CategoryWith(MuteDeny, Role(MemberRole, See)),
            InsideWith(Role(MemberRole, See), MuteDeny)
        );

        layout
            .SyncedCategory(layout.Channels[1])
            .Map(category => category.Channel.Id)
            .ShouldBe(Some(_category));
    }

    [Fact]
    public void One_bit_different_an_overwrite_more_or_no_category_is_not_synced()
    {
        var bit = Layout(CategoryWith(MuteDeny), InsideWith(Role(MuteRole, deny: VoiceSpeak)));
        var more = Layout(CategoryWith(MuteDeny), InsideWith(MuteDeny, Role(MemberRole, See)));
        var none = Layout(CategoryWith(), Channel(_other, DiscordChannelType.Text, None));

        bit.SyncedCategory(bit.Channels[1]).IsNone.ShouldBeTrue();
        more.SyncedCategory(more.Channels[1]).IsNone.ShouldBeTrue();
        none.SyncedCategory(none.Channels[1]).IsNone.ShouldBeTrue();
    }

    [Fact]
    public void A_channel_not_synced_is_fixed_alone()
    {
        var layout = Layout(CategoryWith(MuteDeny), InsideWith());

        layout
            .FixedTogether(layout.Channels[1])
            .Map(channel => channel.Channel.Id)
            .ShouldBe([_inside]);
    }

    [Fact]
    public void A_synced_channel_or_its_category_is_fixed_with_the_category_first_then_every_synced_channel()
    {
        var layout = Layout(
            InsideWith(MuteDeny),
            CategoryWith(MuteDeny),
            Channel(_other, DiscordChannelType.Voice, Some(_category), MuteDeny),
            Channel(new ChannelId(203), DiscordChannelType.Text, Some(_category))
        );

        layout
            .FixedTogether(layout.Channels[0])
            .Map(channel => channel.Channel.Id)
            .ShouldBe([_category, _inside, _other]);
        layout
            .FixedTogether(layout.Channels[1])
            .Map(channel => channel.Channel.Id)
            .ShouldBe([_category, _inside, _other]);
    }
}
