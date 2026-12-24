// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.Retention;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Grimoire.IntegrationTests.Logging;

/// <summary>
///     <c>LogRetention</c>. Each tick deletes saved messages older than 31 days; on the first tick and then once a
///     day it keeps the newest three avatar, nickname and username rows per member. Ticks run by hand.
/// </summary>
[Collection(TestCollections.Logging)]
public sealed class LogRetentionTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    [Fact]
    public async Task SavedMessages_OlderThan31Days_AreDeleted()
    {
        foreach (var (id, age) in new[] { (1UL, 32), (2UL, 30) })
            await database.Rows.SaveMessageAsync(
                id,
                this.GuildId,
                new ChannelId(this.Guild.General.Id),
                new UserId(this.Guild.User1.Id),
                DateTimeOffset.UtcNow.AddDays(-age)
            );

        await this._bot.RunEffectTickAsync<LogRetention>();

        (await database.Rows.MessageIdsAsync(this.GuildId)).ShouldBe([new MessageId(2)]);
    }

    /// <summary>
    ///     The history trim runs on the first tick and then once a day. The message purge runs every tick.
    /// </summary>
    [Fact]
    public async Task UserHistory_IsTrimmedOnceADay()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, configureHost: builder =>
            builder.Services.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock))
        );
        var user = new UserId(this.Guild.User1.Id);

        await this.AddAvatarsAsync(user, 5);
        await this._bot.RunEffectTickAsync<LogRetention>();
        (await this.AvatarCountAsync(user)).ShouldBe(3);

        await this.AddAvatarsAsync(user, 2);
        clock.Advance(TimeSpan.FromHours(23));
        await this._bot.RunEffectTickAsync<LogRetention>();
        (await this.AvatarCountAsync(user)).ShouldBe(5, "less than a day since the last trim");

        clock.Advance(TimeSpan.FromHours(1));
        await this._bot.RunEffectTickAsync<LogRetention>();
        (await this.AvatarCountAsync(user)).ShouldBe(3);
    }

    private async Task AddAvatarsAsync(UserId user, int count)
    {
        for (var i = 1; i <= count; i++)
            await database.Rows.RecordAvatarAsync(
                this.GuildId,
                user,
                $"https://cdn/{Guid.NewGuid()}.png",
                DateTimeOffset.UtcNow.AddDays(-10 + i)
            );
    }

    private async Task<int> AvatarCountAsync(UserId user) =>
        (await database.Rows.AvatarsAsync(user)).Count;

    /// <summary>Only the newest three avatar, nickname and username rows are kept per member.</summary>
    [Fact]
    public async Task UserHistory_IsTrimmedToTheNewestThree()
    {
        var user = new UserId(this.Guild.User1.Id);
        for (var i = 1; i <= 5; i++)
            await database.Rows.RecordProfileAsync(
                this.GuildId,
                user,
                $"name{i}",
                $"nick{i}",
                $"https://cdn/{i}.png",
                DateTimeOffset.UtcNow.AddDays(-10 + i)
            );

        await this._bot.RunEffectTickAsync<LogRetention>();

        var avatars = await database.Rows.AvatarsAsync(user);
        avatars.Take(2).ShouldBe(["https://cdn/4.png", "https://cdn/5.png"]);
        avatars.Count.ShouldBe(3);
        (await database.Rows.DisplayNamesAsync(user)).Count.ShouldBe(3);
        (await database.Rows.UsernamesAsync(user)).Take(2).ShouldBe(["name4", "name5"]);
        (await database.Rows.AvatarsAsync(new UserId(this.Guild.Moderator.Id))).Count.ShouldBe(
            1,
            "other members' history is untouched"
        );
    }
}
