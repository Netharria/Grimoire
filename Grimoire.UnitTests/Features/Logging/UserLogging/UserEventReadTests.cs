// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.UserLogging;

namespace Grimoire.UnitTests.Features.Logging.UserLogging;

/// <summary>What the user log takes from a member leaving or changing.</summary>
public sealed class UserEventReadTests
{
    private static readonly GuildId _guild = new(10);
    private static readonly UserId _user = new(40);
    private static readonly DateTimeOffset _created = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _joined = new(2024, 6, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ALeave_IsCopied_WithoutEveryone() =>
        LeftMember
            .Of(_guild, _user, "https://cdn.test/a.png", _created, _joined, [10, 11, 12], 41)
            .ShouldBe(
                new LeftMember(
                    _guild,
                    _user,
                    "https://cdn.test/a.png",
                    _created,
                    Some(_joined),
                    [new RoleId(11), new RoleId(12)],
                    41
                )
            );

    [Fact]
    public void ALeave_WithoutAJoinTime_HasNone() =>
        LeftMember.Of(_guild, _user, "a", _created, default, [], 1).Joined.IsNone.ShouldBeTrue();

    [Theory]
    [InlineData("Nick", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    public void AProfile_HasANickname_OnlyWhenOneIsSet(string? nickname, bool hasNickname) =>
        MemberProfile
            .Of(
                _guild,
                _user,
                Username.FromDiscord("someone"),
                DisplayName.FromDiscord("Someone"),
                nickname,
                AvatarUrl.FromDiscord("https://cdn.test/a.png"),
                "https://cdn.test/u.png"
            )
            .HasNickname.ShouldBe(hasNickname);

    [Fact]
    public void AProfile_IsCopied()
    {
        var username = Username.FromDiscord("someone");
        var display = DisplayName.FromDiscord("Someone");
        var avatar = AvatarUrl.FromDiscord("https://cdn.test/a.png");

        MemberProfile
            .Of(_guild, _user, username, display, "Nick", avatar, "https://cdn.test/u.png")
            .ShouldBe(
                new MemberProfile(
                    _guild,
                    _user,
                    username,
                    display,
                    true,
                    avatar,
                    "https://cdn.test/u.png"
                )
            );
    }
}
