// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.Features.Leveling.Compaction;
using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.Leveling;

/// <summary>The compaction worker against the real host and Postgres.</summary>
[Collection(TestCollections.Leveling)]
public sealed class XpCompactionTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(Guild.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.SetModuleAsync(Module.Leveling, true);
    }

    public async ValueTask DisposeAsync()
    {
        await this._bot.DisposeAsync();
        await database.ResetDatabase();
        await RefreshLeaderboardAsync();
    }

    /// <summary>Old earned rows become one; every member's total and <c>/Level</c> stay the same.</summary>
    [Fact]
    public async Task OldEarnedXp_IsFolded_AndTotalsAndLevelsAreUnchanged()
    {
        await SeedAsync(Guild.User1, DateTimeOffset.UtcNow.AddDays(-45), 7, 9, 11);
        await SeedAsync(Guild.User1, DateTimeOffset.UtcNow.AddDays(-1), 5);
        await SeedAsync(Guild.Moderator, DateTimeOffset.UtcNow.AddDays(-45), 4);
        var before = await LevelAsync(Guild.User1);
        var totalsBefore = await TotalsAsync();

        await this._bot.RunEffectTickAsync<XpCompaction>();

        (await RowsAsync(Guild.User1)).ShouldBe(2);
        (await RowsAsync(Guild.Moderator)).ShouldBe(1);
        (await LevelAsync(Guild.User1)).ShouldBe(before);
        (await TotalsAsync()).ShouldBe(totalsBefore);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    private async Task SeedAsync(FakeUser user, DateTimeOffset at, params int[] amounts)
    {
        await using var seed = database.CreateDbContext();
        seed.XpHistory.AddRange(amounts.Select((xp, index) => EarnedXp.Create(PositiveXpAmount.Create(xp).ShouldSucceed(),
            new UserId(user.Id), GuildId, at.AddMinutes(index))));
        await seed.SaveChangesAsync(Token);
    }

    private async Task<int> RowsAsync(FakeUser user)
    {
        await using var dbContext = database.CreateDbContext();
        return await dbContext.XpHistory.CountAsync(xp => xp.UserId == new UserId(user.Id) && xp.GuildId == GuildId,
            Token);
    }

    private async Task<(string Xp, string Level, string Progress)> LevelAsync(FakeUser user)
    {
        var embed = (await this._bot.RunSlashCommandAndWaitAsync("level", user)).Embed!;
        return (Field(embed, "XP"), Field(embed, "Level"), Field(embed, "Progress"));
    }

    private async Task<List<(ulong User, long Xp)>> TotalsAsync()
    {
        await using var dbContext = database.CreateDbContext();
        return (await dbContext.XpHistory.Where(xp => xp.GuildId == GuildId)
                .GroupBy(xp => xp.UserId)
                .Select(group => new { group.Key, Xp = group.Sum(xp => xp.RawXp) })
                .ToListAsync(Token))
            .Select(row => (User: row.Key.Value, row.Xp)).OrderBy(row => row.User).ToList();
    }

    private async Task RefreshLeaderboardAsync()
    {
        await using var dbContext = database.CreateDbContext();
        await dbContext.Database.ExecuteSqlRawAsync("REFRESH MATERIALIZED VIEW leaderboard_view", Token);
    }

    private static string Field(JsonNode embed, string name)
        => embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)!["value"]!
            .GetValue<string>();
}
