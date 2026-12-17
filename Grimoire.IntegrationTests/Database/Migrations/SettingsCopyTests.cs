// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Lock;
using Grimoire.Functional.Effects;
using Grimoire.IntegrationTests.Database.Dapper;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using LanguageExt;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Grimoire.IntegrationTests.Database.Migrations;

/// <summary>
///     Settings <c>Initial</c> copies main's legacy settings into the documents and
///     state rows. Each test seeds main's tables on a database migrated to the step before <c>Initial</c>, runs the
///     rest of the chain as the first deploy will, and reads the result back through the settings module, so it pins
///     what the bot sees, not only the rows.
/// </summary>
[Collection(TestCollections.Database)]
public sealed class SettingsCopyTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const long Configured = 1;
    private const long Untouched = 2;
    private const long Moderator = 9;
    private const long MuteRole = 17;

    /// <summary>Above 2^53, where a double would round it: copied exactly.</summary>
    private const long LargeChannel = 1_234_567_890_123_456_789;

    private static readonly DateTimeOffset _sinOn = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly string _name = $"copy_{Guid.NewGuid():N}";

    private string ConnectionString
        => new NpgsqlConnectionStringBuilder(database.ConnectionString) { Database = this._name }.ToString();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await ExecuteAsync(database.ConnectionString, $"CREATE DATABASE {this._name}");
        await using var chain = MigrationChain.Context(ConnectionString);
        var migrations = chain.Database.GetMigrations().ToList();
        var initial = migrations.FindIndex(name => name.EndsWith("_Initial", StringComparison.Ordinal));
        await chain.GetService<IMigrator>().MigrateAsync(migrations[initial - 1], Token);
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await ExecuteAsync(database.ConnectionString, $"DROP DATABASE IF EXISTS {this._name} WITH (FORCE)");
    }

    [Fact]
    public async Task EveryLegacySetting_IsReadTheSameWayAfterTheCopy()
    {
        await SeedSettingsAsync();
        await FinishTheChainAsync();
        var settings = SettingsModuleFactory.Create(ConnectionString);
        var guild = new GuildId(Configured);

        var modules = await settings.GetAllModuleState(guild, Token).ShouldSucceed();
        modules.ShouldBe(new ModuleStates { Leveling = true, Moderation = true, AntiSpam = true });

        (await settings.GetLogChannelSetting(GuildLogType.Moderation, guild, Token)).ShouldSucceed()
            .ShouldBe(Prelude.Some(new ChannelId(10)));
        (await settings.GetUserCommandChannel(guild, Token)).ShouldSucceed().ShouldBe(Prelude.Some(new ChannelId(11)));

        var leveling = await settings.GetLevelingSettings(guild, Token).ShouldSucceed();
        leveling.XpTimeoutPeriod.Value.ShouldBe(TimeSpan.FromMinutes(10));
        leveling.Base.Value.ShouldBe(20);
        leveling.Modifier.Value.ShouldBe(60);
        leveling.Amount.Value.ShouldBe(7);

        long[] channels = [12, 13, 14, 15, 16, 18, 19, 20, 21, 22];
        GuildLogType[] types =
        [
            GuildLogType.Leveling, GuildLogType.MessageDeleted, GuildLogType.BulkMessageDeleted,
            GuildLogType.MessageEdited, GuildLogType.PublicModeration, GuildLogType.UserJoined, GuildLogType.UserLeft,
            GuildLogType.UsernameUpdated, GuildLogType.NicknameUpdated, GuildLogType.AvatarUpdated
        ];
        foreach (var (type, channel) in types.Zip(channels))
            (await settings.GetLogChannelSetting(type, guild, Token)).ShouldSucceed()
                .ShouldBe(Prelude.Some(new ChannelId((ulong)channel)), type.ToString());

        (await settings.GetAutoPardonDuration(guild, Token)).ShouldSucceed().ShouldBe(TimeSpan.FromDays(30));
        (await settings.GetConfiguredMuteRole(guild, Token)).ShouldSucceed()
            .ShouldBe(Prelude.Some(new RoleId(MuteRole)));
    }

    [Fact]
    public async Task AGuildWithOnlyDefaults_GetsNoDocuments_AndReadsAsDefaults()
    {
        await SeedSettingsAsync();
        await FinishTheChainAsync();
        var settings = SettingsModuleFactory.Create(ConnectionString);
        var guild = new GuildId(Untouched);

        await using (var dbContext = SettingsContext())
            (await dbContext.GuildSettings.AnyAsync(row => row.GuildId == guild, Token)).ShouldBeFalse();

        (await settings.GetAllModuleState(guild, Token)).ShouldSucceed().ShouldBe(ModuleStates.Empty);
        (await settings.GetLevelingSettings(guild, Token)).ShouldSucceed().ShouldBe(LevelingConfig.Empty.Resolve());
        (await settings.GetAutoPardonDuration(guild, Token)).ShouldSucceed()
            .ShouldBe(SettingsModule.DefaultAutoPardonDuration);
        (await settings.GetLogChannelSetting(GuildLogType.UserJoined, guild, Token)).ShouldSucceed()
            .ShouldBe(Option<ChannelId>.None);
    }

    [Fact]
    public async Task OnlyTheChosenValues_AreStored_AsVersionOne()
    {
        await SeedSettingsAsync();
        await FinishTheChainAsync();
        await using var dbContext = SettingsContext();

        var leveling = await dbContext.GuildSettings.SingleOrDefaultAsync(row =>
            row.GuildId == new GuildId(Configured) && row.Document == SettingsDocument.Leveling && row.Version == 1,
            Token);
        leveling.ShouldNotBeNull();
        leveling.SetBy.ShouldBe(new ModeratorId(0));
        SettingsJson.Parse<LevelingConfig>(leveling.Value).ShouldBe(new LevelingConfig
        {
            XpTimeout = XpTimeoutPeriod.FromDatabase(600),
            LevelScalingBase = LevelScalingBase.FromDatabase(20),
            LevelScalingModifier = LevelScalingModifier.FromDatabase(60),
            XpGainAmount = XpGainAmount.FromDatabase(7),
            LogChannel = new ChannelId(12)
        });
        var general = await SettingsRows.LatestDocument(dbContext, new GuildId(3), SettingsDocument.General, Token);
        general.ShouldNotBeNull().Value.ShouldContain($"\"{LargeChannel}\"");
        SettingsJson.Parse<GeneralConfig>(general.Value).ModerationLogChannel
            .ShouldBe(new ChannelId(LargeChannel));
    }

    /// <summary>
    ///     A guild with a level log gets a new Leveling version whose reward log is the same channel; the copied
    ///     version is kept.
    /// </summary>
    [Fact]
    public async Task TheRewardLog_StartsAsTheLevelLog_InANewVersion()
    {
        await SeedSettingsAsync();
        await FinishTheChainAsync();
        await using var dbContext = SettingsContext();

        var latest = await SettingsRows.LatestDocument(dbContext, new GuildId(Configured), SettingsDocument.Leveling,
            Token);

        latest.ShouldNotBeNull().Version.ShouldBe(2);
        latest.SetBy.ShouldBe(new ModeratorId(0));
        var config = SettingsJson.Parse<LevelingConfig>(latest.Value);
        (config.LogChannel, config.RewardLogChannel).ShouldBe((new ChannelId(12), new ChannelId(12)));
        config.XpGainAmount.ShouldBe(XpGainAmount.FromDatabase(7));
    }

    /// <summary>
    ///     Every legacy mute is Active, in force or overdue, with its sin's moderator and time. The outbox's retry
    ///     columns start empty.
    /// </summary>
    [Fact]
    public async Task EveryLegacyMute_IsActive_WithItsSinsModeratorAndTime_AndTheMuteRole()
    {
        await SeedSettingsAsync();
        await SeedAsync($"""
                         INSERT INTO public."Sins" ("Id", "UserId", "ModeratorId", "GuildId", "SinOn", "SinType")
                         OVERRIDING SYSTEM VALUE VALUES
                             (1, 100, {Moderator}, {Configured}, '{_sinOn:O}', 1),
                             (2, 101, {Moderator}, {Configured}, '{_sinOn:O}', 1);
                         INSERT INTO public."Mutes" ("SinId", "UserId", "GuildId", "EndTime") VALUES
                             (1, 100, {Configured}, now() + interval '1 hour'),
                             (2, 101, {Configured}, now() - interval '1 day'),
                             (99, 103, {Untouched}, now() + interval '1 hour');
                         """);
        await FinishTheChainAsync();
        var settings = SettingsModuleFactory.Create(ConnectionString);

        var copied = await settings.GetAllMutes(new GuildId(Configured), Token).ToListAsync(Token);
        var inForce = copied.Single(mute => mute.UserId == new UserId(100));
        inForce.State.ShouldBe(new ItemState.Active(_sinOn));
        inForce.SetBy.ShouldBe(new ModerationActor.Moderator(new ModeratorId(Moderator)));
        inForce.SetAt.ShouldBe(_sinOn);
        inForce.MuteRoleId.ShouldBe(new RoleId(MuteRole));
        inForce.Retry.ShouldBe(OutboxRetry.None);

        var overdue = copied.Single(mute => mute.UserId == new UserId(101));
        overdue.State.ShouldBeOfType<ItemState.Active>();
        overdue.EndTime.ShouldBeLessThan(DateTimeOffset.UtcNow);

        var orphan =
            (await settings.GetAllMutes(new GuildId(Untouched), Token).ToListAsync(Token)).ShouldHaveSingleItem();
        orphan.SetBy.ShouldBe(new ModerationActor.Moderator(new ModeratorId(0)));
        orphan.SetAt.ShouldBe(DateTimeOffset.MinValue);
        orphan.MuteRoleId.ShouldBeNull();
    }

    [Fact]
    public async Task ALegacyLock_IsActive_WithItsPermissions()
    {
        await SeedSettingsAsync();
        await SeedAsync($"""
                         INSERT INTO public."Locks" ("ChannelId", "GuildId", "ModeratorId", "Reason", "EndTime",
                                                     "PreviouslyAllowed", "PreviouslyDenied") VALUES
                             (30, {Configured}, NULL, '', now() + interval '1 hour', 2048, 64);
                         """);
        await FinishTheChainAsync();
        await using var env = new DatabaseTestEnv(ConnectionString);

        var channelLock = (await env.Run(Db<DatabaseRuntime>.QueryOptional<LockSql.ChannelLockRecord>(
                LockSql.ChannelInForce(new GuildId(Configured), new ChannelId(30))), Token))
            .ShouldSucceed().ShouldBeSome().ToLock();
        channelLock.InForce.ShouldBeTrue();
        channelLock.Retry.ShouldBe(OutboxRetry.None);
        channelLock.Reason.ShouldBeNull();
        channelLock.ModeratorId.ShouldBe(new ModeratorId(0));
        channelLock.PreviouslyAllowed.Permissions.ShouldBe(2048);
        channelLock.PreviouslyDenied.Permissions.ShouldBe(64);
    }

    /// <summary>
    ///     Main's collection tables become one version-1 document per guild and collection, keeping only what is in
    ///     force. A reward at level 0 becomes level 1, an override that meant "inherit"
    ///     is left out, and a guild with nothing in a collection gets no document.
    /// </summary>
    [Fact]
    public async Task EveryLegacyCollection_BecomesADocument_ReadTheSameWay()
    {
        await SeedSettingsAsync();
        await SeedAsync($"""
                         INSERT INTO public."Rewards" ("RoleId", "GuildId", "RewardLevel", "RewardMessage") VALUES
                             (40, {Configured}, 5, 'Well done'), (41, {Configured}, 0, NULL), ({LargeChannel}, 3, 10, NULL);
                         INSERT INTO public."IgnoredChannels" ("ChannelId", "GuildId") VALUES (50, {Configured}), (9, {Configured});
                         INSERT INTO public."IgnoredMembers" ("UserId", "GuildId") VALUES (51, {Configured});
                         INSERT INTO public."IgnoredRoles" ("RoleId", "GuildId") VALUES (52, {Configured});
                         INSERT INTO public."MessagesLogChannelOverrides" ("ChannelId", "GuildId", "ChannelOption") VALUES
                             (60, {Configured}, 0), (61, {Configured}, 1), (62, {Configured}, 2);
                         INSERT INTO public."SpamFilterOverrides" ("ChannelId", "GuildId", "ChannelOption") VALUES
                             (70, {Configured}, 0), (71, {Configured}, 1), (72, {Configured}, 2), (73, 3, 2);
                         """);
        await FinishTheChainAsync();
        var settings = SettingsModuleFactory.Create(ConnectionString);
        var guild = new GuildId(Configured);

        (await settings.GetLevelingRewardsAsync(guild, Token)).ShouldSucceed().ShouldBe([
            new RewardEntry(new RoleId(40), Level.FromDatabase(5), RewardMessage.FromDatabase("Well done")),
            new RewardEntry(new RoleId(41), Level.FromDatabase(1), null)
        ], true);
        (await settings.GetLevelingRewardsAsync(new GuildId(3), Token)).ShouldSucceed()
            .ShouldBe([new RewardEntry(new RoleId(LargeChannel), Level.FromDatabase(10), null)]);

        (await settings.GetAllIgnoredItems(guild, Token)).ShouldSucceed().ShouldBe([
            new XpTarget.Channel(new ChannelId(9)), new XpTarget.Channel(new ChannelId(50)),
            new XpTarget.Member(new UserId(51)), new XpTarget.Role(new RoleId(52))
        ], true);

        (await settings.GetAllOverriddenChannels(guild, Token)).ShouldSucceed().ShouldBe(
            Prelude.toMap([
                (new ChannelId(60), MessageLogOverrideOption.AlwaysLog),
                (new ChannelId(61), MessageLogOverrideOption.NeverLog)
            ]));
        (await settings.GetAllSpamFilterOverrideAsync(guild, Token)).ShouldSucceed().ShouldBe(
            Prelude.toMap([
                (new ChannelId(70), SpamFilterOverrideOption.AlwaysFilter),
                (new ChannelId(71), SpamFilterOverrideOption.NeverFilter)
            ]));

        await using var dbContext = SettingsContext();
        (await SettingsRows.LatestDocument(dbContext, new GuildId(3), SettingsDocument.SpamFilterOverrides, Token))
            .ShouldBeNull();
        (await dbContext.GuildSettings.AnyAsync(row => row.GuildId == new GuildId(Untouched), Token)).ShouldBeFalse();
    }

    /// <summary>
    ///     A copied document is exactly what C# writes for the same content, so an unchanged write after the deploy is
    ///     seen as unchanged, and the equivalence check's EXCEPT is exact.
    /// </summary>
    [Fact]
    public async Task ACopiedCollection_IsWhatTheBotWouldWrite()
    {
        await SeedSettingsAsync();
        await SeedAsync($"""
                         INSERT INTO public."Rewards" ("RoleId", "GuildId", "RewardLevel", "RewardMessage") VALUES
                             (40, {Configured}, 5, 'Well done'), (41, {Configured}, 3, NULL);
                         INSERT INTO public."IgnoredChannels" ("ChannelId", "GuildId") VALUES (50, {Configured}), (9, {Configured});
                         INSERT INTO public."IgnoredRoles" ("RoleId", "GuildId") VALUES (52, {Configured});
                         """);
        await FinishTheChainAsync();
        await using var dbContext = SettingsContext();

        var rewards = await SettingsRows.LatestDocument(dbContext, new GuildId(Configured), SettingsDocument.Rewards,
            Token);
        rewards.ShouldNotBeNull().Version.ShouldBe(1);
        rewards.SetBy.ShouldBe(new ModeratorId(0));
        SettingsJson.Parse<LevelRewards>(rewards.Value).ShouldBe(LevelRewards.Empty
            .Set(new RewardEntry(new RoleId(41), Level.FromDatabase(3), null)).Document
            .Set(new RewardEntry(new RoleId(40), Level.FromDatabase(5), RewardMessage.FromDatabase("Well done"))).Document);
        var exclusions = await SettingsRows.LatestDocument(dbContext, new GuildId(Configured),
            SettingsDocument.XpExclusions, Token);
        var written = XpExclusions.Empty.Add([
            new XpTarget.Role(new RoleId(52)), new XpTarget.Channel(new ChannelId(50)),
            new XpTarget.Channel(new ChannelId(9))
        ]).Document;
        SettingsJson.Parse<XpExclusions>(exclusions.ShouldNotBeNull().Value).ShouldBe(written);

        var normalised = await dbContext.Database
            .SqlQuery<string>($"SELECT CAST(CAST({SettingsJson.Serialize(written)} AS jsonb) AS text) AS \"Value\"")
            .SingleAsync(Token);
        exclusions.Value.ShouldBe(normalised);
    }

    /// <summary>
    ///     Guild 1 changed everything, guild 2 nothing, guild 3 only its moderation log, to a channel id above 2^53.
    ///     Each settings table gets a row per guild, as main created them.
    /// </summary>
    private Task SeedSettingsAsync()
        => SeedAsync($"""
                      INSERT INTO public."Guilds" ("Id", "ModChannelLog", "UserCommandChannelId") VALUES
                          ({Configured}, 10, 11), ({Untouched}, NULL, NULL), (3, {LargeChannel}, NULL);
                      INSERT INTO public."GuildLevelSettings"
                          ("GuildId", "ModuleEnabled", "TextTime", "Base", "Modifier", "Amount", "LevelChannelLogId") VALUES
                          ({Configured}, true, interval '10 minutes', 20, 60, 7, 12),
                          ({Untouched}, false, interval '3 minutes', 15, 50, 5, NULL),
                          (3, false, interval '3 minutes', 15, 50, 5, NULL);
                      INSERT INTO public."GuildMessageLogSettings"
                          ("GuildId", "ModuleEnabled", "DeleteChannelLogId", "BulkDeleteChannelLogId", "EditChannelLogId") VALUES
                          ({Configured}, false, 13, 14, 15), ({Untouched}, false, NULL, NULL, NULL), (3, false, NULL, NULL, NULL);
                      INSERT INTO public."GuildModerationSettings"
                          ("GuildId", "ModuleEnabled", "AntiSpamEnabled", "PublicBanLog", "AutoPardonAfter", "MuteRole") VALUES
                          ({Configured}, true, true, 16, interval '30 days', {MuteRole}),
                          ({Untouched}, false, false, NULL, interval '10950 days', NULL),
                          (3, false, false, NULL, interval '10950 days', NULL);
                      INSERT INTO public."GuildUserLogSettings"
                          ("GuildId", "ModuleEnabled", "JoinChannelLogId", "LeaveChannelLogId", "UsernameChannelLogId",
                           "NicknameChannelLogId", "AvatarChannelLogId") VALUES
                          ({Configured}, false, 18, 19, 20, 21, 22),
                          ({Untouched}, false, NULL, NULL, NULL, NULL, NULL),
                          (3, false, NULL, NULL, NULL, NULL, NULL);
                      INSERT INTO public."GuildCommandsSettings" ("GuildId", "ModuleEnabled") VALUES
                          ({Configured}, false), ({Untouched}, false), (3, false);
                      """);

    /// <summary>Seeds main's tables with their foreign keys off, so a test seeds only the rows it is about.</summary>
    private Task SeedAsync(string sql)
        => ExecuteAsync(ConnectionString, $"SET session_replication_role = replica;\n{sql}");

    private async Task FinishTheChainAsync()
    {
        await using var chain = MigrationChain.Context(ConnectionString);
        await chain.Database.MigrateAsync(Token);
    }

    private SettingsDbContext SettingsContext()
        => new(new DbContextOptionsBuilder<SettingsDbContext>().UseNpgsql(ConnectionString).Options);

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
