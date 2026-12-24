// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using Grimoire.IntegrationTests.Moderation;
using LanguageExt;
using Npgsql;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Database.Dapper;

/// <summary>
///     The lock statements, as production builds them, against Postgres: the record with its carried overwrite, the
///     due queries, each transition from each state, and the check constraints the retry columns add.
/// </summary>
[Collection(TestCollections.Database)]
public sealed class LockSqlTests(GrimoireCoreFactory factory) : IAsyncLifetime
{
    private const string CheckViolation = "23514";

    private static readonly GuildId _guild = new(1UL);
    private static readonly GuildId _otherGuild = new(2UL);
    private static readonly ChannelId _channel = new(200UL);
    private static readonly ModeratorId _moderator = new(999UL);
    private static readonly DateTimeOffset _at = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private static readonly ModerationDuration _tenMinutes = ModerationDuration
        .From(DurationType.Minutes, 10)
        .ShouldSucceed();

    private DatabaseTestEnv _env = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await factory.ResetDatabase();
        this._env = new DatabaseTestEnv(factory.ConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        await this._env.DisposeAsync();
        await factory.ResetDatabase();
    }

    private static LockOrder Order(
        DateTimeOffset? at = null,
        ModeratorId? by = null,
        GuildId? guild = null,
        ChannelId? channel = null,
        string? reason = null
    ) =>
        new(
            guild ?? _guild,
            channel ?? _channel,
            by ?? _moderator,
            at ?? _at,
            _tenMinutes,
            Optional(reason).Map(ModerationReason.FromDatabase)
        );

    private Task<Fin<ChannelLock>> RecordChannel(
        LockOrder? order = null,
        long allowed = 0,
        long denied = 0
    ) =>
        this._env.Run(
            Db<DatabaseRuntime>.Transaction(
                LockSql.RecordChannel(
                    new NewChannelLock(
                        order ?? Order(),
                        new PreviouslyAllowedPermissions(allowed),
                        new PreviouslyDeniedPermissions(denied)
                    )
                )
            ),
            Token
        );

    private Task<Fin<ThreadLock>> RecordThread(LockOrder? order = null) =>
        this._env.Run(
            Db<DatabaseRuntime>.Transaction(
                LockSql.RecordThread(new NewThreadLock(order ?? Order()))
            ),
            Token
        );

    private async Task<int> Execute(Sql sql) =>
        (await this._env.Run(Db<DatabaseRuntime>.Execute(sql), Token)).ShouldSucceed();

    private async Task<Seq<LockSql.DueRecord>> Due(
        DateTimeOffset now,
        int limit = 50,
        params GuildId[] guilds
    ) =>
        (
            await this._env.Run(
                Db<DatabaseRuntime>.Query<LockSql.DueRecord>(
                    LockSql.Due(now, guilds.Length == 0 ? [_guild] : toSeq(guilds), limit)
                ),
                Token
            )
        ).ShouldSucceed();

    private async Task<Seq<ChannelLock>> ChannelDue(
        DateTimeOffset now,
        int limit = 50,
        params GuildId[] guilds
    ) => (await this.Due(now, limit, guilds)).Choose(row => row.ChannelLock);

    private async Task<Seq<ThreadLock>> ThreadDue(DateTimeOffset now) =>
        (await this.Due(now)).Choose(row => row.ThreadLock);

    private Task<Seq<ChannelLock>> AllChannelLocks() => this._env.AllChannelLocks();

    private Task<Seq<ThreadLock>> AllThreadLocks() => this._env.AllThreadLocks();

    private async Task<Option<ChannelLock>> ChannelInForce() =>
        (
            await this._env.Run(
                Db<DatabaseRuntime>.QueryOptional<LockSql.ChannelLockRecord>(
                    LockSql.ChannelInForce(_guild, _channel)
                ),
                Token
            )
        )
            .ShouldSucceed()
            .Map(row => row.ToLock());

    private async Task ExecuteRaw(string sql)
    {
        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Token);
    }

    [Fact]
    public async Task RecordChannel_InsertsAPendingLock_LeasedForThirtySeconds_WithTheCapturedBits()
    {
        var recorded = await this.RecordChannel(Order(reason: "raid"), 2048, 64).ShouldSucceed();

        var stored = (await this.AllChannelLocks()).ShouldHaveSingleItem();
        stored.ShouldBe(recorded);
        (stored.State, stored.SetAt, stored.EndTime, stored.Reason).ShouldBe(
            (
                new ItemState.Pending(),
                _at,
                _at.AddMinutes(10),
                ModerationReason.FromDatabase("raid")
            )
        );
        (stored.PreviouslyAllowed.Permissions, stored.PreviouslyDenied.Permissions).ShouldBe(
            (2048L, 64L)
        );
        stored.Retry.ShouldBe(new OutboxRetry(0, Some(_at.AddSeconds(30)), None));
    }

    /// <summary>The new lock replaces the one in force and keeps its bits from before the first lock.</summary>
    [Fact]
    public async Task RecordChannel_OfALockedChannel_RemovesTheOldLock_AndCarriesItsBits()
    {
        await this.RecordChannel(allowed: 2048, denied: 64).ShouldSucceed();
        var second = await this.RecordChannel(Order(_at.AddMinutes(1), new ModeratorId(998)), 1, 1)
            .ShouldSucceed();

        var all = await this.AllChannelLocks();
        all[0]
            .State.ShouldBe(
                new ItemState.Removed(
                    _at.AddMinutes(1),
                    new ModeratorId(998),
                    Option<ModerationReason>.None
                )
            );
        all[1].ShouldBe(second);
        (all[1].PreviouslyAllowed.Permissions, all[1].PreviouslyDenied.Permissions).ShouldBe(
            (2048L, 64L)
        );
    }

    [Fact]
    public async Task RecordChannel_AfterAnUnlock_CapturesAfresh()
    {
        await this.RecordChannel(allowed: 2048).ShouldSucceed();
        await this.Execute(
            LockSql.RemoveChannel(_guild, _channel, _moderator, None, _at.AddMinutes(1))
        );

        var second = await this.RecordChannel(Order(_at.AddMinutes(2)), 4).ShouldSucceed();

        second.PreviouslyAllowed.Permissions.ShouldBe(4L);
    }

    [Fact]
    public async Task RecordThread_InsertsAnActiveLock_AndReplacesTheOneInForce()
    {
        await this.RecordThread().ShouldSucceed();
        var second = await this.RecordThread(Order(_at.AddMinutes(1))).ShouldSucceed();

        var all = await this.AllThreadLocks();
        all[0]
            .State.ShouldBe(
                new ItemState.Removed(_at.AddMinutes(1), _moderator, Option<ModerationReason>.None)
            );
        all[1].ShouldBe(second);
        second.State.ShouldBe(new ItemState.Active(_at.AddMinutes(1)));
    }

    /// <summary>A set time with ticks below the microsecond is held as stored, so the key matches.</summary>
    [Fact]
    public async Task ASetTimeWithTicks_IsStoredAsHeld()
    {
        var recorded = await this.RecordChannel(Order(_at.AddTicks(7))).ShouldSucceed();

        (await this.AllChannelLocks()).ShouldHaveSingleItem().SetAt.ShouldBe(recorded.SetAt);
        (await this.Execute(LockSql.ActivateChannel(recorded, _at))).ShouldBe(1);
    }

    [Fact]
    public async Task ChannelDue_TakesAPendingLock_OnlyAfterItsLease()
    {
        await this.RecordChannel().ShouldSucceed();

        (await this.ChannelDue(_at.AddSeconds(29))).ShouldBeEmpty();
        (await this.ChannelDue(_at.AddSeconds(30))).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ChannelDue_TakesAnActiveLock_OnlyAtItsEnd()
    {
        var recorded = await this.RecordChannel().ShouldSucceed();
        await this.Execute(LockSql.ActivateChannel(recorded, _at));

        (await this.ChannelDue(_at.AddMinutes(9))).ShouldBeEmpty();
        (await this.ChannelDue(_at.AddMinutes(10))).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ChannelDue_SkipsARetryBeforeItsTime_AnEndedLock_AndOtherGuilds()
    {
        var recorded = await this.RecordChannel().ShouldSucceed();
        await this.Execute(LockSql.FailedChannel(recorded, _at.AddMinutes(5), ItemFailure.Refused));
        await this.RecordChannel(Order(guild: _otherGuild)).ShouldSucceed();

        (await this.ChannelDue(_at.AddMinutes(4))).ShouldBeEmpty();
        (await this.ChannelDue(_at.AddMinutes(5))).ShouldHaveSingleItem().Guild.ShouldBe(_guild);

        await this.Execute(
            LockSql.RemoveChannel(_guild, _channel, _moderator, None, _at.AddMinutes(6))
        );
        (await this.ChannelDue(_at.AddHours(1))).ShouldBeEmpty();
    }

    [Fact]
    public async Task ChannelDue_TakesAtMostTheLimit_EarliestEndFirst()
    {
        await this.RecordChannel(Order(_at.AddMinutes(2), channel: new ChannelId(1)))
            .ShouldSucceed();
        await this.RecordChannel(Order(_at, channel: new ChannelId(2))).ShouldSucceed();
        await this.RecordChannel(Order(_at.AddMinutes(1), channel: new ChannelId(3)))
            .ShouldSucceed();

        (await this.ChannelDue(_at.AddHours(1), 2))
            .Map(found => found.Channel.Value)
            .ShouldBe([2UL, 3UL]);
    }

    [Fact]
    public async Task ThreadDue_TakesAThreadLock_OnlyAtItsEnd()
    {
        await this.RecordThread().ShouldSucceed();

        (await this.ThreadDue(_at.AddMinutes(9))).ShouldBeEmpty();
        (await this.ThreadDue(_at.AddMinutes(10))).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Due_ReadsBothKinds_EachUpToTheLimit()
    {
        await this.RecordChannel(Order(channel: new ChannelId(1))).ShouldSucceed();
        await this.RecordChannel(Order(channel: new ChannelId(2))).ShouldSucceed();
        await this.RecordThread(Order(channel: new ChannelId(3))).ShouldSucceed();

        var due = await this.Due(_at.AddHours(1), 1);

        due.Map(row => row.Kind).ShouldBe(["Channel", "Thread"]);
        due.Choose(row => row.ThreadLock).ShouldHaveSingleItem().Channel.Value.ShouldBe(3UL);
    }

    [Fact]
    public async Task ThreadsInForce_AreTheGuildsLocksStillAhead()
    {
        await this.RecordThread(Order(channel: new ChannelId(1))).ShouldSucceed();
        await this.RecordThread(Order(_at.AddMinutes(-20), channel: new ChannelId(2)))
            .ShouldSucceed();
        await this.RecordThread(Order(guild: _otherGuild, channel: new ChannelId(3)))
            .ShouldSucceed();

        var rows = (
            await this._env.Run(
                Db<DatabaseRuntime>.Query<LockSql.LockedThreadRecord>(
                    LockSql.ThreadsInForce(_guild, _at)
                ),
                Token
            )
        ).ShouldSucceed();

        rows.ShouldHaveSingleItem()
            .ShouldBe(new LockSql.LockedThreadRecord(new ChannelId(1), _at.AddMinutes(10)));
    }

    [Fact]
    public async Task ChannelLatest_IsTheNewestLock_WhateverItsState()
    {
        var recorded = await this.RecordChannel().ShouldSucceed();
        await this.Execute(
            LockSql.ExpireChannel(recorded, _at.AddMinutes(10), Some(ItemFailure.Refused))
        );

        var latest = (
            await this._env.Run(
                Db<DatabaseRuntime>.QueryOptional<LockSql.ChannelLockRecord>(
                    LockSql.ChannelLatest(_guild, _channel)
                ),
                Token
            )
        )
            .ShouldSucceed()
            .Map(row => row.ToLock());

        latest.IsSome.ShouldBeTrue();
        latest.Map(found => found.Retry.LastFailure).ShouldBe(Some(Some(ItemFailure.Refused)));
        (await this.ChannelInForce()).IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task Activate_MovesOnlyAPendingLock_AndClearsItsRetries()
    {
        var recorded = await this.RecordChannel().ShouldSucceed();
        await this.Execute(LockSql.FailedChannel(recorded, _at.AddMinutes(1), ItemFailure.Refused));

        (await this.Execute(LockSql.ActivateChannel(recorded, _at.AddMinutes(1)))).ShouldBe(1);
        (await this.Execute(LockSql.ActivateChannel(recorded, _at.AddMinutes(2)))).ShouldBe(0);

        var stored = (await this.ChannelInForce()).ShouldBeSome();
        stored.State.ShouldBe(new ItemState.Active(_at.AddMinutes(1)));
        stored.Retry.ShouldBe(OutboxRetry.None);
    }

    [Fact]
    public async Task Expire_MovesALockInForce_RecordingWhyItGaveUp()
    {
        var recorded = await this.RecordChannel().ShouldSucceed();

        (
            await this.Execute(
                LockSql.ExpireChannel(recorded, _at.AddMinutes(10), Some(ItemFailure.Refused))
            )
        ).ShouldBe(1);
        (await this.Execute(LockSql.ExpireChannel(recorded, _at.AddMinutes(11), None))).ShouldBe(0);

        var stored = (await this.AllChannelLocks()).ShouldHaveSingleItem();
        stored.State.ShouldBe(new ItemState.Expired(_at.AddMinutes(10)));
        stored.Retry.ShouldBe(new OutboxRetry(0, None, Some(ItemFailure.Refused)));
    }

    [Fact]
    public async Task ExpireThread_RecordsADeletedThread()
    {
        var recorded = await this.RecordThread().ShouldSucceed();

        (
            await this.Execute(
                LockSql.ExpireThread(recorded, _at.AddMinutes(10), Some(ItemFailure.TargetGone))
            )
        ).ShouldBe(1);

        (await this.AllThreadLocks())
            .ShouldHaveSingleItem()
            .Retry.LastFailure.ShouldBe(Some(ItemFailure.TargetGone));
    }

    [Fact]
    public async Task Remove_StoresTheModeratorAndReason_AndUpdatesNoRowTwice()
    {
        await this.RecordChannel().ShouldSucceed();
        var reason = ModerationReason.FromDatabase("all clear");

        (
            await this.Execute(
                LockSql.RemoveChannel(_guild, _channel, _moderator, reason, _at.AddMinutes(1))
            )
        ).ShouldBe(1);
        (
            await this.Execute(
                LockSql.RemoveChannel(_guild, _channel, _moderator, None, _at.AddMinutes(2))
            )
        ).ShouldBe(0);

        (await this.AllChannelLocks())
            .ShouldHaveSingleItem()
            .State.ShouldBe(new ItemState.Removed(_at.AddMinutes(1), _moderator, reason));
    }

    [Fact]
    public async Task RemoveThread_EndsTheThreadsLock()
    {
        await this.RecordThread().ShouldSucceed();

        (
            await this.Execute(
                LockSql.RemoveThread(_guild, _channel, _moderator, None, _at.AddMinutes(1))
            )
        ).ShouldBe(1);

        (await this.AllThreadLocks())
            .ShouldHaveSingleItem()
            .State.ShouldBeOfType<ItemState.Removed>();
    }

    [Fact]
    public async Task Failed_CountsUp_OnlyFromTheStateItWasReadIn()
    {
        var recorded = await this.RecordChannel().ShouldSucceed();

        (
            await this.Execute(
                LockSql.FailedChannel(recorded, _at.AddMinutes(1), ItemFailure.Refused)
            )
        ).ShouldBe(1);
        (
            await this.Execute(
                LockSql.FailedChannel(recorded, _at.AddMinutes(5), ItemFailure.Defect)
            )
        ).ShouldBe(1);

        (await this.ChannelInForce())
            .ShouldBeSome()
            .Retry.ShouldBe(new OutboxRetry(2, Some(_at.AddMinutes(5)), Some(ItemFailure.Defect)));

        await this.Execute(LockSql.ActivateChannel(recorded, _at.AddMinutes(6)));
        (
            await this.Execute(
                LockSql.FailedChannel(recorded, _at.AddMinutes(7), ItemFailure.Refused)
            )
        ).ShouldBe(0);
    }

    [Fact]
    public async Task TheCheckConstraints_RefuseAnUnknownOrForeignFailure()
    {
        await this.RecordChannel().ShouldSucceed();
        await this.RecordThread().ShouldSucceed();

        (
            await Should.ThrowAsync<PostgresException>(() =>
                this.ExecuteRaw(
                    """UPDATE "Settings"."ChannelLocks" SET "LastFailure" = 'RoleGone'"""
                )
            )
        ).SqlState.ShouldBe(CheckViolation);
        (
            await Should.ThrowAsync<PostgresException>(() =>
                this.ExecuteRaw("""UPDATE "Settings"."ThreadLocks" SET "LastFailure" = 'Refused'""")
            )
        ).SqlState.ShouldBe(CheckViolation);
        (
            await Should.ThrowAsync<PostgresException>(() =>
                this.ExecuteRaw("""UPDATE "Settings"."ChannelLocks" SET "Attempts" = -1""")
            )
        ).SqlState.ShouldBe(CheckViolation);
    }

    private async Task<Seq<LockSql.StrandedLockRecord>> Expire(Sql sql) =>
        (
            await this._env.Run(
                Db<DatabaseRuntime>.Transaction(session =>
                    session.Query<LockSql.StrandedLockRecord>(sql)
                ),
                Token
            )
        ).ShouldSucceed();

    [Fact]
    public async Task StrandedGuilds_UnitesChannelAndThreadLocks_InServersNotJoined_PastTheirEnd()
    {
        await this.RecordChannel(Order(guild: _otherGuild)).ShouldSucceed();
        await this.RecordThread(Order(guild: new GuildId(3UL), channel: new ChannelId(201UL)))
            .ShouldSucceed();
        await this.RecordChannel().ShouldSucceed();

        var stranded = (
            await this._env.Run(
                Db<DatabaseRuntime>.Query<StrandedGuildRecord>(
                    LockSql.StrandedGuilds([_guild], _at.AddMinutes(11))
                ),
                Token
            )
        )
            .ShouldSucceed()
            .Map(row => row.GuildId);
        stranded.OrderBy(guild => guild.Value).ShouldBe([_otherGuild, new GuildId(3UL)]);
    }

    [Fact]
    public async Task ExpireStrandedChannels_ExpiresAtTheEnd_WithBotRemoved_KeepingTheSavedOverwrite()
    {
        await this.RecordChannel(allowed: 1024, denied: 2048).ShouldSucceed();

        (await this.Expire(LockSql.ExpireStrandedChannels(_guild, _at.AddMinutes(12)))).ShouldBe([
            new LockSql.StrandedLockRecord(_channel, _at.AddMinutes(10)),
        ]);

        var expired = (await this.AllChannelLocks()).ShouldHaveSingleItem();
        expired.State.ShouldBe(new ItemState.Expired(_at.AddMinutes(10)));
        expired.Retry.LastFailure.ShouldBe(Some(ItemFailure.BotRemoved));
        (expired.PreviouslyAllowed.Permissions, expired.PreviouslyDenied.Permissions).ShouldBe(
            (1024L, 2048L)
        );
    }

    [Fact]
    public async Task ExpireStrandedThreads_ExpiresAtTheEnd_WithNoFailure_AndLeavesLocksBeforeTheirEnd()
    {
        await this.RecordThread().ShouldSucceed();

        (
            await this.Expire(LockSql.ExpireStrandedThreads(_guild, _at.AddMinutes(9)))
        ).ShouldBeEmpty();
        (
            await this.Expire(LockSql.ExpireStrandedThreads(_guild, _at.AddMinutes(12)))
        ).Count.ShouldBe(1);

        var expired = (await this.AllThreadLocks()).ShouldHaveSingleItem();
        expired.State.ShouldBe(new ItemState.Expired(_at.AddMinutes(10)));
        expired.Retry.LastFailure.IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task ChannelsBotRemovedSince_ListsOnlyBotRemovedExpiries()
    {
        await this.RecordChannel().ShouldSucceed();
        await this.Expire(LockSql.ExpireStrandedChannels(_guild, _at.AddMinutes(12)));

        (
            await this._env.Run(
                Db<DatabaseRuntime>.Query<LockSql.StrandedLockRecord>(
                    LockSql.ChannelsBotRemovedSince(_guild, _at)
                ),
                Token
            )
        )
            .ShouldSucceed()
            .Map(row => row.ChannelId)
            .ShouldBe([_channel]);
        (
            await this._env.Run(
                Db<DatabaseRuntime>.Query<LockSql.StrandedLockRecord>(
                    LockSql.ChannelsBotRemovedSince(_otherGuild, _at)
                ),
                Token
            )
        )
            .ShouldSucceed()
            .ShouldBeEmpty();
    }
}
