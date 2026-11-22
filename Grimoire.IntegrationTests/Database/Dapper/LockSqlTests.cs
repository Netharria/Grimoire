// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Lock;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain;
using LanguageExt;
using Npgsql;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Database.Dapper;

/// <summary>
///     The lock statements (spec 3.5, section 6), as production builds them, against Postgres: the record with its
///     carried overwrite, the due queries, each transition from each state, and the check constraints the retry
///     columns add.
/// </summary>
[Collection("Test collection")]
public sealed class LockSqlTests(GrimoireCoreFactory factory) : IAsyncLifetime
{
    private const string CheckViolation = "23514";

    private static readonly GuildId Guild = new(1UL);
    private static readonly GuildId OtherGuild = new(2UL);
    private static readonly ChannelId Channel = new(200UL);
    private static readonly ModeratorId Moderator = new(999UL);
    private static readonly DateTimeOffset At = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private static readonly ModerationDuration TenMinutes =
        ModerationDuration.From(DurationType.Minutes, 10).ShouldSucceed();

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

    private static LockOrder Order(DateTimeOffset? at = null, ModeratorId? by = null, GuildId? guild = null,
        ChannelId? channel = null, string? reason = null) =>
        new(guild ?? Guild, channel ?? Channel, by ?? Moderator, at ?? At, TenMinutes,
            Optional(reason).Map(ModerationReason.FromDatabase));

    private Task<Fin<ChannelLock>> RecordChannel(LockOrder? order = null, long allowed = 0, long denied = 0) =>
        this._env.Run(Db<DatabaseRuntime>.Transaction(LockSql.RecordChannel(new NewChannelLock(order ?? Order(),
            new PreviouslyAllowedPermissions(allowed), new PreviouslyDeniedPermissions(denied)))), Token);

    private Task<Fin<ThreadLock>> RecordThread(LockOrder? order = null) =>
        this._env.Run(Db<DatabaseRuntime>.Transaction(LockSql.RecordThread(new NewThreadLock(order ?? Order()))),
            Token);

    private async Task<int> Execute(Grimoire.Functional.Data.Sql sql) =>
        (await this._env.Run(Db<DatabaseRuntime>.Execute(sql), Token)).ShouldSucceed();

    private async Task<Seq<ChannelLock>> ChannelDue(DateTimeOffset now, int limit = 50, params GuildId[] guilds) =>
        (await this._env.Run(Db<DatabaseRuntime>.Query<LockSql.ChannelLockRecord>(
            LockSql.ChannelDue(now, guilds.Length == 0 ? [Guild] : toSeq(guilds), limit)), Token)).ShouldSucceed()
        .Map(row => row.ToLock());

    private async Task<Seq<ThreadLock>> ThreadDue(DateTimeOffset now) =>
        (await this._env.Run(Db<DatabaseRuntime>.Query<LockSql.ThreadLockRecord>(
            LockSql.ThreadDue(now, [Guild], 50)), Token)).ShouldSucceed().Map(row => row.ToLock());

    private async Task<Seq<ChannelLock>> AllChannelLocks()
    {
        await using var settings = factory.CreateSettingsDbContext();
        return toSeq(await settings.ChannelLocks.AsNoTracking().OrderBy(row => row.SetAt).ToListAsync(Token))
            .Map(row => row.ToLock());
    }

    private async Task<Seq<ThreadLock>> AllThreadLocks()
    {
        await using var settings = factory.CreateSettingsDbContext();
        return toSeq(await settings.ThreadLocks.AsNoTracking().OrderBy(row => row.SetAt).ToListAsync(Token))
            .Map(row => row.ToLock());
    }

    private async Task<Option<ChannelLock>> ChannelInForce() =>
        (await this._env.Run(Db<DatabaseRuntime>.QueryOptional<LockSql.ChannelLockRecord>(
            LockSql.ChannelInForce(Guild, Channel)), Token)).ShouldSucceed().Map(row => row.ToLock());

    private async Task ExecuteRaw(string sql)
    {
        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Token);
    }

    // ── Record ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task RecordChannel_InsertsAPendingLock_LeasedForThirtySeconds_WithTheCapturedBits()
    {
        var recorded = await this.RecordChannel(Order(reason: "raid"), allowed: 2048, denied: 64).ShouldSucceed();

        var stored = (await this.AllChannelLocks()).ShouldHaveSingleItem();
        stored.ShouldBe(recorded);
        (stored.State, stored.SetAt, stored.EndTime, stored.Reason)
            .ShouldBe((new ItemState.Pending(), At, At.AddMinutes(10), (ModerationReason?)ModerationReason.FromDatabase("raid")));
        (stored.PreviouslyAllowed.Permissions, stored.PreviouslyDenied.Permissions).ShouldBe((2048L, 64L));
        stored.Retry.ShouldBe(new OutboxRetry(0, Some(At.AddSeconds(30)), None));
    }

    /// <summary>MOD-151: the new lock replaces the one in force and keeps its bits from before the first lock.</summary>
    [Fact]
    public async Task RecordChannel_OfALockedChannel_RemovesTheOldLock_AndCarriesItsBits()
    {
        await this.RecordChannel(allowed: 2048, denied: 64).ShouldSucceed();
        var second = await this.RecordChannel(Order(At.AddMinutes(1), new ModeratorId(998)), allowed: 1, denied: 1)
            .ShouldSucceed();

        var all = await this.AllChannelLocks();
        all[0].State.ShouldBe(new ItemState.Removed(At.AddMinutes(1), new ModeratorId(998), null));
        all[1].ShouldBe(second);
        (all[1].PreviouslyAllowed.Permissions, all[1].PreviouslyDenied.Permissions).ShouldBe((2048L, 64L));
    }

    [Fact]
    public async Task RecordChannel_AfterAnUnlock_CapturesAfresh()
    {
        await this.RecordChannel(allowed: 2048).ShouldSucceed();
        await this.Execute(LockSql.RemoveChannel(Guild, Channel, Moderator, None, At.AddMinutes(1)));

        var second = await this.RecordChannel(Order(At.AddMinutes(2)), allowed: 4).ShouldSucceed();

        second.PreviouslyAllowed.Permissions.ShouldBe(4L);
    }

    [Fact]
    public async Task RecordThread_InsertsAnActiveLock_AndReplacesTheOneInForce()
    {
        await this.RecordThread().ShouldSucceed();
        var second = await this.RecordThread(Order(At.AddMinutes(1))).ShouldSucceed();

        var all = await this.AllThreadLocks();
        all[0].State.ShouldBe(new ItemState.Removed(At.AddMinutes(1), Moderator, null));
        all[1].ShouldBe(second);
        second.State.ShouldBe(new ItemState.Active(At.AddMinutes(1)));
    }

    /// <summary>A set time with ticks below the microsecond is held as stored, so the key matches.</summary>
    [Fact]
    public async Task ASetTimeWithTicks_IsStoredAsHeld()
    {
        var recorded = await this.RecordChannel(Order(At.AddTicks(7))).ShouldSucceed();

        (await this.AllChannelLocks()).ShouldHaveSingleItem().SetAt.ShouldBe(recorded.SetAt);
        (await this.Execute(LockSql.ActivateChannel(recorded, At))).ShouldBe(1);
    }

    // ── Due ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ChannelDue_TakesAPendingLock_OnlyAfterItsLease()
    {
        await this.RecordChannel().ShouldSucceed();

        (await this.ChannelDue(At.AddSeconds(29))).ShouldBeEmpty();
        (await this.ChannelDue(At.AddSeconds(30))).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ChannelDue_TakesAnActiveLock_OnlyAtItsEnd()
    {
        var recorded = await this.RecordChannel().ShouldSucceed();
        await this.Execute(LockSql.ActivateChannel(recorded, At));

        (await this.ChannelDue(At.AddMinutes(9))).ShouldBeEmpty();
        (await this.ChannelDue(At.AddMinutes(10))).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ChannelDue_SkipsARetryBeforeItsTime_AnEndedLock_AndOtherGuilds()
    {
        var recorded = await this.RecordChannel().ShouldSucceed();
        await this.Execute(LockSql.FailedChannel(recorded, At.AddMinutes(5), ItemFailure.Refused));
        await this.RecordChannel(Order(guild: OtherGuild)).ShouldSucceed();

        (await this.ChannelDue(At.AddMinutes(4))).ShouldBeEmpty();
        (await this.ChannelDue(At.AddMinutes(5))).ShouldHaveSingleItem().GuildId.ShouldBe(Guild);

        await this.Execute(LockSql.RemoveChannel(Guild, Channel, Moderator, None, At.AddMinutes(6)));
        (await this.ChannelDue(At.AddHours(1))).ShouldBeEmpty();
    }

    [Fact]
    public async Task ChannelDue_TakesAtMostTheLimit_EarliestEndFirst()
    {
        await this.RecordChannel(Order(At.AddMinutes(2), channel: new ChannelId(1))).ShouldSucceed();
        await this.RecordChannel(Order(At, channel: new ChannelId(2))).ShouldSucceed();
        await this.RecordChannel(Order(At.AddMinutes(1), channel: new ChannelId(3))).ShouldSucceed();

        (await this.ChannelDue(At.AddHours(1), limit: 2)).Map(found => found.ChannelId.Value).ShouldBe([2UL, 3UL]);
    }

    [Fact]
    public async Task ThreadDue_TakesAThreadLock_OnlyAtItsEnd()
    {
        await this.RecordThread().ShouldSucceed();

        (await this.ThreadDue(At.AddMinutes(9))).ShouldBeEmpty();
        (await this.ThreadDue(At.AddMinutes(10))).ShouldHaveSingleItem();
    }

    // ── Reads ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ThreadsInForce_AreTheGuildsLocksStillAhead()
    {
        await this.RecordThread(Order(channel: new ChannelId(1))).ShouldSucceed();
        await this.RecordThread(Order(At.AddMinutes(-20), channel: new ChannelId(2))).ShouldSucceed();
        await this.RecordThread(Order(guild: OtherGuild, channel: new ChannelId(3))).ShouldSucceed();

        var rows = (await this._env.Run(Db<DatabaseRuntime>.Query<LockSql.LockedThreadRecord>(
            LockSql.ThreadsInForce(Guild, At)), Token)).ShouldSucceed();

        rows.ShouldHaveSingleItem().ShouldBe(new LockSql.LockedThreadRecord(1, At.AddMinutes(10)));
    }

    [Fact]
    public async Task ChannelLatest_IsTheNewestLock_WhateverItsState()
    {
        var recorded = await this.RecordChannel().ShouldSucceed();
        await this.Execute(LockSql.ExpireChannel(recorded, At.AddMinutes(10), Some(ItemFailure.Refused)));

        var latest = (await this._env.Run(Db<DatabaseRuntime>.QueryOptional<LockSql.ChannelLockRecord>(
            LockSql.ChannelLatest(Guild, Channel)), Token)).ShouldSucceed().Map(row => row.ToLock());

        latest.IsSome.ShouldBeTrue();
        latest.Map(found => found.Retry.LastFailure).ShouldBe(Some(Some(ItemFailure.Refused)));
        (await this.ChannelInForce()).IsNone.ShouldBeTrue();
    }

    // ── Transitions ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Activate_MovesOnlyAPendingLock_AndClearsItsRetries()
    {
        var recorded = await this.RecordChannel().ShouldSucceed();
        await this.Execute(LockSql.FailedChannel(recorded, At.AddMinutes(1), ItemFailure.Refused));

        (await this.Execute(LockSql.ActivateChannel(recorded, At.AddMinutes(1)))).ShouldBe(1);
        (await this.Execute(LockSql.ActivateChannel(recorded, At.AddMinutes(2)))).ShouldBe(0);

        var stored = (await this.ChannelInForce()).ShouldBeSome();
        stored.State.ShouldBe(new ItemState.Active(At.AddMinutes(1)));
        stored.Retry.ShouldBe(OutboxRetry.None);
    }

    [Fact]
    public async Task Expire_MovesALockInForce_RecordingWhyItGaveUp()
    {
        var recorded = await this.RecordChannel().ShouldSucceed();

        (await this.Execute(LockSql.ExpireChannel(recorded, At.AddMinutes(10), Some(ItemFailure.Refused))))
            .ShouldBe(1);
        (await this.Execute(LockSql.ExpireChannel(recorded, At.AddMinutes(11), None))).ShouldBe(0);

        var stored = (await this.AllChannelLocks()).ShouldHaveSingleItem();
        stored.State.ShouldBe(new ItemState.Expired(At.AddMinutes(10)));
        stored.Retry.ShouldBe(new OutboxRetry(0, None, Some(ItemFailure.Refused)));
    }

    [Fact]
    public async Task ExpireThread_RecordsADeletedThread()
    {
        var recorded = await this.RecordThread().ShouldSucceed();

        (await this.Execute(LockSql.ExpireThread(recorded, At.AddMinutes(10), Some(ItemFailure.TargetGone))))
            .ShouldBe(1);

        (await this.AllThreadLocks()).ShouldHaveSingleItem().Retry.LastFailure.ShouldBe(Some(ItemFailure.TargetGone));
    }

    [Fact]
    public async Task Remove_StoresTheModeratorAndReason_AndUpdatesNoRowTwice()
    {
        await this.RecordChannel().ShouldSucceed();
        var reason = ModerationReason.FromDatabase("all clear");

        (await this.Execute(LockSql.RemoveChannel(Guild, Channel, Moderator, reason, At.AddMinutes(1)))).ShouldBe(1);
        (await this.Execute(LockSql.RemoveChannel(Guild, Channel, Moderator, None, At.AddMinutes(2)))).ShouldBe(0);

        (await this.AllChannelLocks()).ShouldHaveSingleItem().State
            .ShouldBe(new ItemState.Removed(At.AddMinutes(1), Moderator, reason));
    }

    [Fact]
    public async Task RemoveThread_EndsTheThreadsLock()
    {
        await this.RecordThread().ShouldSucceed();

        (await this.Execute(LockSql.RemoveThread(Guild, Channel, Moderator, None, At.AddMinutes(1)))).ShouldBe(1);

        (await this.AllThreadLocks()).ShouldHaveSingleItem().State.ShouldBeOfType<ItemState.Removed>();
    }

    [Fact]
    public async Task Failed_CountsUp_OnlyFromTheStateItWasReadIn()
    {
        var recorded = await this.RecordChannel().ShouldSucceed();

        (await this.Execute(LockSql.FailedChannel(recorded, At.AddMinutes(1), ItemFailure.Refused))).ShouldBe(1);
        (await this.Execute(LockSql.FailedChannel(recorded, At.AddMinutes(5), ItemFailure.Defect))).ShouldBe(1);

        (await this.ChannelInForce()).ShouldBeSome().Retry
            .ShouldBe(new OutboxRetry(2, Some(At.AddMinutes(5)), Some(ItemFailure.Defect)));

        await this.Execute(LockSql.ActivateChannel(recorded, At.AddMinutes(6)));
        (await this.Execute(LockSql.FailedChannel(recorded, At.AddMinutes(7), ItemFailure.Refused))).ShouldBe(0);
    }

    // ── Constraints ─────────────────────────────────────────────────────────

    [Fact]
    public async Task TheCheckConstraints_RefuseAnUnknownOrForeignFailure()
    {
        await this.RecordChannel().ShouldSucceed();
        await this.RecordThread().ShouldSucceed();

        (await Should.ThrowAsync<PostgresException>(() => this.ExecuteRaw(
            """UPDATE "Settings"."ChannelLocks" SET "LastFailure" = 'RoleGone'"""))).SqlState.ShouldBe(CheckViolation);
        (await Should.ThrowAsync<PostgresException>(() => this.ExecuteRaw(
            """UPDATE "Settings"."ThreadLocks" SET "LastFailure" = 'Refused'"""))).SqlState.ShouldBe(CheckViolation);
        (await Should.ThrowAsync<PostgresException>(() => this.ExecuteRaw(
            """UPDATE "Settings"."ChannelLocks" SET "Attempts" = -1"""))).SqlState.ShouldBe(CheckViolation);
    }
}
