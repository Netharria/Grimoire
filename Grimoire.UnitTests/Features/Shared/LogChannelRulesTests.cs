// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared.Commands;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Functional.Discord;
using Grimoire.Structs;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Diagnostics.DiagnosticsTestData;

namespace Grimoire.UnitTests.Features.Shared;

public sealed class LogChannelRulesTests
{
    private static readonly DiscordPermissions _poster = Only(
        DiscordPermission.ViewChannel,
        DiscordPermission.SendMessages,
        DiscordPermission.EmbedLinks
    );

    private static Seq<DiscordPermission> Lacks(
        GuildLayout layout,
        ChannelSnapshot channel,
        GuildLogType type
    ) => LogChannelRules.Lacks(layout, channel, LogChannelRules.Needs(type, channel.Type));

    [Fact]
    public void A_text_log_needs_view_send_and_embed() =>
        LogChannelRules
            .Needs(GuildLogType.UserJoined, DiscordChannelType.Text)
            .ShouldBe([
                DiscordPermission.ViewChannel,
                DiscordPermission.SendMessages,
                DiscordPermission.EmbedLinks,
            ]);

    [Theory]
    [InlineData(GuildLogType.MessageDeleted)]
    [InlineData(GuildLogType.BulkMessageDeleted)]
    [InlineData(GuildLogType.AvatarUpdated)]
    public void A_log_that_sends_files_needs_attach_files(GuildLogType type) =>
        LogChannelRules
            .Needs(type, DiscordChannelType.Text)
            .ShouldContain(DiscordPermission.AttachFiles);

    [Fact]
    public void Only_three_logs_send_files() =>
        SettingReferences
            .LogOrder.Filter(LogChannelRules.SendsFiles)
            .ShouldBe([
                GuildLogType.MessageDeleted,
                GuildLogType.BulkMessageDeleted,
                GuildLogType.AvatarUpdated,
            ]);

    [Fact]
    public void What_a_log_needs_is_what_its_setter_asks_and_view_channel()
    {
        foreach (var type in SettingReferences.LogOrder)
            LogChannelRules
                .Needs(type, DiscordChannelType.Text)
                .Filter(permission => permission is not DiscordPermission.ViewChannel)
                .ToArray()
                .ShouldBe(
                    [
                        DiscordPermission.SendMessages,
                        .. LogChannelKind.For(type, "a log", GrimoireColor.Purple).Needs,
                    ],
                    type.ToString()
                );
    }

    [Theory]
    [InlineData(DiscordChannelType.PublicThread)]
    [InlineData(DiscordChannelType.PrivateThread)]
    [InlineData(DiscordChannelType.NewsThread)]
    public void A_thread_needs_send_messages_in_threads(DiscordChannelType type)
    {
        var needs = LogChannelRules.Needs(GuildLogType.Moderation, type);

        needs.ShouldContain(DiscordPermission.SendThreadMessages);
        needs.ShouldNotContain(DiscordPermission.SendMessages);
    }

    [Theory]
    [InlineData(DiscordChannelType.Voice)]
    [InlineData(DiscordChannelType.Stage)]
    public void A_voice_or_stage_chat_needs_connect(DiscordChannelType type) =>
        LogChannelRules
            .Needs(GuildLogType.Moderation, type)
            .ShouldContain(DiscordPermission.Connect);

    [Theory]
    [InlineData(DiscordChannelType.Text, true)]
    [InlineData(DiscordChannelType.News, true)]
    [InlineData(DiscordChannelType.Voice, true)]
    [InlineData(DiscordChannelType.PublicThread, true)]
    [InlineData(DiscordChannelType.Category, false)]
    [InlineData(DiscordChannelType.GuildForum, false)]
    [InlineData(DiscordChannelType.GuildMedia, false)]
    [InlineData(DiscordChannelType.Directory, false)]
    public void Only_channels_that_hold_messages_can_be_logs(DiscordChannelType type, bool holds) =>
        LogChannelRules.HoldsMessages(type).ShouldBe(holds);

    [Fact]
    public void The_bot_lacks_what_its_roles_do_not_give()
    {
        var layout = Guild(
            [Channel()],
            bot: Only(DiscordPermission.ViewChannel, DiscordPermission.SendMessages)
        );

        Lacks(layout, layout.Channels[0].Channel, GuildLogType.MessageDeleted)
            .ShouldBe([DiscordPermission.EmbedLinks, DiscordPermission.AttachFiles]);
    }

    [Fact]
    public void A_role_deny_takes_a_permission_away_and_the_bots_own_overwrite_gives_it_back()
    {
        var denied = Guild(
            [
                Channel(
                    DiscordChannelType.Text,
                    Role(BotRole, deny: Only(DiscordPermission.EmbedLinks))
                ),
            ],
            bot: _poster
        );
        var given = Guild(
            [
                Channel(
                    DiscordChannelType.Text,
                    Role(BotRole, deny: Only(DiscordPermission.EmbedLinks)),
                    BotMember(Only(DiscordPermission.EmbedLinks))
                ),
            ],
            bot: _poster
        );

        Lacks(denied, denied.Channels[0].Channel, GuildLogType.UserJoined)
            .ShouldBe([DiscordPermission.EmbedLinks]);
        Lacks(given, given.Channels[0].Channel, GuildLogType.UserJoined).ShouldBeEmpty();
    }

    [Fact]
    public void Without_view_channel_only_view_channel_is_named()
    {
        var layout = Guild(
            [Channel(DiscordChannelType.Text, Role(Everyone, deny: See))],
            bot: Only(DiscordPermission.ViewChannel)
        );

        Lacks(layout, layout.Channels[0].Channel, GuildLogType.MessageDeleted)
            .ShouldBe([DiscordPermission.ViewChannel]);
    }

    [Fact]
    public void In_a_voice_channel_without_connect_only_connect_is_named()
    {
        var layout = Guild(
            [Channel(DiscordChannelType.Voice)],
            bot: Only(DiscordPermission.ViewChannel)
        );

        Lacks(layout, layout.Channels[0].Channel, GuildLogType.Moderation)
            .ShouldBe([DiscordPermission.Connect]);
    }

    [Fact]
    public void In_a_voice_channel_it_cannot_see_both_gates_are_named()
    {
        var layout = Guild(
            [Channel(DiscordChannelType.Voice, Role(Everyone, deny: See))],
            bot: DiscordPermissions.None
        );

        Lacks(layout, layout.Channels[0].Channel, GuildLogType.Moderation)
            .ShouldBe([DiscordPermission.ViewChannel, DiscordPermission.Connect]);
    }

    [Fact]
    public void A_thread_is_checked_against_its_parent()
    {
        var layout = Guild(
            [
                Channel(
                    DiscordChannelType.Text,
                    Role(BotRole, deny: Only(DiscordPermission.SendThreadMessages))
                ),
            ],
            bot: _poster | Only(DiscordPermission.SendThreadMessages)
        );
        var thread = new ChannelSnapshot(
            new ChannelId(500),
            Some(TestGuild),
            "thread",
            DiscordChannelType.PublicThread,
            Some(General)
        );

        Lacks(layout, thread, GuildLogType.Moderation)
            .ShouldBe([DiscordPermission.SendThreadMessages]);
    }

    [Fact]
    public void A_channel_the_layout_does_not_hold_lacks_view_channel()
    {
        var layout = Guild([Channel()], bot: _poster);
        var hidden = new ChannelSnapshot(
            new ChannelId(999),
            Some(TestGuild),
            "hidden",
            DiscordChannelType.Text,
            None
        );

        Lacks(layout, hidden, GuildLogType.Moderation).ShouldBe([DiscordPermission.ViewChannel]);
    }

    [Fact]
    public void An_administrator_lacks_nothing()
    {
        var layout = Guild([Channel(DiscordChannelType.Voice, Role(Everyone, deny: See))]);

        Lacks(layout, layout.Channels[0].Channel, GuildLogType.MessageDeleted).ShouldBeEmpty();
    }
}
