// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.IntegrationTests.Moderation;
using LanguageExt;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Database.Dapper;

/// <summary>
///     The sin insert, as production builds it, against Postgres. A row inserted here also reads back through EF.
/// </summary>
[Collection(TestCollections.Database)]
public sealed class SinSqlTests(GrimoireCoreFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guild = new(1UL);
    private static readonly UserId _user = new(100UL);
    private static readonly ModeratorId _moderator = new(999UL);

    /// <summary>A tenth of a microsecond past a whole one, which NewSin drops before Postgres would.</summary>
    private static readonly DateTimeOffset _at = new DateTimeOffset(
        2026,
        11,
        20,
        12,
        0,
        0,
        TimeSpan.Zero
    ).AddTicks(1_234_567);

    private DatabaseTestEnv _env = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        this._env = new DatabaseTestEnv(factory.ConnectionString);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await this._env.DisposeAsync();
        await factory.ResetDatabase();
    }

    private static ModerationReason Reason(string text) =>
        ModerationReason.Create(text).ShouldSucceed();

    private Task<Fin<SinId>> Insert(NewSin sin) =>
        this._env.Run(Db<DatabaseRuntime>.WriteReturning<SinId>(SinSql.Insert(sin)), Token);

    [Fact]
    public async Task AWarn_RecordsTheSinAndItsReason_AndReturnsTheId()
    {
        var sin = NewSin.Warn(
            new ModerationActor.Moderator(_moderator),
            _user,
            _guild,
            _at,
            Reason("be nice")
        );

        var id = await this.Insert(sin).ShouldSucceed();

        var stored = (
            await this._env.Query<ModerationRows.StoredSin>(ModerationRows.Sins)
        ).ShouldHaveSingleItem();
        (
            stored.SinId,
            stored.Type,
            new UserId((ulong)stored.UserId),
            new GuildId((ulong)stored.GuildId),
            stored.Actor,
            stored.SinOn
        ).ShouldBe(
            (
                id,
                SinType.Warn,
                _user,
                _guild,
                new ModerationActor.Moderator(_moderator).As(),
                sin.At
            )
        );
        var reason = (
            await this._env.Query<ModerationRows.StoredReason>(ModerationRows.SinReasons)
        ).ShouldHaveSingleItem();
        (reason.Reason, reason.Actor, reason.SetAt).ShouldBe(
            ("be nice", new ModerationActor.Moderator(_moderator).As(), sin.At)
        );
    }

    [Fact]
    public async Task ASinWithNoReason_HasNoReasonRow()
    {
        await this.Insert(
                NewSin.Kick(new ModerationActor.Moderator(_moderator), _user, _guild, _at, None)
            )
            .ShouldSucceed();

        (
            await this._env.Query<ModerationRows.StoredSin>(ModerationRows.Sins)
        ).ShouldHaveSingleItem();
        (
            await this._env.Query<ModerationRows.StoredReason>(ModerationRows.SinReasons)
        ).ShouldBeEmpty();
    }

    [Fact]
    public async Task TheSystem_IsStoredAsNoModerator_InBothTables()
    {
        await this.Insert(
                NewSin.Mute(new ModerationActor.System(), _user, _guild, _at, Reason("spamming"))
            )
            .ShouldSucceed();

        var stored = (
            await this._env.Query<ModerationRows.StoredSin>(ModerationRows.Sins)
        ).ShouldHaveSingleItem();
        stored.ModeratorId.ShouldBeNull();
        stored.Actor.ShouldBeOfType<ModerationActor.System>();
        (await this._env.Query<ModerationRows.StoredReason>(ModerationRows.SinReasons))
            .ShouldHaveSingleItem()
            .ModeratorId.ShouldBeNull();
    }

    [Fact]
    public async Task TheType_IsStoredAsItsNumber()
    {
        await this.Insert(NewSin.Ban(new ModerationActor.System(), _user, _guild, _at, None))
            .ShouldSucceed();

        (await this._env.Query<ModerationRows.StoredSin>(ModerationRows.Sins))
            .ShouldHaveSingleItem()
            .TypeNumber.ShouldBe((int)SinType.Ban);
    }

    [Fact]
    public async Task TwoInserts_GetDistinctIncreasingIds()
    {
        var first = await this.Insert(
                NewSin.Warn(
                    new ModerationActor.Moderator(_moderator),
                    _user,
                    _guild,
                    _at,
                    Reason("one")
                )
            )
            .ShouldSucceed();
        var second = await this.Insert(
                NewSin.Warn(
                    new ModerationActor.Moderator(_moderator),
                    _user,
                    _guild,
                    _at,
                    Reason("two")
                )
            )
            .ShouldSucceed();

        second.Value.ShouldBeGreaterThan(first.Value);
    }

    [Fact]
    public async Task AReasonWithMarkup_IsStoredVerbatim()
    {
        const string text = "@everyone **hi** `code`";

        await this.Insert(
                NewSin.Warn(
                    new ModerationActor.Moderator(_moderator),
                    _user,
                    _guild,
                    _at,
                    Reason(text)
                )
            )
            .ShouldSucceed();

        (await this._env.Query<ModerationRows.StoredReason>(ModerationRows.SinReasons))
            .ShouldHaveSingleItem()
            .Reason.ShouldBe(text);
    }

    /// <summary>The statement writes: run as a read, it is refused by the read-only connection.</summary>
    [Fact]
    public async Task TheStatement_FailsOnAReadOnlyConnection()
    {
        var insert = SinSql.Insert(
            NewSin.Kick(new ModerationActor.System(), _user, _guild, _at, None)
        );

        var error = await this
            ._env.Run(
                Db<DatabaseRuntime>.QuerySingle<SinId>(
                    Sql.Read(insert.Name, insert.Text, insert.Parameters)
                ),
                Token
            )
            .ShouldFail();

        Boundary<GrimoireRuntime>
            .ExceptionOf(error)
            .Case.ShouldBeOfType<DatabaseException>()
            .Message.ShouldContain("25006 read_only_sql_transaction");
    }

    private Task<Fin<Option<LatestBan>>> LatestBan(GuildId guild, UserId user) =>
        this._env.Run(
            Db<DatabaseRuntime>
                .QueryOptional<SinSql.LatestBanRow>(SinSql.LatestBan(guild, user))
                .Map(row => row.Map(found => found.ToLatestBan())),
            Token
        );

    private Task<Fin<SinId>> Ban(
        ModerationActor actor,
        DateTimeOffset at,
        UserId? user = null,
        GuildId? guild = null
    ) => this.Insert(NewSin.Ban(actor, user ?? _user, guild ?? _guild, at, None));

    /// <summary>The newer ban, not a later warn, read on the read-only connection.</summary>
    [Fact]
    public async Task LatestBan_IsTheNewerBan_WithWhoBanned()
    {
        await this.Ban(new ModerationActor.System(), _at.AddDays(-2)).ShouldSucceed();
        var newer = await this.Ban(new ModerationActor.Moderator(_moderator), _at.AddDays(-1))
            .ShouldSucceed();
        await this.Insert(
                NewSin.Warn(
                    new ModerationActor.Moderator(_moderator),
                    _user,
                    _guild,
                    _at,
                    Reason("later")
                )
            )
            .ShouldSucceed();

        (await this.LatestBan(_guild, _user))
            .ShouldSucceed()
            .ShouldBe(Some(new LatestBan(newer, new ModerationActor.Moderator(_moderator))));
    }

    [Fact]
    public async Task LatestBan_ByTheSystem_IsTheSystem()
    {
        await this.Ban(new ModerationActor.System(), _at).ShouldSucceed();

        (await this.LatestBan(_guild, _user))
            .ShouldSucceed()
            .ShouldBeSome()
            .BannedBy.ShouldBeOfType<ModerationActor.System>();
    }

    [Fact]
    public async Task LatestBan_IgnoresOtherGuildsAndUsers()
    {
        await this.Ban(new ModerationActor.System(), _at, new UserId(101)).ShouldSucceed();
        await this.Ban(new ModerationActor.System(), _at, guild: new GuildId(2)).ShouldSucceed();

        (await this.LatestBan(_guild, _user)).ShouldSucceed().IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task LatestBan_OfTwoAtOnce_IsTheHigherId()
    {
        await this.Ban(new ModerationActor.System(), _at).ShouldSucceed();
        var second = await this.Ban(new ModerationActor.System(), _at).ShouldSucceed();

        (await this.LatestBan(_guild, _user)).ShouldSucceed().ShouldBeSome().Sin.ShouldBe(second);
    }
}
