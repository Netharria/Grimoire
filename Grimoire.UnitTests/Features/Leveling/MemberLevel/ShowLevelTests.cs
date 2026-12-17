// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Leveling;
using Grimoire.Features.Leveling.MemberLevel;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Leveling.LevelingFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Leveling.MemberLevel;

/// <summary><c>/Level</c>: the next reward, and the embed against the fake runtime.</summary>
public sealed class ShowLevelTests
{
    private readonly TestEnv _env = Seeded(new TestEnv());

    private static Option<RoleId> Next(LevelRewards rewards, int level, Seq<RoleSnapshot>? roles = null) =>
        NextReward.Of(rewards, Level.FromDatabase(level), Layout(roles: roles)).Map(reward => reward.RoleId);

    private async Task<DiscordEmbed> EmbedAsync(long total, UserSnapshot? target = null)
    {
        this._env.Database.Returns(XpSql.TotalName, total);
        var request = LevelRequest.Validate(Slash("Level"), target ?? TheEarner.User).ShouldSucceed();
        return (await this._env.Run(ShowLevel<GrimoireRuntime>.Run(request)).ShouldSucceed()).Embed;
    }

    private static string Field(DiscordEmbed embed, string name) => embed.Fields!.Single(field => field.Name == name).Value!;

    [Fact]
    public void TheLowestRewardAboveTheLevel_IsNext()
        => Next(RewardsOf(Reward(Gold, 9), Reward(Silver, 6), Reward(Bronze, 2)), 3).ShouldBe(Some(Silver));

    [Fact]
    public void ARewardAtTheLevel_IsNotNext()
        => Next(RewardsOf(Reward(Bronze, 3), Reward(Silver, 6)), 3).ShouldBe(Some(Silver));

    [Fact]
    public void ARewardWhoseRoleIsGone_IsSkipped()
        => Next(RewardsOf(Reward(Bronze, 4), Reward(Silver, 6)), 3, Roles.Filter(role => role.Id != Bronze))
            .ShouldBe(Some(Silver));

    [Fact]
    public void NothingAbove_IsNone()
        => Next(RewardsOf(Reward(Bronze, 2)), 3).ShouldBe(None);

    [Fact]
    public void TwoAtTheSameLevel_TheLowerRoleIdIsNext()
        => Next(RewardsOf(Reward(Silver, 5), Reward(Bronze, 5)), 3).ShouldBe(Some(Bronze));

    [Fact]
    public async Task AMember_ShowsTheirLevel_AndTheNextReward()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 9)));

        var embed = await EmbedAsync(100);

        Field(embed, "XP").ShouldBe("100");
        Field(embed, "Level").ShouldBe("5");
        Field(embed, "Next Reward").ShouldBe($"<@&{Bronze}>\n at level 9");
        embed.Footer!.Text.ShouldBe(GuildName);
        embed.Footer.IconUrl?.ToUri().ShouldBe(new Uri("https://cdn.test/icon.png"));
    }

    [Fact]
    public async Task AUserWhoLeft_ShowsTheirUsername_InBlurple()
    {
        var gone = User(new UserId(77)) with { Username = Username.Create("gone") };

        var embed = await EmbedAsync(0, gone);

        embed.Title.ShouldBe("Level and EXP for gone");
        embed.Color.ShouldBe(DiscordColor.Blurple);
        Field(embed, "Level").ShouldBe("1");
    }

    [Fact]
    public async Task UnreadableRewards_ShowAsUnavailable()
    {
        this._env.Settings.Fails<LevelRewards>(new Unavailable("down"));

        Field(await EmbedAsync(10), "Next Reward").ShouldBe("Unavailable");
    }

    [Fact]
    public async Task UnreadableLevelingSettings_FailTheCommand()
    {
        this._env.Settings.Fails<LevelingConfig>(new Unavailable("down"));
        this._env.Database.Returns(XpSql.TotalName, 10L);

        (await this._env.Run(ShowLevel<GrimoireRuntime>.Run(
                LevelRequest.Validate(Slash("Level"), TheEarner.User).ShouldSucceed())))
            .ShouldFail().ShouldBeOfType<Unavailable>();
    }
}
