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
    private GuildId GuildId => new(this.Guild.Id);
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
        await this.RefreshLeaderboardAsync();
    }

    /// <summary>Old earned rows become one; every member's total and <c>/Level</c> stay the same.</summary>
    [Fact]
    public async Task OldEarnedXp_IsFolded_AndTotalsAndLevelsAreUnchanged()
    {
        await this.SeedAsync(this.Guild.User1, DateTimeOffset.UtcNow.AddDays(-45), 7, 9, 11);
        await this.SeedAsync(this.Guild.User1, DateTimeOffset.UtcNow.AddDays(-1), 5);
        await this.SeedAsync(this.Guild.Moderator, DateTimeOffset.UtcNow.AddDays(-45), 4);
        var before = await this.LevelAsync(this.Guild.User1);
        var totalsBefore = await this.TotalsAsync();

        await this._bot.RunEffectTickAsync<XpCompaction>();

        (await this.RowsAsync(this.Guild.User1)).ShouldBe(2);
        (await this.RowsAsync(this.Guild.Moderator)).ShouldBe(1);
        (await this.LevelAsync(this.Guild.User1)).ShouldBe(before);
        (await this.TotalsAsync()).ShouldBe(totalsBefore);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    private async Task SeedAsync(FakeUser user, DateTimeOffset at, params int[] amounts)
    {
        foreach (var (xp, index) in amounts.Select((xp, index) => (xp, index)))
            await database.Rows.EarnAsync(
                this.GuildId,
                new UserId(user.Id),
                xp,
                at.AddMinutes(index)
            );
    }

    private async Task<int> RowsAsync(FakeUser user) =>
        (await database.Rows.EntriesAsync(this.GuildId, new UserId(user.Id))).Count;

    private async Task<(string Xp, string Level, string Progress)> LevelAsync(FakeUser user)
    {
        var embed = (await this._bot.RunSlashCommandAndWaitAsync("level", user)).Embed!;
        return (Field(embed, "XP"), Field(embed, "Level"), Field(embed, "Progress"));
    }

    private async Task<List<(ulong User, long Xp)>> TotalsAsync()
    {
        return
        [
            .. (await database.Rows.EntriesAsync(this.GuildId))
                .GroupBy(xp => xp.UserId)
                .Select(group => (User: unchecked((ulong)group.Key), Xp: group.Sum(xp => xp.Xp)))
                .OrderBy(row => row.User),
        ];
    }

    private Task RefreshLeaderboardAsync() => database.Rows.RefreshLeaderboardAsync();

    private static string Field(JsonNode embed, string name) =>
        embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)![
            "value"
        ]!.GetValue<string>();
}
