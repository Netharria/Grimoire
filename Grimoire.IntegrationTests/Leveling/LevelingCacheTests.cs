// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Leveling;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Option = Grimoire.Features.Leveling.Settings.LevelSettingsOptions;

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
    private GuildId GuildId => new(this.Guild.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        await this.StartAsync();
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
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "warm the cache");
        (await this.WaitForEarnedAsync(this.Guild.User1, 1)).ShouldHaveSingleItem().Xp.ShouldBe(5);

        var leveling = await SettingsRows.LatestParsed<LevelingConfig>(database.Rows, this.GuildId);
        await SettingsRows.AddNextVersion(
            database.Rows,
            this.GuildId,
            leveling with
            {
                XpGainAmount = XpGainAmount.FromDatabase(40),
            }
        );

        this._bot.SendMessage(this.Guild.Moderator, this.Guild.General, "still cached");
        (await this.WaitForEarnedAsync(this.Guild.Moderator, 1))
            .ShouldHaveSingleItem()
            .Xp.ShouldBe(5);

        await this.StartAsync();
        this._bot.SendMessage(this.Guild.Admin, this.Guild.General, "after the restart");
        (await this.WaitForEarnedAsync(this.Guild.Admin, 1)).ShouldHaveSingleItem().Xp.ShouldBe(40);
    }

    /// <summary>A value set through <c>/LevelSettings Set</c> applies to the very next message.</summary>
    [Fact]
    public async Task ASettingSetByCommand_AppliesToTheNextMessage()
    {
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "warm the cache");
        await this.WaitForEarnedAsync(this.Guild.User1, 1);

        await this._bot.RunSlashCommandAndWaitAsync(
            "level_settings",
            this.Guild.Admin,
            SlashOption.Subcommand(
                "set",
                SlashOption.Enum("setting", Option.Amount),
                SlashOption.Integer("value", 33)
            )
        );
        this._bot.SendMessage(this.Guild.Moderator, this.Guild.General, "straight after");

        (await this.WaitForEarnedAsync(this.Guild.Moderator, 1))
            .ShouldHaveSingleItem()
            .Xp.ShouldBe(33);
    }

    /// <summary>A reward and an ignore added by command both apply to the next XP gain.</summary>
    [Fact]
    public async Task ARewardAndAnIgnoreAddedByCommand_BothApplyAtOnce()
    {
        this._bot.SendMessage(this.Guild.Moderator, this.Guild.General, "warm the cache");
        await this.WaitForEarnedAsync(this.Guild.Moderator, 1);

        await this._bot.RunSlashCommandAndWaitAsync(
            "rewards",
            this.Guild.Admin,
            SlashOption.Subcommand(
                "add",
                SlashOption.Role("role", this.Guild.KickerRoleId),
                SlashOption.Integer("level", 1)
            )
        );
        await this._bot.IgnoreForXpAsync(this.Guild.Admin, [this.Guild.User1]);
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "ignored now");
        this._bot.SendMessage(this.Guild.Admin, this.Guild.General, "rewarded now");

        await GrimoireTestBot.EventuallyAsync(
            () => Task.FromResult(this.Guild.GetMember(this.Guild.Admin).RoleIds),
            roles => roles.Contains(this.Guild.KickerRoleId)
        );
        this.Guild.GetMember(this.Guild.Admin).RoleIds.ShouldContain(this.Guild.KickerRoleId);
        (
            await this._bot.AfterSettlingAsync(() => this.EarnedAsync(this.Guild.User1))
        ).ShouldBeEmpty();
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldNotContain(this.Guild.KickerRoleId);
    }

    /// <summary>
    ///     After the module is turned off and on again, members earn again, and a timeout from before still
    ///     applies.
    /// </summary>
    [Fact]
    public async Task TurningTheModuleOffAndOn_KeepsTheTimeout_AndOthersEarnAgain()
    {
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "before");
        await this.WaitForEarnedAsync(this.Guild.User1, 1);

        await this._bot.SetModuleAsync(Module.Leveling, false);
        await this._bot.SetModuleAsync(Module.Leveling, true);
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "still in the timeout");
        this._bot.SendMessage(this.Guild.Moderator, this.Guild.General, "earns again");

        (await this.WaitForEarnedAsync(this.Guild.Moderator, 1)).ShouldHaveSingleItem();
        (
            await this._bot.AfterSettlingAsync(() => this.EarnedAsync(this.Guild.User1))
        ).Count.ShouldBe(1);
    }

    private Task<List<LevelingRows.StoredXp>> WaitForEarnedAsync(FakeUser user, int count) =>
        GrimoireTestBot.EventuallyAsync(
            () => this.EarnedAsync(user),
            earned => earned.Count >= count
        );

    private async Task<List<LevelingRows.StoredXp>> EarnedAsync(FakeUser user) =>
        [
            .. await database.Rows.EntriesAsync(
                this.GuildId,
                new UserId(user.Id),
                XpSql.Types.Earned
            ),
        ];
}
