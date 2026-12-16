// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Structs;
using Grimoire.Features.Logging.UserLogging;
using LanguageExt;
using static Grimoire.UnitTests.Features.Logging.UserLogging.UserLogFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Logging.UserLogging;

public sealed class UserLogEmbedsTests
{
    private static string Field(DiscordEmbed embed, string name) => embed.Fields!.Single(field => field.Name == name).Value!;

    [Fact]
    public void Username_ShowsBeforeAndAfter_WithTheUsersOwnAvatar()
    {
        var embed = UserLogEmbeds.UsernameChanged(Profile(), Username.Create("old"), Username.Create("new"), At);

        embed.Author!.Name.ShouldBe("Username Updated");
        Field(embed, "User").ShouldBe("<@40>");
        Field(embed, "Before").ShouldBe("old");
        Field(embed, "After").ShouldBe("new");
        embed.Thumbnail!.Url!.ToString().ShouldBe(UserAvatar("abc"));
        embed.Color.ShouldBe((DiscordColor?)GrimoireColor.Mint);
    }

    [Fact]
    public void DisplayName_IsWordedAsADisplayName_AndNoneShowsNone()
    {
        var embed = UserLogEmbeds.DisplayNameChanged(Profile(), None, DisplayName.FromDiscord("nick"), At);

        embed.Author!.Name.ShouldBe("Display Name Updated");
        Field(embed, "Before").ShouldBe("`None`");
        Field(embed, "After").ShouldBe("nick");
    }

    [Fact]
    public void Avatar_ShowsTheOldOneAsThumbnail()
    {
        var embed = UserLogEmbeds.AvatarChanged(Profile(), AvatarFileName.Create("https://cdn.discordapp.com/avatars/40/old.png?size=128"), At).Build();

        embed.Author!.Name.ShouldBe("Avatar Updated");
        embed.Thumbnail!.Url!.ToString().ShouldBe("https://cdn.discordapp.com/avatars/40/old.png?size=128");
        embed.Color.ShouldBe((DiscordColor?)GrimoireColor.Purple);
    }

    [Fact]
    public void AJoin_OfAnOldAccount_IsGreen_WithTheInvite()
    {
        var joined = new JoinedMember(Profile(), At.AddYears(-1), 42);
        var embed = UserLogEmbeds.Joined(joined,
            new InviteUsed.Invite(InviteUrl.Create("https://discord.gg/abc"), 3, Username.Create("inviter")), At);

        embed.Color.ShouldBe((DiscordColor?)GrimoireColor.Green);
        Field(embed, "Invite Used").ShouldBe("https://discord.gg/abc (3 uses)\n**Created By:** inviter");
        embed.Footer!.Text.ShouldBe("Total Members: 42");
        embed.Fields!.ShouldNotContain(field => field.Name == "New Account");
    }

    [Fact]
    public void AJoin_OfANewAccount_IsYellow_WithANewAccountField()
    {
        var embed = UserLogEmbeds.Joined(new JoinedMember(Profile(), At.AddDays(-6), 2), new InviteUsed.Unknown(), At);

        embed.Color.ShouldBe((DiscordColor?)GrimoireColor.Yellow);
        embed.Fields!.ShouldContain(field => field.Name == "New Account");
    }

    [Fact]
    public void AnAccountExactlySevenDaysOld_IsNotNew() =>
        UserLogEmbeds.Joined(new JoinedMember(Profile(), At.AddDays(-7), 2), new InviteUsed.Unknown(), At)
            .Color.ShouldBe((DiscordColor?)GrimoireColor.Green);

    [Fact]
    public void TheInviteText_SaysWhyItIsUnknown()
    {
        UserLogEmbeds.InviteText(new InviteUsed.CannotSee()).ShouldBe("Unknown (I need Manage Server to see invites)");
        UserLogEmbeds.InviteText(new InviteUsed.Unknown()).ShouldBe("Unknown Invite");
        UserLogEmbeds.InviteText(new InviteUsed.Vanity()).ShouldBe("Vanity Invite");
        UserLogEmbeds.InviteText(new InviteUsed.Invite(InviteUrl.Create("u"), 1, None))
            .ShouldBe("u (1 uses)\n**Created By:** Unknown");
    }

    [Fact]
    public void ALeave_ListsTheRoles()
    {
        var left = new LeftMember(Guild, TheMember, UserAvatar("abc"), At.AddYears(-1), At.AddDays(-3),
            [new RoleId(7), new RoleId(8)], 41);
        var embed = UserLogEmbeds.Left(left, At);

        embed.Color.ShouldBe((DiscordColor?)GrimoireColor.Red);
        Field(embed, "Roles[2]").ShouldBe("<@&7> <@&8>");
        Field(embed, "Joined").ShouldStartWith("<t:");
    }

    [Fact]
    public void ALeave_OfAnUncachedMember_ShowsNoRolesAndAnUnknownJoin()
    {
        var embed = UserLogEmbeds.Left(new LeftMember(Guild, TheMember, UserAvatar("abc"), At, None, [], 1), At);

        Field(embed, "Roles[0]").ShouldBe("None");
        Field(embed, "Joined").ShouldBe("Unknown");
    }

    [Fact]
    public void ALeave_WithManyRoles_SplitsThemAcrossFields()
    {
        var roles = toSeq(Enumerable.Range(1, 120).Select(id => new RoleId((ulong)id + 1_000_000_000_000_000L)).ToArray());
        var embed = UserLogEmbeds.Left(new LeftMember(Guild, TheMember, UserAvatar("abc"), At, None, roles, 1), At);

        embed.Fields!.Count.ShouldBeGreaterThan(4);
        embed.Fields!.ShouldAllBe(field => field.Value!.Length <= 1024);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InviteUsed_ARefusedListing_CannotSee_EvenWithAVanityUrl(bool vanity) =>
        InviteUsed.Of(Fin.Fail<Option<Invite>>(new Forbidden("no")), vanity).ShouldBeOfType<InviteUsed.CannotSee>();

    [Fact]
    public void InviteUsed_NoMatch_IsVanityOnlyWithAVanityUrl()
    {
        InviteUsed.Of(Fin.Succ(Option<Invite>.None), true).ShouldBeOfType<InviteUsed.Vanity>();
        InviteUsed.Of(Fin.Succ(Option<Invite>.None), false).ShouldBeOfType<InviteUsed.Unknown>();
    }

    [Fact]
    public void InviteUsed_AFailedListing_IsUnknown_EvenWithAVanityUrl() =>
        InviteUsed.Of(Fin.Fail<Option<Invite>>(new Unavailable("down")), true).ShouldBeOfType<InviteUsed.Unknown>();

    [Fact]
    public void InviteUsed_AMatch_IsThatInvite() =>
        InviteUsed.Of(Fin.Succ(Some(new Invite
            {
                Code = InviteCode.Create("abc"), Inviter = null, Uses = 4, MaxUses = 0,
                Url = InviteUrl.Create("https://discord.gg/abc")
            })), true)
            .ShouldBe(new InviteUsed.Invite(InviteUrl.Create("https://discord.gg/abc"), 4, None));
}
