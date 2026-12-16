// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Option = Grimoire.Features.Leveling.Settings.LevelSettingsCommandGroup.LevelSettingsOptions;

namespace Grimoire.IntegrationTests.Leveling;

/// <summary>
///     The leveling cross-checks: what the settings cache keeps, and
///     what a command or a module toggle changes straight away. Each test warms the cache with a first message.
/// </summary>
[Collection(TestCollections.Leveling)]
public sealed class LevelingCacheTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(Guild.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        await StartAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    private async Task StartAsync()
    {
        if (this._bot is not null)
            await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Leveling, true);
    }

    /// <summary>
    ///     A setting written straight to the database, bypassing the bot, isn't seen until the bot restarts: the cached
    ///     settings are only replaced by the bot's own saves.
    /// </summary>
    [Fact]
    public async Task ASettingChangedInTheDatabase_IsOnlySeenAfterARestart()
    {
        this._bot.SendMessage(Guild.User1, Guild.General, "warm the cache");
        (await WaitForEarnedAsync(Guild.User1, 1)).ShouldHaveSingleItem().Xp.Value.ShouldBe(5);

        await using (var settings = database.CreateSettingsDbContext())
        {
            var leveling = await SettingsRows.LatestParsed<LevelingConfig>(settings, GuildId, Token);
            await SettingsRows.AddNextVersion(settings, GuildId,
                leveling with { XpGainAmount = XpGainAmount.FromDatabase(40) }, Token);
        }

        this._bot.SendMessage(Guild.Moderator, Guild.General, "still cached");
        (await WaitForEarnedAsync(Guild.Moderator, 1)).ShouldHaveSingleItem().Xp.Value.ShouldBe(5);

        await StartAsync();
        this._bot.SendMessage(Guild.Admin, Guild.General, "after the restart");
        (await WaitForEarnedAsync(Guild.Admin, 1)).ShouldHaveSingleItem().Xp.Value.ShouldBe(40);
    }

    /// <summary>A value set through <c>/LevelSettings Set</c> applies to the very next message.</summary>
    [Fact]
    public async Task ASettingSetByCommand_AppliesToTheNextMessage()
    {
        this._bot.SendMessage(Guild.User1, Guild.General, "warm the cache");
        await WaitForEarnedAsync(Guild.User1, 1);

        await this._bot.RunSlashCommandAndWaitAsync("level_settings", Guild.Admin,
            SlashOption.Subcommand("set", SlashOption.Enum("setting", Option.TextTime),
                SlashOption.Integer("value", 20)));
        this._bot.SendMessage(Guild.Moderator, Guild.General, "straight after");

        (await WaitForEarnedAsync(Guild.Moderator, 1)).ShouldHaveSingleItem().TimeOut
            .ShouldBe(DateTimeOffset.UtcNow.AddMinutes(20), TimeSpan.FromSeconds(30));
    }

    /// <summary>A reward and an ignore added by command both apply to the next XP gain.</summary>
    [Fact]
    public async Task ARewardAndAnIgnoreAddedByCommand_BothApplyAtOnce()
    {
        this._bot.SendMessage(Guild.Moderator, Guild.General, "warm the cache");
        await WaitForEarnedAsync(Guild.Moderator, 1);

        await this._bot.RunSlashCommandAndWaitAsync("rewards", Guild.Admin,
            SlashOption.Subcommand("add", SlashOption.Role("role", Guild.KickerRoleId),
                SlashOption.Integer("level", 1)));
        await this._bot.RunSlashCommandAndWaitAsync("ignore", Guild.Admin,
            SlashOption.Subcommand("add", SlashOption.MentionableUser("items_0", Guild.User1)));
        this._bot.SendMessage(Guild.User1, Guild.General, "ignored now");
        this._bot.SendMessage(Guild.Admin, Guild.General, "rewarded now");

        await GrimoireTestBot.EventuallyAsync(() => Task.FromResult(Guild.GetMember(Guild.Admin).RoleIds),
            roles => roles.Contains(Guild.KickerRoleId));
        Guild.GetMember(Guild.Admin).RoleIds.ShouldContain(Guild.KickerRoleId);
        (await this._bot.AfterSettlingAsync(() => EarnedAsync(Guild.User1))).ShouldBeEmpty();
        Guild.GetMember(Guild.User1).RoleIds.ShouldNotContain(Guild.KickerRoleId);
    }

    /// <summary>
    ///     After the module is turned off and on again, members earn again, and a timeout from before still
    ///     applies.
    /// </summary>
    [Fact]
    public async Task TurningTheModuleOffAndOn_KeepsTheTimeout_AndOthersEarnAgain()
    {
        this._bot.SendMessage(Guild.User1, Guild.General, "before");
        await WaitForEarnedAsync(Guild.User1, 1);

        await this._bot.SetModuleAsync(Module.Leveling, false);
        await this._bot.SetModuleAsync(Module.Leveling, true);
        this._bot.SendMessage(Guild.User1, Guild.General, "still in the timeout");
        this._bot.SendMessage(Guild.Moderator, Guild.General, "earns again");

        (await WaitForEarnedAsync(Guild.Moderator, 1)).ShouldHaveSingleItem();
        (await this._bot.AfterSettlingAsync(() => EarnedAsync(Guild.User1))).Count.ShouldBe(1);
    }

    private Task<List<EarnedXp>> WaitForEarnedAsync(FakeUser user, int count)
        => GrimoireTestBot.EventuallyAsync(() => EarnedAsync(user), earned => earned.Count >= count);

    private async Task<List<EarnedXp>> EarnedAsync(FakeUser user)
    {
        await using var dbContext = database.CreateDbContext();
        return await dbContext.XpHistory.OfType<EarnedXp>()
            .Where(xp => xp.UserId == new UserId(user.Id) && xp.GuildId == GuildId).ToListAsync(Token);
    }
}
