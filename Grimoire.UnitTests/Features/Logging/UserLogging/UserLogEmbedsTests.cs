// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Logging.UserLogging;
using Grimoire.Structs;
using static Grimoire.UnitTests.Features.Logging.UserLogging.UserLogFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Logging.UserLogging;

public sealed class UserLogEmbedsTests
{
    private static IEnumerable<bool> Inline(DiscordEmbed embed) =>
        embed.Fields!.Select(field => field.Inline);

    private static string Field(DiscordEmbed embed, string name) =>
        embed.Fields!.Single(field => field.Name == name).Value!;

    [Fact]
    public void Username_ShowsBeforeAndAfter_WithTheUsersOwnAvatar()
    {
        var embed = LogProfileChange.UsernameChanged(
            Profile(),
            Username.FromDiscord("old"),
            Username.FromDiscord("new"),
            At
        );

        embed.Author!.Name.ShouldBe("Username Updated");
        Field(embed, "User").ShouldBe("<@40>");
        Field(embed, "Before").ShouldBe("old");
        Field(embed, "After").ShouldBe("new");
        Inline(embed).ShouldBe([false, true, true]);
        embed.Thumbnail!.Url!.ToString().ShouldBe(UserAvatar("abc"));
        embed.Color.ShouldBe(GrimoireColor.Mint);
    }

    [Fact]
    public void DisplayName_IsWordedAsADisplayName_AndNoneShowsNone()
    {
        var embed = LogProfileChange.DisplayNameChanged(
            Profile(),
            None,
            DisplayName.FromDiscord("nick"),
            At
        );

        embed.Author!.Name.ShouldBe("Display Name Updated");
        Field(embed, "Before").ShouldBe("`None`");
        Field(embed, "After").ShouldBe("nick");
        Inline(embed).ShouldBe([false, true, true]);
    }

    [Fact]
    public void Avatar_ShowsTheOldOneAsThumbnail()
    {
        var embed = LogProfileChange
            .AvatarChanged(
                Profile(),
                AvatarUrl.FromDiscord("https://cdn.discordapp.com/avatars/40/old.png?size=128"),
                At
            )
            .Build();

        embed.Author!.Name.ShouldBe("Avatar Updated");
        embed.Description.ShouldBe(
            "**User:** <@40>\n\nOld avatar in thumbnail. New avatar down below"
        );
        embed
            .Thumbnail!.Url!.ToString()
            .ShouldBe("https://cdn.discordapp.com/avatars/40/old.png?size=128");
        embed.Color.ShouldBe(GrimoireColor.Purple);
    }

    [Fact]
    public void AJoin_OfAnOldAccount_IsGreen_WithTheInvite()
    {
        var joined = new JoinedMember(Profile(), At.AddYears(-1), 42);
        var embed = RecordJoin.Joined(
            joined,
            new InviteUsed.Invite(
                InviteUrl.FromDiscord("https://discord.gg/abc"),
                3,
                Username.FromDiscord("inviter")
            ),
            At
        );

        embed.Color.ShouldBe(GrimoireColor.Green);
        Field(embed, "Invite Used")
            .ShouldBe("https://discord.gg/abc (3 uses)\n**Created By:** inviter");
        embed.Footer!.Text.ShouldBe("Total Members: 42");
        embed.Fields!.ShouldNotContain(field => field.Name == "New Account");
    }

    [Fact]
    public void AJoin_OfANewAccount_IsYellow_WithANewAccountField()
    {
        var embed = RecordJoin.Joined(
            new JoinedMember(Profile(), At.AddDays(-6), 2),
            new InviteUsed.Unknown(),
            At
        );

        embed.Color.ShouldBe(GrimoireColor.Yellow);
        embed.Fields!.ShouldContain(field => field.Name == "New Account");
    }

    [Fact]
    public void AnAccountExactlySevenDaysOld_IsNotNew() =>
        RecordJoin
            .Joined(new JoinedMember(Profile(), At.AddDays(-7), 2), new InviteUsed.Unknown(), At)
            .Color.ShouldBe(GrimoireColor.Green);

    [Fact]
    public void TheInviteText_SaysWhyItIsUnknown()
    {
        RecordJoin
            .InviteText(new InviteUsed.CannotSee())
            .ShouldBe("Unknown (I need Manage Server to see invites)");
        RecordJoin.InviteText(new InviteUsed.Unknown()).ShouldBe("Unknown Invite");
        RecordJoin.InviteText(new InviteUsed.Vanity()).ShouldBe("Vanity Invite");
        RecordJoin
            .InviteText(new InviteUsed.Invite(InviteUrl.FromDiscord("u"), 1, None))
            .ShouldBe("u (1 uses)\n**Created By:** Unknown");
    }

    [Fact]
    public void ALeave_ListsTheRoles()
    {
        var left = new LeftMember(
            Guild,
            TheMember,
            UserAvatar("abc"),
            At.AddYears(-1),
            At.AddDays(-3),
            [new RoleId(7), new RoleId(8)],
            41
        );
        var embed = LogLeave.Left(left, At);

        embed.Color.ShouldBe(GrimoireColor.Red);
        Field(embed, "Roles[2]").ShouldBe("<@&7> <@&8>");
        Field(embed, "Joined").ShouldStartWith("<t:");
    }

    [Fact]
    public void ALeave_OfAnUncachedMember_ShowsNoRolesAndAnUnknownJoin()
    {
        var embed = LogLeave.Left(
            new LeftMember(Guild, TheMember, UserAvatar("abc"), At, None, [], 1),
            At
        );

        Field(embed, "Roles[0]").ShouldBe("None");
        Field(embed, "Joined").ShouldBe("Unknown");
    }

    [Fact]
    public void ALeave_WithManyRoles_SplitsThemAcrossFields()
    {
        var roles = toSeq(
            Enumerable
                .Range(1, 120)
                .Select(id => new RoleId((ulong)id + 1_000_000_000_000_000L))
                .ToArray()
        );
        var embed = LogLeave.Left(
            new LeftMember(Guild, TheMember, UserAvatar("abc"), At, None, roles, 1),
            At
        );

        embed.Fields!.Count.ShouldBeGreaterThan(4);
        embed.Fields!.ShouldAllBe(field => field.Value!.Length <= 1024);
    }

    [Fact]
    public void SeveralInvites_AreListed()
    {
        RecordJoin
            .InviteText(
                new InviteUsed.Several(
                    [
                        InviteUrl.FromDiscord("https://discord.gg/a"),
                        InviteUrl.FromDiscord("https://discord.gg/b"),
                    ],
                    2
                )
            )
            .ShouldBe("Unknown Invite (one of https://discord.gg/a, https://discord.gg/b)");
        RecordJoin
            .InviteText(
                new InviteUsed.Several(
                    [
                        InviteUrl.FromDiscord("https://discord.gg/a"),
                        InviteUrl.FromDiscord("https://discord.gg/b"),
                        InviteUrl.FromDiscord("https://discord.gg/c"),
                    ],
                    5
                )
            )
            .ShouldBe(
                "Unknown Invite (one of https://discord.gg/a, https://discord.gg/b, https://discord.gg/c and 2 more)"
            );
    }
}
