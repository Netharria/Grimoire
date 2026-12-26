// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Leveling.MemberLevel;
using Grimoire.Features.Logging.UserLogging;
using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Sins;
using Grimoire.Features.Shared.UserInfo;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Features.Moderation.Sins.SinFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared;

/// <summary>/UserInfo against the fake runtime.</summary>
public sealed class UserInfoTests
{
    private static readonly RoleId _rewardRole = new(500);
    private static readonly RoleId _laterRewardRole = new(501);

    private readonly TestEnv _env = new();

    private Task<Fin<Reply>> Info(Option<DiscordColor> banner = default) =>
        this._env.Run(
            ShowUserInfo<CommandRuntime>.Run(
                UserInfoRequest
                    .Validate(Slash("UserInfo"), new UserInfoInput(Call(), User(Target), banner))
                    .ShouldSucceed()
            )
        );

    private void Modules(bool userLog = false, bool leveling = false, bool moderation = false) =>
        this._env.Settings.Has(
            Guild,
            new ModuleStates
            {
                UserLog = userLog,
                Leveling = leveling,
                Moderation = moderation,
            }
        );

    private static Seq<string> Names(DiscordEmbed embed) => FieldNames(embed);

    [Fact]
    public void AMembersProfile_ComesFromTheGuild()
    {
        var member = Member(Target, 10) with { Nickname = Some("Nick"), JoinedAt = At };
        member = member with { Colour = new DiscordColor(0x123456) };

        var profile = Profile.Of(User(Target), None, member);

        (profile.Colour, profile.Name, profile.JoinedAt, profile.Roles).ShouldBe(
            (new DiscordColor(0x123456), "Nick", Some(At), member.Roles)
        );
    }

    [Fact]
    public void AnyoneElsesProfile_ComesFromTheirAccount()
    {
        Profile
            .Of(User(Target), None, None)
            .ShouldBe(
                new Profile(DiscordColor.Blurple, "someone", "https://cdn.test/a.png", None, [])
            );
        Profile
            .Of(User(Target), new DiscordColor(0xff0000), None)
            .Colour.ShouldBe(new DiscordColor(0xff0000));
    }

    [Fact]
    public async Task WithEveryModuleOff_ShowsOnlyTheJoinDate()
    {
        var reply = await this.Info().ShouldSucceed();

        Names(reply.Embed).ShouldBe(["Joined On"]);
        Field(reply.Embed, "Joined On").ShouldBe("Not On Server");
        reply.Embed.Author!.Name.ShouldBe("User info for someone");
        this._env.Journal.Entries.ShouldNotContain(entry => entry.StartsWith("db "));
    }

    [Fact]
    public async Task UserLog_ShowsTheNewestNames_OrUnknown()
    {
        this.Modules(true);
        this._env.Database.Returns(
                "UserLog.Usernames",
                Username.FromDiscord("new"),
                Username.FromDiscord("old")
            )
            .Returns<DisplayName>("UserLog.DisplayNames");

        var reply = await this.Info().ShouldSucceed();

        (Field(reply.Embed, "Usernames"), Field(reply.Embed, "Display Names")).ShouldBe(
            ("new\nold", "Unknown Display Names")
        );
        Value(this._env.Database.Calls[0].Parameters!, "Limit").ShouldBe(3);
    }

    [Fact]
    public async Task Leveling_ShowsTheLevel_TheRewardsEarned_AndWhetherTheyCanGainXp()
    {
        this.Modules(leveling: true);
        this._env.Settings.Has(
            Guild,
            LevelRewards
                .Empty.Set(new RewardEntry(_rewardRole, Level.FromDatabase(1), None))
                .Document.Set(new RewardEntry(_laterRewardRole, Level.FromDatabase(500), None))
                .Document
        );
        this._env.Database.Returns("Xp.Total", 0L);

        var reply = await this.Info().ShouldSucceed();

        (
            Field(reply.Embed, "Level"),
            Field(reply.Embed, "Can Gain Xp"),
            Field(reply.Embed, "Earned Rewards")
        ).ShouldBe(("1", "Yes", "<@&500>"));
    }

    [Fact]
    public async Task AnExcludedMember_CantGainXp()
    {
        this.Modules(leveling: true);
        this._env.Settings.Has(
            Guild,
            XpExclusions.Empty.Add([new XpTarget.Member(Target)]).Document
        );
        this._env.Database.Returns("Xp.Total", 0L);

        Field((await this.Info().ShouldSucceed()).Embed, "Can Gain Xp").ShouldBe("No");
    }

    /// <summary>Failed rewards leave out only the level fields; the rest of the profile is shown.</summary>
    [Fact]
    public async Task FailedRewards_LeaveOutOnlyTheLevelFields()
    {
        this.Modules(leveling: true, moderation: true);
        this._env.Settings.Fails<LevelRewards>(new Unavailable("down"));
        this._env.Database.Returns("Xp.Total", 0L).Returns<SinSql.SinRow>("Sins.ForUser");

        var reply = await this.Info().ShouldSucceed();

        Names(reply.Embed).ShouldBe(["Joined On", "Warns", "Mutes", "Bans"]);
    }

    [Fact]
    public async Task FailedExclusions_SayItsUnknown()
    {
        this.Modules(leveling: true);
        this._env.Settings.Fails<XpExclusions>(new Unavailable("down"));
        this._env.Database.Returns("Xp.Total", 0L);

        Field((await this.Info().ShouldSucceed()).Embed, "Can Gain Xp").ShouldBe("Unknown");
    }

    /// <summary>Only sins that still count; pardoned and lapsed ones are left out.</summary>
    [Fact]
    public async Task TheSinCounts_AreActiveSinsOnly()
    {
        this.Modules(moderation: true);
        this._env.Settings.Has(
            Guild,
            new ModerationConfig
            {
                AutoPardonAfter = AutoPardonWindow.FromDatabase(TimeSpan.FromDays(10)),
            }
        );
        this._env.Database.Returns(
            "Sins.ForUser",
            Row(1, SinType.Warn, At.AddDays(-1)),
            Row(2, SinType.Warn, At.AddDays(-1), pardonedAt: At),
            Row(3, SinType.Mute, At.AddDays(-30)),
            Row(4, SinType.Ban, At.AddDays(-2))
        );

        var reply = await this.Info().ShouldSucceed();

        (
            Field(reply.Embed, "Warns"),
            Field(reply.Embed, "Mutes"),
            Field(reply.Embed, "Bans")
        ).ShouldBe(("1", "0", "1"));
    }

    [Fact]
    public async Task AMember_HasTheirJoinDate()
    {
        this._env.Discord.Has(Member(Target, 10) with { JoinedAt = At });

        Field((await this.Info().ShouldSucceed()).Embed, "Joined On")
            .ShouldBe($"<t:{At.ToUnixTimeSeconds()}:R>");
    }

    [Fact]
    public void AMemberWithNoAvatar_UsesTheirAccountsAvatar()
    {
        Profile
            .Of(User(Target), None, Member(Target, 10) with { AvatarUrl = "" })
            .AvatarUrl.ShouldBe("https://cdn.test/a.png");
        Profile
            .Of(
                User(Target),
                None,
                Member(Target, 10) with
                {
                    AvatarUrl = "https://cdn.test/guild.png",
                }
            )
            .AvatarUrl.ShouldBe("https://cdn.test/guild.png");
    }

    [Fact]
    public void EveryField_IsInline()
    {
        var embed = ShowUserInfo.Info(
            Profile.Of(User(Target), None, None),
            NamesInfo.Fields(new NameHistory([Username.FromDiscord("a")], []))
                + LevelInfo.Fields(new LevelSection(2, Some(true), []))
                + SinInfo.Fields(new SinCounts(1, 2, 3, 4))
        );

        embed
            .Fields!.Select(field => (field.Name, field.Inline))
            .ShouldBe([
                ("Joined On", true),
                ("Usernames", true),
                ("Display Names", true),
                ("Level", true),
                ("Can Gain Xp", true),
                ("Earned Rewards", true),
                ("Warns", true),
                ("Mutes", true),
                ("Bans", true),
            ]);
        (Field(embed, "Usernames"), Field(embed, "Earned Rewards"), Field(embed, "Bans")).ShouldBe(
            ("a", "None", "3")
        );
    }

    [Fact]
    public void NoKnownNames_SaySo() =>
        NamesInfo
            .Fields(new NameHistory([], []))
            .ShouldBe([
                new InfoField("Usernames", "Unknown Usernames"),
                new InfoField("Display Names", "Unknown Display Names"),
            ]);
}
