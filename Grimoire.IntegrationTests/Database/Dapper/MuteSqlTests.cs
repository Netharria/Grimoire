// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using Grimoire.IntegrationTests.Moderation;
using LanguageExt;
using Npgsql;
using static LanguageExt.Prelude;
using Mute = Grimoire.Domain.Mute;

namespace Grimoire.IntegrationTests.Database.Dapper;

/// <summary>
///     The mute statements, as production builds them, against Postgres: the one-transaction
///     record, the due query, each transition from each state, and the check constraints the retry columns add.
/// </summary>
[Collection(TestCollections.Database)]
public sealed class MuteSqlTests(GrimoireCoreFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guild = new(1UL);
    private static readonly GuildId _otherGuild = new(2UL);
    private static readonly UserId _user = new(100UL);
    private static readonly ModeratorId _moderator = new(999UL);
    private static readonly RoleId _role = new(300UL);
    private static readonly DateTimeOffset _at = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private static readonly ModerationDuration _tenMinutes = ModerationDuration
        .From(DurationType.Minutes, 10)
        .ShouldSucceed();

    private DatabaseTestEnv _env = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Resets the database before the test, as well as after it.</summary>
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

    private Task<Fin<Mute>> Record(
        UserId? user = null,
        GuildId? guild = null,
        DateTimeOffset? at = null,
        ModeratorId? by = null
    ) =>
        this._env.Run(
            Db<DatabaseRuntime>.Transaction(
                MuteSql.Record(
                    NewSin.Mute(
                        new ModerationActor.Moderator(by ?? _moderator),
                        user ?? _user,
                        guild ?? _guild,
                        at ?? _at,
                        None
                    ),
                    new MuteOrder(
                        guild ?? _guild,
                        user ?? _user,
                        new ModerationActor.Moderator(by ?? _moderator),
                        at ?? _at,
                        _tenMinutes,
                        _role
                    ),
                    by ?? _moderator
                )
            ),
            Token
        );

    private Task<Fin<int>> Execute(Sql sql) =>
        this._env.Run(Db<DatabaseRuntime>.Execute(sql), Token);

    private async Task<Seq<Mute>> Due(
        DateTimeOffset now,
        int limit = 50,
        params GuildId[] guilds
    ) =>
        (
            await this._env.Run(
                Db<DatabaseRuntime>.Query<MuteSql.MuteRecord>(
                    MuteSql.Due(now, guilds.Length == 0 ? [_guild] : toSeq(guilds), limit)
                ),
                Token
            )
        )
            .ShouldSucceed()
            .Map(row => row.ToMute());

    private async Task<Option<Mute>> InForce(UserId? user = null) =>
        (
            await this._env.Run(
                Db<DatabaseRuntime>.QueryOptional<MuteSql.MuteRecord>(
                    MuteSql.InForce(_guild, user ?? _user)
                ),
                Token
            )
        )
            .ShouldSucceed()
            .Map(row => row.ToMute());

    private Task<Seq<Mute>> All() => this._env.AllMutes();

    [Fact]
    public async Task Record_InsertsTheSinAndAPendingMute_LeasedForThirtySeconds()
    {
        var mute = await this.Record().ShouldSucceed();

        var stored = (await this.All()).ShouldHaveSingleItem();
        stored.ShouldBe(mute);
        (stored.State, stored.SetAt, stored.EndTime, stored.MuteRole).ShouldBe(
            (new ItemState.Pending(), _at, _at.AddMinutes(10), _role)
        );
        stored.Retry.ShouldBe(new OutboxRetry(0, Some(_at.AddSeconds(30)), None));
        var sin = (
            await this._env.Query<ModerationRows.StoredSin>(ModerationRows.Sins)
        ).ShouldHaveSingleItem();
        (sin.SinId, sin.Type, sin.SinOn).ShouldBe((mute.Sin, SinType.Mute, _at));
    }

    /// <summary>The new mute replaces the one in force, which is Removed by its moderator at its time.</summary>
    [Fact]
    public async Task Record_OfAMutedMember_RemovesTheOldMute()
    {
        var first = await this.Record().ShouldSucceed();
        var second = await this.Record(at: _at.AddMinutes(1), by: new ModeratorId(998))
            .ShouldSucceed();

        var all = await this.All();
        all.Single(mute => mute.Sin == first.Sin)
            .State.ShouldBe(
                new ItemState.Removed(
                    _at.AddMinutes(1),
                    new ModeratorId(998),
                    Option<ModerationReason>.None
                )
            );
        all.Single(mute => mute.Sin == second.Sin).State.ShouldBe(new ItemState.Pending());
    }

    /// <summary>One transaction: a self-mute fails after the sin is inserted, and the sin goes with it.</summary>
    [Fact]
    public async Task Record_ThatFails_LeavesNoSin()
    {
        (await this.Record(new UserId(_moderator.Value))).ShouldFail();

        (await this.All()).ShouldBeEmpty();
        (await this._env.CountsAsync()).Sins.ShouldBe(0);
    }

    [Fact]
    public async Task Due_TakesAPendingMute_OnlyAfterItsLease()
    {
        await this.Record().ShouldSucceed();

        (await this.Due(_at.AddSeconds(29))).ShouldBeEmpty();
        (await this.Due(_at.AddSeconds(30))).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Due_TakesAnActiveMute_OnlyAtItsEnd()
    {
        var mute = await this.Record().ShouldSucceed();
        (await this.Execute(MuteSql.Activate(mute.Sin, _at.AddSeconds(1))))
            .ShouldSucceed()
            .ShouldBe(1);

        (await this.Due(_at.AddMinutes(9))).ShouldBeEmpty();
        (await this.Due(_at.AddMinutes(10)))
            .ShouldHaveSingleItem()
            .State.ShouldBe(new ItemState.Active(_at.AddSeconds(1)));
    }

    [Fact]
    public async Task Due_SkipsARowBeforeItsNextTry()
    {
        var mute = await this.Record().ShouldSucceed();
        await this.Execute(MuteSql.Failed(mute, _at.AddMinutes(5), ItemFailure.Refused));

        (await this.Due(_at.AddMinutes(4))).ShouldBeEmpty();
        var due = (await this.Due(_at.AddMinutes(5))).ShouldHaveSingleItem();
        due.Retry.ShouldBe(new OutboxRetry(1, Some(_at.AddMinutes(5)), Some(ItemFailure.Refused)));
    }

    [Fact]
    public async Task Due_SkipsEndedMutes_AndOtherGuilds()
    {
        var ended = await this.Record().ShouldSucceed();
        await this.Execute(MuteSql.Expire(ended.Sin, _at, None));
        await this.Record(new UserId(101), _otherGuild).ShouldSucceed();

        (await this.Due(_at.AddDays(1))).ShouldBeEmpty();
        (await this.Due(_at.AddDays(1), 50, _otherGuild))
            .ShouldHaveSingleItem()
            .User.ShouldBe(new UserId(101));
    }

    [Fact]
    public async Task Due_TakesAtMostTheLimit_EarliestEndFirst()
    {
        await this.Record(new UserId(101), at: _at.AddMinutes(2)).ShouldSucceed();
        await this.Record(new UserId(102), at: _at).ShouldSucceed();
        await this.Record(new UserId(103), at: _at.AddMinutes(1)).ShouldSucceed();

        (await this.Due(_at.AddDays(1), 2))
            .Map(mute => mute.User)
            .ShouldBe([new UserId(102), new UserId(103)]);
    }

    /// <summary>A read, so it's retried, and sent to the read-only connection.</summary>
    [Fact]
    public void Due_AndInForce_AreReads()
    {
        MuteSql.Due(_at, [_guild], 50).IsRead.ShouldBeTrue();
        MuteSql.InForce(_guild, _user).IsRead.ShouldBeTrue();
        MuteSql.ActiveInGuilds([_guild], _at).IsRead.ShouldBeTrue();
    }

    [Fact]
    public async Task Activate_MovesOnlyAPendingMute_AndClearsItsRetryState()
    {
        var mute = await this.Record().ShouldSucceed();
        await this.Execute(MuteSql.Failed(mute, _at.AddMinutes(1), ItemFailure.Refused));

        (await this.Execute(MuteSql.Activate(mute.Sin, _at.AddMinutes(1))))
            .ShouldSucceed()
            .ShouldBe(1);
        (await this.Execute(MuteSql.Activate(mute.Sin, _at.AddMinutes(2))))
            .ShouldSucceed()
            .ShouldBe(0);

        var stored = (await this.All()).Single();
        (stored.State, stored.Retry).ShouldBe(
            (new ItemState.Active(_at.AddMinutes(1)).As(), OutboxRetry.None)
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Expire_EndsAMuteInForce_Once(bool activated)
    {
        var mute = await this.Record().ShouldSucceed();
        if (activated)
            await this.Execute(MuteSql.Activate(mute.Sin, _at));

        (await this.Execute(MuteSql.Expire(mute.Sin, _at.AddMinutes(10), None)))
            .ShouldSucceed()
            .ShouldBe(1);
        (await this.Execute(MuteSql.Expire(mute.Sin, _at.AddMinutes(11), None)))
            .ShouldSucceed()
            .ShouldBe(0);
        (await this.Execute(MuteSql.Remove(_guild, _user, _moderator, _at.AddMinutes(11))))
            .ShouldSucceed()
            .ShouldBe(0);

        var stored = (await this.All()).Single();
        stored.State.ShouldBe(new ItemState.Expired(_at.AddMinutes(10)));
        stored.Retry.NextAttempt.IsNone.ShouldBeTrue();
    }

    /// <summary>An expiry that gave up keeps its failure.</summary>
    [Fact]
    public async Task Expire_ThatGaveUp_KeepsTheFailure()
    {
        var mute = await this.Record().ShouldSucceed();

        await this.Execute(MuteSql.Expire(mute.Sin, _at.AddMinutes(25), Some(ItemFailure.Refused)));

        var stored = (await this.All()).Single();
        (stored.State, stored.Retry.LastFailure).ShouldBe(
            (new ItemState.Expired(_at.AddMinutes(25)).As(), Some(ItemFailure.Refused))
        );
    }

    [Fact]
    public async Task Remove_EndsTheMemberMuteInForce_AndThenNothing()
    {
        await this.Record().ShouldSucceed();

        (await this.Execute(MuteSql.Remove(_guild, _user, _moderator, _at.AddMinutes(1))))
            .ShouldSucceed()
            .ShouldBe(1);
        (await this.Execute(MuteSql.Remove(_guild, _user, _moderator, _at.AddMinutes(2))))
            .ShouldSucceed()
            .ShouldBe(0);

        (await this.All())
            .Single()
            .State.ShouldBe(
                new ItemState.Removed(_at.AddMinutes(1), _moderator, Option<ModerationReason>.None)
            );
        (await this.InForce()).IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task Failed_CountsUp_FromTheStateItWasReadIn_Only()
    {
        var mute = await this.Record().ShouldSucceed();

        (await this.Execute(MuteSql.Failed(mute, _at.AddMinutes(1), ItemFailure.Refused)))
            .ShouldSucceed()
            .ShouldBe(1);
        (await this.Execute(MuteSql.Failed(mute, _at.AddMinutes(5), ItemFailure.Defect)))
            .ShouldSucceed()
            .ShouldBe(1);
        await this.Execute(MuteSql.Activate(mute.Sin, _at.AddMinutes(6)));
        (await this.Execute(MuteSql.Failed(mute, _at.AddMinutes(7), ItemFailure.Refused)))
            .ShouldSucceed()
            .ShouldBe(0);
    }

    [Fact]
    public async Task Park_MovesOnlyAPendingMutesNextTry()
    {
        var mute = await this.Record().ShouldSucceed();

        (await this.Execute(MuteSql.Park(mute.Sin, _at.AddHours(1)))).ShouldSucceed().ShouldBe(1);
        (await this.All()).Single().Retry.ShouldBe(new OutboxRetry(0, Some(_at.AddHours(1)), None));

        await this.Execute(MuteSql.Activate(mute.Sin, _at));
        (await this.Execute(MuteSql.Park(mute.Sin, _at.AddHours(2)))).ShouldSucceed().ShouldBe(0);
    }

    [Fact]
    public async Task InForce_And_ActiveInGuilds_ReadWhatTheyNameOnly()
    {
        var pending = await this.Record().ShouldSucceed();
        var active = await this.Record(new UserId(101)).ShouldSucceed();
        await this.Execute(MuteSql.Activate(active.Sin, _at));

        (await this.InForce()).ShouldBeSome().Sin.ShouldBe(pending.Sin);
        var activeOnes = (
            await this._env.Run(
                Db<DatabaseRuntime>.Query<MuteSql.MuteRecord>(
                    MuteSql.ActiveInGuilds([_guild], _at.AddMinutes(1))
                ),
                Token
            )
        ).ShouldSucceed();
        activeOnes.ShouldHaveSingleItem().SinId.ShouldBe(active.Sin);
        (
            await this._env.Run(
                Db<DatabaseRuntime>.Query<MuteSql.MuteRecord>(
                    MuteSql.ActiveInGuilds([_guild], _at.AddMinutes(10))
                ),
                Token
            )
        )
            .ShouldSucceed()
            .ShouldBeEmpty();
    }

    [Theory]
    [InlineData("\"LastFailure\" = 'Unavailable'", "CK_Mutes_LastFailure")]
    [InlineData("\"Attempts\" = -1", "CK_Mutes_Attempts")]
    public async Task TheRetryColumns_AreChecked(string set, string constraint)
    {
        await this.Record().ShouldSucceed();

        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(
            $"UPDATE \"Settings\".\"Mutes\" SET {set}",
            connection
        );
        (
            await Should.ThrowAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Token))
        ).ConstraintName.ShouldBe(constraint);
    }

    private async Task<Seq<GuildId>> StrandedGuilds(DateTimeOffset now, params GuildId[] joined) =>
        (
            await this._env.Run(
                Db<DatabaseRuntime>.Query<StrandedGuildRecord>(
                    MuteSql.StrandedGuilds(toSeq(joined), now)
                ),
                Token
            )
        )
            .ShouldSucceed()
            .Map(row => row.GuildId);

    [Fact]
    public async Task StrandedGuilds_OnlyServersNotJoined_WithAMuteInForcePastItsEnd()
    {
        await this.Record().ShouldSucceed();
        await this.Record(guild: _otherGuild).ShouldSucceed();

        (await this.StrandedGuilds(_at.AddMinutes(11), _guild)).ShouldBe([_otherGuild]);
        (await this.StrandedGuilds(_at.AddMinutes(9))).ShouldBeEmpty();
    }

    [Fact]
    public async Task ExpireStranded_ExpiresAtTheEnd_WithBotRemoved_OnlyThatServersMutesPastTheirEnd()
    {
        var stranded = await this.Record().ShouldSucceed();
        await this.Record(new UserId(101), at: _at.AddMinutes(5)).ShouldSucceed();
        var elsewhere = await this.Record(guild: _otherGuild).ShouldSucceed();

        var expired = (
            await this._env.Run(
                Db<DatabaseRuntime>.Transaction(session =>
                    session.Query<MuteSql.StrandedMuteRecord>(
                        MuteSql.ExpireStranded(_guild, _at.AddMinutes(12))
                    )
                ),
                Token
            )
        ).ShouldSucceed();

        expired.ShouldBe([new MuteSql.StrandedMuteRecord(stranded.Sin, _user, _at.AddMinutes(10))]);
        var all = await this.All();
        var after = all.Single(mute => mute.Sin == stranded.Sin);
        after.State.ShouldBe(new ItemState.Expired(_at.AddMinutes(10)));
        after.Retry.LastFailure.ShouldBe(Some(ItemFailure.BotRemoved));
        all.Single(mute => mute.User == new UserId(101)).State.ShouldBe(new ItemState.Pending());
        all.Single(mute => mute.Sin == elsewhere.Sin).State.ShouldBe(new ItemState.Pending());
    }

    private async Task<Option<Mute>> LatestUnlifted(UserId? user = null) =>
        (
            await this._env.Run(
                Db<DatabaseRuntime>.QueryOptional<MuteSql.MuteRecord>(
                    MuteSql.LatestUnlifted(_guild, user ?? _user)
                ),
                Token
            )
        )
            .ShouldSucceed()
            .Map(row => row.ToMute());

    [Fact]
    public async Task LatestUnlifted_IsTheNewestMute_OnlyWhenItExpiredWithBotRemoved()
    {
        var stranded = await this.Record().ShouldSucceed();
        await this._env.Run(
            Db<DatabaseRuntime>.Transaction(session =>
                session.Query<MuteSql.StrandedMuteRecord>(
                    MuteSql.ExpireStranded(_guild, _at.AddMinutes(12))
                )
            ),
            Token
        );

        (await this.LatestUnlifted()).ShouldBeSome().Sin.ShouldBe(stranded.Sin);
        (await this.LatestUnlifted(new UserId(101))).IsNone.ShouldBeTrue();

        var newer = await this.Record(at: _at.AddMinutes(20)).ShouldSucceed();
        await this.Execute(MuteSql.Expire(newer.Sin, _at.AddMinutes(30), None)).ShouldSucceed();

        (await this.LatestUnlifted()).IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task BotRemovedSince_ListsOnlyThatServersBotRemovedExpiries_SinceTheTime()
    {
        await this.Record().ShouldSucceed();
        var ordinary = await this.Record(new UserId(101)).ShouldSucceed();
        await this.Execute(MuteSql.Expire(ordinary.Sin, _at.AddMinutes(10), None)).ShouldSucceed();
        await this._env.Run(
            Db<DatabaseRuntime>.Transaction(session =>
                session.Query<MuteSql.StrandedMuteRecord>(
                    MuteSql.ExpireStranded(_guild, _at.AddMinutes(12))
                )
            ),
            Token
        );

        var listed = (
            await this._env.Run(
                Db<DatabaseRuntime>.Query<MuteSql.StrandedMuteRecord>(
                    MuteSql.BotRemovedSince(_guild, _at)
                ),
                Token
            )
        ).ShouldSucceed();
        listed.Map(row => row.UserId).ShouldBe([_user]);
        (
            await this._env.Run(
                Db<DatabaseRuntime>.Query<MuteSql.StrandedMuteRecord>(
                    MuteSql.BotRemovedSince(_guild, _at.AddHours(1))
                ),
                Token
            )
        )
            .ShouldSucceed()
            .ShouldBeEmpty();
    }
}
