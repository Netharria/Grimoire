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
    private GuildId GuildId => new(Guild.Id);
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
        await using (var seed = database.CreateDbContext())
        {
            seed.Messages.AddRange(Message(1, 32), Message(2, 30));
            await seed.SaveChangesAsync(Token);
        }

        await this._bot.RunEffectTickAsync<LogRetention>();

        await using var dbContext = database.CreateDbContext();
        (await dbContext.Messages.Where(message => message.GuildId == GuildId).Select(message => message.Id)
                .ToListAsync(Token))
            .ShouldBe([new MessageId(2)]);
    }

    /// <summary>
    ///     The history trim runs on the first tick and then once a day. The message purge runs every tick.
    /// </summary>
    [Fact]
    public async Task UserHistory_IsTrimmedOnceADay()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database,
            configureHost: builder => builder.Services.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock)));
        var user = new UserId(Guild.User1.Id);

        await AddAvatarsAsync(user, 5);
        await this._bot.RunEffectTickAsync<LogRetention>();
        (await AvatarCountAsync(user)).ShouldBe(3);

        await AddAvatarsAsync(user, 2);
        clock.Advance(TimeSpan.FromHours(23));
        await this._bot.RunEffectTickAsync<LogRetention>();
        (await AvatarCountAsync(user)).ShouldBe(5, "less than a day since the last trim");

        clock.Advance(TimeSpan.FromHours(1));
        await this._bot.RunEffectTickAsync<LogRetention>();
        (await AvatarCountAsync(user)).ShouldBe(3);
    }

    private async Task AddAvatarsAsync(UserId user, int count)
    {
        await using var seed = database.CreateDbContext();
        for (var i = 1; i <= count; i++)
            seed.Avatars.Add(new Avatar
            {
                UserId = user,
                GuildId = GuildId,
                FileName = AvatarFileName.Create($"https://cdn/{Guid.NewGuid()}.png"),
                Timestamp = DateTimeOffset.UtcNow.AddDays(-10 + i)
            });
        await seed.SaveChangesAsync(Token);
    }

    private async Task<int> AvatarCountAsync(UserId user)
    {
        await using var dbContext = database.CreateDbContext();
        return await dbContext.Avatars.CountAsync(avatar => avatar.UserId == user, Token);
    }

    /// <summary>Only the newest three avatar, nickname and username rows are kept per member.</summary>
    [Fact]
    public async Task UserHistory_IsTrimmedToTheNewestThree()
    {
        var user = new UserId(Guild.User1.Id);
        await using (var seed = database.CreateDbContext())
        {
            for (var i = 1; i <= 5; i++)
            {
                var at = DateTimeOffset.UtcNow.AddDays(-10 + i);
                seed.Avatars.Add(new Avatar
                {
                    UserId = user,
                    GuildId = GuildId,
                    FileName = AvatarFileName.Create($"https://cdn/{i}.png"),
                    Timestamp = at
                });
                seed.ServerDisplayNameHistory.Add(new ServerDisplayNameHistory
                {
                    UserId = user,
                    GuildId = GuildId,
                    DisplayName = DisplayName.FromDiscord($"nick{i}"),
                    Timestamp = at
                });
                seed.UsernameHistory.Add(new UsernameHistory
                {
                    UserId = user, Username = Username.Create($"name{i}"), Timestamp = at
                });
            }

            await seed.SaveChangesAsync(Token);
        }

        await this._bot.RunEffectTickAsync<LogRetention>();

        await using var dbContext = database.CreateDbContext();
        (await dbContext.Avatars.Where(a => a.UserId == user).OrderBy(a => a.Timestamp).Select(a => a.FileName)
                .ToListAsync(Token))
            .Select(name => name.Value).Take(2).ShouldBe(["https://cdn/4.png", "https://cdn/5.png"]);
        (await dbContext.Avatars.Where(a => a.UserId == user).CountAsync(Token)).ShouldBe(3);
        (await dbContext.ServerDisplayNameHistory.Where(n => n.UserId == user).CountAsync(Token)).ShouldBe(3);
        (await dbContext.UsernameHistory.Where(n => n.UserId == user).OrderBy(n => n.Timestamp).Select(n => n.Username)
                .ToListAsync(Token))
            .Select(name => name.Value).Take(2).ShouldBe(["name4", "name5"]);
        (await dbContext.Avatars.Where(a => a.UserId == new UserId(Guild.Moderator.Id)).CountAsync(Token))
            .ShouldBe(1, "other members' history is untouched");
    }

    private Message Message(ulong id, int ageInDays) => new()
    {
        Id = new MessageId(id),
        UserId = new UserId(Guild.User1.Id),
        GuildId = GuildId,
        ChannelId = new ChannelId(Guild.General.Id),
        CreatedTimestamp = DateTimeOffset.UtcNow.AddDays(-ageInDays)
    };
}
