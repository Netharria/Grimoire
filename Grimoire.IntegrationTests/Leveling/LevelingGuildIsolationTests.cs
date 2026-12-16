// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.IntegrationTests.FakeDiscord;
using XpOption = Grimoire.Features.Leveling.Awards.ReclaimUserXp.XpOption;

namespace Grimoire.IntegrationTests.Leveling;

/// <summary>
///     Leveling command cases that need two guilds: rewards,
///     ignores and reclaimed XP stay in the guild they belong to. Guild A is <c>Test-A</c>, B is <c>Test-B</c>.
/// </summary>
[Collection(TestCollections.Leveling)]
public sealed class LevelingGuildIsolationTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild A => this._bot.Guild;
    private FakeGuild B => this._bot.SecondGuild!;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database, secondGuild: true);
        await this._bot.ConfigureModerationAsync();
        await this._bot.ConfigureModerationAsync(B);
        await this._bot.SetModuleAsync(Module.Leveling, true);
        await this._bot.SetModuleAsync(Module.Leveling, true, B);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>Rewards added in B don't show in A's View.</summary>
    [Fact]
    public async Task RewardsInB_DoNotShowInA()
    {
        (await this._bot.RunSlashCommandAndWaitAsync(B.General, "rewards", B.Admin,
                SlashOption.Subcommand("add", SlashOption.Role("role", B.KickerRoleId),
                    SlashOption.Integer("level", 2))))
            .Description.ShouldBe($"<@&{B.KickerRoleId}> is now a reward at level 2.");

        (await this._bot.RunSlashCommandAndWaitAsync(A.General, "rewards", A.Admin, SlashOption.Subcommand("view")))
            .Description.ShouldBe("This server does not have any rewards.");
    }

    /// <summary>A member ignored in A still earns in B.</summary>
    [Fact]
    public async Task AMemberIgnoredInA_StillEarnsInB()
    {
        await this._bot.RunSlashCommandAndWaitAsync(A.General, "ignore", A.Admin,
            SlashOption.Subcommand("add", SlashOption.MentionableUser("items_0", A.User1)));

        this._bot.SendMessage(A.User1, B.General, "hello from B");

        (await WaitForEarnedRowsAsync(B, count => count >= 1)).ShouldBe(1);
        this._bot.SendMessage(A.User1, A.General, "hello from A");
        (await this._bot.AfterSettlingAsync(() => EarnedRowsAsync(A))).ShouldBe(0);
    }

    /// <summary>Reclaim All in A only takes A's XP.</summary>
    [Fact]
    public async Task ReclaimAllInA_OnlyCountsAsXp()
    {
        await using (var seed = database.CreateDbContext())
        {
            seed.XpHistory.Add(EarnedXp.Create(PositiveXpAmount.Create(20).ShouldSucceed(), new UserId(A.User1.Id),
                new GuildId(A.Id), DateTimeOffset.UtcNow.AddMinutes(-10)));
            seed.XpHistory.Add(EarnedXp.Create(PositiveXpAmount.Create(50).ShouldSucceed(), new UserId(A.User1.Id),
                new GuildId(B.Id), DateTimeOffset.UtcNow.AddMinutes(-10)));
            await seed.SaveChangesAsync(Token);
        }

        (await this._bot.RunSlashCommandAndWaitAsync(A.General, "reclaim", A.Moderator,
                SlashOption.User("user", A.User1), SlashOption.Enum("option", XpOption.All)))
            .Description.ShouldBe($"20 xp has been taken from {A.User1.Mention}.");

        await using var dbContext = database.CreateDbContext();
        (await dbContext.XpHistory.Where(xp => xp.GuildId == new GuildId(A.Id)).SumAsync(xp => xp.RawXp, Token))
            .ShouldBe(0);
        (await dbContext.XpHistory.Where(xp => xp.GuildId == new GuildId(B.Id)).SumAsync(xp => xp.RawXp, Token))
            .ShouldBe(50);
    }

    private Task<int> WaitForEarnedRowsAsync(FakeGuild guild, Func<int, bool> isDone)
        => GrimoireTestBot.EventuallyAsync(() => EarnedRowsAsync(guild), isDone);

    private async Task<int> EarnedRowsAsync(FakeGuild guild)
    {
        await using var dbContext = database.CreateDbContext();
        return await dbContext.XpHistory.OfType<EarnedXp>()
            .CountAsync(xp => xp.GuildId == new GuildId(guild.Id) && xp.UserId == new UserId(A.User1.Id), Token);
    }
}
