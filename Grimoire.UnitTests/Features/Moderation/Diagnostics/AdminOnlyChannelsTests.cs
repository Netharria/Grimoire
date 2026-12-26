// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Features.Shared;
using Grimoire.Functional.Discord;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Diagnostics.DiagnosticsTestData;

namespace Grimoire.UnitTests.Features.Moderation.Diagnostics;

public sealed class AdminOnlyChannelsTests
{
    private static readonly OverwriteSnapshot _hidden = Role(Everyone, deny: See);
    private static readonly ChannelId _category = new(200);
    private static readonly ChannelId _inside = new(201);

    private static Seq<ChannelId> Listed(params ChannelLayout[] channels) =>
        AdminOnlyChannels.Of(Guild(channels)).Map(channel => channel.Id);

    [Fact]
    public void A_channel_hidden_from_everyone_is_listed() =>
        Listed(Channel(overwrites: _hidden)).ShouldBe([General]);

    [Fact]
    public void A_channel_everyone_sees_is_not() => Listed(Channel()).ShouldBeEmpty();

    [Fact]
    public void A_role_allowed_by_its_overwrite_sees_it() =>
        Listed(Channel(overwrites: [_hidden, Role(MemberRole, See)])).ShouldBeEmpty();

    [Fact]
    public void Everyones_deny_beats_a_roles_server_permission() =>
        AdminOnlyChannels
            .Of(
                Guild(
                    [Channel(overwrites: _hidden)],
                    Roles(everyone: DiscordPermissions.None)
                        .Map(role => role.Id == MemberRole ? role with { Permissions = See } : role)
                )
            )
            .Map(channel => channel.Id)
            .ShouldBe([General]);

    [Fact]
    public void A_role_with_view_in_the_server_and_no_deny_sees_it() =>
        AdminOnlyChannels
            .Of(
                Guild(
                    [Channel()],
                    Roles(everyone: DiscordPermissions.None)
                        .Map(role => role.Id == MemberRole ? role with { Permissions = See } : role)
                )
            )
            .ShouldBeEmpty();

    [Fact]
    public void Nobody_with_view_in_the_server_leaves_only_staff() =>
        AdminOnlyChannels
            .Of(Guild([Channel()], Roles(everyone: DiscordPermissions.None)))
            .Map(channel => channel.Id)
            .ShouldBe([General]);

    [Fact]
    public void A_roles_deny_leaves_everyone_alone_seeing_it() =>
        Listed(Channel(overwrites: [Role(Everyone, See), Role(MemberRole, deny: See)]))
            .ShouldBeEmpty();

    [Fact]
    public void Admin_and_bot_roles_allowed_do_not_count() =>
        Listed(Channel(overwrites: [_hidden, Role(AdminRole, See), Role(BotRole, See)]))
            .ShouldBe([General]);

    [Fact]
    public void The_mute_role_allowed_counts() =>
        Listed(Channel(overwrites: [_hidden, Role(MuteRole, See)])).ShouldBeEmpty();

    [Fact]
    public void A_members_own_allow_counts() =>
        Listed(Channel(overwrites: [_hidden, Member(999, See)])).ShouldBeEmpty();

    [Fact]
    public void The_bots_own_allow_does_not_count() =>
        Listed(Channel(overwrites: [_hidden, BotMember(See)])).ShouldBe([General]);

    [Fact]
    public void A_category_stands_for_its_synced_channels() =>
        Listed(
                Channel(_category, DiscordChannelType.Category, None, _hidden),
                Channel(_inside, DiscordChannelType.Text, Some(_category), _hidden)
            )
            .ShouldBe([_category]);

    [Fact]
    public void A_channel_with_its_own_overwrites_is_judged_on_its_own() =>
        Listed(
                Channel(_category, DiscordChannelType.Category, None, _hidden),
                Channel(
                    _inside,
                    DiscordChannelType.Text,
                    Some(_category),
                    _hidden,
                    Role(MemberRole, See)
                ),
                Channel(
                    new ChannelId(202),
                    DiscordChannelType.Text,
                    Some(_category),
                    _hidden,
                    Member(999, Speak)
                )
            )
            .ShouldBe([_category, new ChannelId(202)]);

    [Fact]
    public void Everyone_with_administrator_sees_every_channel() =>
        AdminOnlyChannels
            .Of(Guild([Channel()], Roles(everyone: Only(DiscordPermission.Administrator))))
            .ShouldBeEmpty();

    [Theory]
    [InlineData(DiscordChannelType.News)]
    [InlineData(DiscordChannelType.GuildForum)]
    [InlineData(DiscordChannelType.GuildMedia)]
    [InlineData(DiscordChannelType.Voice)]
    [InlineData(DiscordChannelType.Stage)]
    public void Every_kind_of_channel_is_listed(DiscordChannelType type) =>
        Listed(Channel(type, _hidden)).ShouldBe([General]);

    [Fact]
    public void Threads_are_never_listed() =>
        Listed(
                Channel(_inside, DiscordChannelType.PublicThread, None, _hidden),
                Channel(new ChannelId(202), DiscordChannelType.PrivateThread, None, _hidden)
            )
            .ShouldBeEmpty();

    [Fact]
    public void The_summary_lists_them_last_among_what_is_left_out() =>
        ModerationDiagnosticsEmbeds
            .Summary(
                Analyze(
                    Guild([
                        Channel(_category, DiscordChannelType.Category, None, _hidden, MuteDeny),
                        Channel(General, DiscordChannelType.Text, None, MuteDeny),
                    ])
                ),
                TextStyle.Markdown
            )
            .ShouldStartWith(
                $"**Administrator roles (excluded):** <@&{AdminRole.Value}>  \n"
                    + $"**Bot roles (excluded):** <@&{BotRole.Value}>  \n"
                    + $"**Only admins and bots can see:** <#{_category.Value}> (category)\n\n"
            );

    [Fact]
    public void Without_any_there_is_no_line() =>
        ModerationDiagnosticsEmbeds
            .Summary(Analyze(Guild([Channel(overwrites: MuteDeny)])), TextStyle.Markdown)
            .ShouldNotContain("Only admins and bots");
}
