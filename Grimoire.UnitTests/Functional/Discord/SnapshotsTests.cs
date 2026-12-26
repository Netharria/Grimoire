// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Functional.Discord;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Functional.Discord;

/// <summary>The choices made while copying DSharpPlus's entities into snapshots.</summary>
public sealed class SnapshotsTests
{
    private static RoleSnapshot Role(ulong id, int position) =>
        new(new RoleId(id), Guild, $"role {id}", position, DiscordPermissions.None, false);

    private static ChannelLayout Channel(ulong id) =>
        new(
            new ChannelSnapshot(
                new ChannelId(id),
                Some(Guild),
                $"channel {id}",
                DiscordChannelType.Text,
                None
            ),
            []
        );

    [Fact]
    public void AMessagesAttachmentUrls_LeaveOutTheMissingAndEmpty() =>
        MessageSnapshot
            .AttachmentUrlsOf(["https://cdn.test/1.png", null, "", "https://cdn.test/2.png"])
            .ShouldBe(["https://cdn.test/1.png", "https://cdn.test/2.png"]);

    [Fact]
    public void ALayoutsRoles_AreInPositionThenIdOrder() =>
        GuildLayout
            .Of(Guild, [Role(30, 2), Role(20, 1), Role(10, 2)], [], TheBot, None)
            .Roles.Map(role => role.Id.Value)
            .ShouldBe([20UL, 10UL, 30UL]);

    [Fact]
    public void ALayoutsChannels_AreInPositionThenIdOrder() =>
        GuildLayout
            .Of(Guild, [], [(Channel(30), 2), (Channel(20), 1), (Channel(10), 2)], TheBot, None)
            .Channels.Map(channel => channel.Channel.Id.Value)
            .ShouldBe([20UL, 10UL, 30UL]);

    [Fact]
    public void ALayout_KeepsTheBotAndIcon()
    {
        var layout = GuildLayout.Of(Guild, [], [], TheBot, Some("https://cdn.test/icon.png"));

        layout.Guild.ShouldBe(Guild);
        layout.Bot.ShouldBe(TheBot);
        layout.IconUrl.ShouldBe(Some("https://cdn.test/icon.png"));
    }

    [Fact]
    public void ARoleAddedToALayout_TakesItsPlaceInOrder() =>
        GuildLayout
            .Of(Guild, [Role(10, 1), Role(20, 3)], [], TheBot, None)
            .WithRole(Role(15, 2))
            .WithRole(Role(20, 0))
            .Roles.Map(role => role.Id.Value)
            .ShouldBe([20UL, 10UL, 15UL]);

    [Theory]
    [InlineData(DiscordOverwriteType.Member, true)]
    [InlineData(DiscordOverwriteType.Role, false)]
    public void AnOverwritesTarget_IsAMemberOrARole(DiscordOverwriteType type, bool member) =>
        OverwriteTarget
            .Of(type, 7)
            .ShouldBe(
                member
                    ? new OverwriteTarget.Member(new UserId(7)).As()
                    : new OverwriteTarget.Role(new RoleId(7)).As()
            );

    [Fact]
    public void TheOwner_IsAtTheTop() =>
        MemberSnapshot.TopPosition(true, [3, 5]).ShouldBe(int.MaxValue);

    [Fact]
    public void AMember_IsAtTheirHighestRole() =>
        MemberSnapshot.TopPosition(false, [3, 5, 4]).ShouldBe(5);

    [Fact]
    public void AMemberWithoutRoles_IsAtZero() => MemberSnapshot.TopPosition(false, []).ShouldBe(0);

    [Fact]
    public void AGlobalName_IsKept() =>
        UserSnapshot.GlobalNameOf("Someone").ShouldBe(Some("Someone"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AMissingOrEmptyGlobalName_IsNone(string? name) =>
        UserSnapshot.GlobalNameOf(name).IsNone.ShouldBeTrue();

    [Fact]
    public void AnInvitesUrl_IsItsDiscordGgLink() =>
        InviteSnapshot.UrlOf("abc123").ShouldBe(InviteUrl.FromDiscord("https://discord.gg/abc123"));
}
