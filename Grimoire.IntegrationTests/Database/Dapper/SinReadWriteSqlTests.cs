// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Features.Moderation.PublishSins;
using Grimoire.Features.Shared.UserInfo;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using LanguageExt;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Database.Dapper;

/// <summary>Spec 3.6, section 6: every statement the sin commands, /Publish and /UserInfo run.</summary>
[Collection("Test collection")]
public sealed class SinReadWriteSqlTests(GrimoireCoreFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guild = new(1UL);
    private static readonly GuildId _otherGuild = new(2UL);
    private static readonly UserId _user = new(100UL);
    private static readonly ModeratorId _moderator = new(999UL);
    private static readonly ModeratorId _otherModerator = new(998UL);
    private static readonly DateTimeOffset _at = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private DatabaseTestEnv _env = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static ModerationReason Reason(string text) => ModerationReason.Create(text).ShouldSucceed();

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

    private async Task<SinId> Warn(GuildId? guild = null, DateTimeOffset? at = null, string? reason = "rude",
        ModerationActor? actor = null, UserId? user = null) =>
        await this._env.Run(Db<DatabaseRuntime>.WriteReturning<SinId>(SinSql.Insert(reason is null
            ? NewSin.Kick(actor ?? new ModerationActor.Moderator(_moderator), user ?? _user, guild ?? _guild,
                at ?? _at, None)
            : NewSin.Warn(actor ?? new ModerationActor.Moderator(_moderator), user ?? _user, guild ?? _guild,
                at ?? _at, Reason(reason)))), Token).ShouldSucceed();

    private Task<Fin<A>> Write<A>(Sql sql) => this._env.Run(Db<DatabaseRuntime>.WriteReturning<A>(sql), Token);

    private async Task<FoundSin> Find(SinId sin, GuildId? guild = null) =>
        (await this._env.Run(Db<DatabaseRuntime>.QueryOptional<SinSql.FoundRow>(SinSql.Find(guild ?? _guild, sin)),
            Token)).ShouldSucceed().ShouldBeSome().ToFound();

    private async Task<Seq<SinRecord>> ForUser(Option<SinType> type = default, GuildId? guild = null) =>
        (await this._env.Run(Db<DatabaseRuntime>.Query<SinSql.SinRow>(SinSql.ForUser(guild ?? _guild, _user, type)),
            Token)).ShouldSucceed().Map(row => row.ToRecord());

    private Task<Fin<SinSql.PardonRow>> Pardon(SinId sin, string reason, DateTimeOffset at,
        ModeratorId? by = null, GuildId? guild = null) =>
        this.Write<SinSql.PardonRow>(SinSql.Pardon(guild ?? _guild, sin, by ?? _moderator, Reason(reason), at));

    // ----- 6.1 Find -----

    [Fact]
    public async Task Find_GivesTheNewestReason_AndTheSinsFields()
    {
        var sin = await this.Warn();
        (await this.Write<bool>(SinSql.AddReason(_guild, sin, new ModerationActor.Moderator(_moderator),
            Reason("newer"), _at.AddMinutes(1)))).ShouldSucceed().ShouldBeTrue();

        var found = await this.Find(sin);

        found.Sin.ShouldBe(new SinRecord(sin, SinType.Warn, _user, _guild,
            new ModerationActor.Moderator(_moderator), _at, Reason("newer"), None));
        (found.Username, found.MuteInForce, found.Published).ShouldBe((Option<Username>.None, false, false));
    }

    /// <summary>Q8b: the first pardon's moderator and date, with the newest pardon reason.</summary>
    [Fact]
    public async Task Find_GivesTheFirstPardon_WithTheNewestPardonReason()
    {
        var sin = await this.Warn();
        await this.Pardon(sin, "first", _at.AddHours(1)).ShouldSucceed();
        await this.Pardon(sin, "second", _at.AddHours(2), _otherModerator).ShouldSucceed();

        (await this.Find(sin)).Sin.Pardon.ShouldBe(new SinPardon(_moderator, _at.AddHours(1), Reason("second")));
    }

    [Fact]
    public async Task Find_LeavesOutAnotherGuildsSin_AndReadsNoModeratorAsSystem()
    {
        var sin = await this.Warn(actor: new ModerationActor.System());

        (await this.Find(sin)).Sin.Actor.ShouldBeOfType<ModerationActor.System>();
        (await this._env.Run(Db<DatabaseRuntime>.QueryOptional<SinSql.FoundRow>(SinSql.Find(_otherGuild, sin)),
            Token)).ShouldSucceed().IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task Find_GivesTheNewestUsername()
    {
        var sin = await this.Warn();
        await using (var dbContext = factory.CreateDbContext())
        {
            dbContext.UsernameHistory.AddRange(
                new UsernameHistory { UserId = _user, Username = Username.Create("old"), Timestamp = _at },
                new UsernameHistory { UserId = _user, Username = Username.Create("new"), Timestamp = _at.AddDays(1) });
            await dbContext.SaveChangesAsync(Token);
        }

        (await this.Find(sin)).ShownName.ShouldBe("new");
    }

    /// <summary>OQ-4: only a Pending or Active mute is in force.</summary>
    [Fact]
    public async Task Find_SaysWhetherTheMuteIsInForce()
    {
        var duration = ModerationDuration.From(DurationType.Minutes, 10).ShouldSucceed();
        var mute = await this._env.Run(Db<DatabaseRuntime>.Transaction(MuteSql.Record(
            NewSin.Mute(new ModerationActor.Moderator(_moderator), _user, _guild, _at, None),
            new MuteOrder(_guild, _user, new ModerationActor.Moderator(_moderator), _at, duration, new RoleId(300UL)),
            _moderator)), Token).ShouldSucceed();

        (await this.Find(mute.SinId)).MuteInForce.ShouldBeTrue();

        await this._env.Run(Db<DatabaseRuntime>.Execute(MuteSql.Expire(mute.SinId, _at.AddMinutes(10), None)), Token)
            .ShouldSucceed();
        (await this.Find(mute.SinId)).MuteInForce.ShouldBeFalse();
    }

    [Fact]
    public async Task Find_SaysWhetherItWasPublished()
    {
        var sin = await this.Warn();
        (await this.Write<bool>(PublishSql.Remember(sin, PublishType.Ban, new MessageId(5UL)))).ShouldSucceed();

        (await this.Find(sin)).Published.ShouldBeTrue();
    }

    // ----- 6.2 ForUser, 6.3 CountsByModerator -----

    [Fact]
    public async Task ForUser_ListsThisUsersSinsHere_ByIdAndType()
    {
        var first = await this.Warn();
        var kick = await this.Warn(reason: null);
        await this.Warn(_otherGuild);
        await this.Warn(user: new UserId(101UL));

        (await this.ForUser()).Map(sin => sin.Id).ShouldBe([first, kick]);
        (await this.ForUser(SinType.Kick)).Map(sin => (sin.Id, sin.Reason)).ShouldBe([(kick, Option<ModerationReason>.None)]);
    }

    [Fact]
    public async Task CountsByModerator_CountsThisModeratorsSinsHere_ByType()
    {
        await this.Warn();
        await this.Warn();
        await this.Warn(reason: null);
        await this.Warn(_otherGuild);
        await this.Warn(actor: new ModerationActor.System());

        var rows = (await this._env.Run(Db<DatabaseRuntime>.Query<SinSql.CountRow>(
            SinSql.CountsByModerator(_guild, _moderator)), Token)).ShouldSucceed();

        SinCounts.Of(rows.Map(row => row.ToCount())).ShouldBe(new SinCounts(2, 0, 0, 1));
    }

    // ----- 6.4 Pardon, 6.5 AddReason, 6.6 Forget -----

    [Fact]
    public async Task Pardon_First_ThenAgain_KeepsThePardon_AndAddsAReason()
    {
        var sin = await this.Warn();

        (await this.Pardon(sin, "first", _at.AddHours(1))).ShouldSucceed().ShouldBe(new SinSql.PardonRow(true, true));
        (await this.Pardon(sin, "second", _at.AddHours(2), _otherModerator)).ShouldSucceed()
            .ShouldBe(new SinSql.PardonRow(true, false));

        await using var dbContext = factory.CreateDbContext();
        var pardon = await dbContext.Pardons.SingleAsync(Token);
        (pardon.ModeratorId, pardon.SetAt).ShouldBe((_moderator, _at.AddHours(1)));
        (await dbContext.PardonReasonHistory.CountAsync(Token)).ShouldBe(2);
    }

    [Fact]
    public async Task Pardon_OfAnotherGuildsSin_FindsNothing_AndWritesNothing()
    {
        var sin = await this.Warn(_otherGuild);

        (await this.Pardon(sin, "x", _at)).ShouldSucceed().ShouldBe(new SinSql.PardonRow(false, false));

        await using var dbContext = factory.CreateDbContext();
        (await dbContext.Pardons.CountAsync(Token)).ShouldBe(0);
        (await dbContext.PardonReasonHistory.CountAsync(Token)).ShouldBe(0);
    }

    /// <summary>Two first pardons at once: one pardon, two reasons, and neither fails on the key.</summary>
    [Fact]
    public async Task TwoFirstPardonsAtOnce_LeaveOnePardonAndTwoReasons()
    {
        var sin = await this.Warn();

        var results = await Task.WhenAll(
            this.Pardon(sin, "one", _at.AddHours(1)),
            this.Pardon(sin, "two", _at.AddHours(1).AddMilliseconds(1), _otherModerator));

        results.Select(result => result.ShouldSucceed().First).Count(first => first).ShouldBe(1);
        await using var dbContext = factory.CreateDbContext();
        (await dbContext.Pardons.CountAsync(Token)).ShouldBe(1);
        (await dbContext.PardonReasonHistory.CountAsync(Token)).ShouldBe(2);
    }

    [Fact]
    public async Task AddReason_OfAnotherGuildsSin_FindsNothing()
    {
        var sin = await this.Warn(_otherGuild);

        (await this.Write<bool>(SinSql.AddReason(_guild, sin, new ModerationActor.System(), Reason("x"), _at)))
            .ShouldSucceed().ShouldBeFalse();
    }

    [Fact]
    public async Task Forget_DeletesTheSin_WithItsReasonsPardonsAndPublishedPosts()
    {
        var sin = await this.Warn();
        await this.Pardon(sin, "sorry", _at.AddHours(1)).ShouldSucceed();
        (await this.Write<bool>(PublishSql.Remember(sin, PublishType.Ban, new MessageId(5UL)))).ShouldSucceed();

        (await this._env.Run(Db<DatabaseRuntime>.Execute(SinSql.Forget(_guild, sin)), Token)).ShouldSucceed()
            .ShouldBe(1);

        await using var dbContext = factory.CreateDbContext();
        (await dbContext.Sins.CountAsync(Token), await dbContext.SinReasonHistory.CountAsync(Token),
                await dbContext.Pardons.CountAsync(Token), await dbContext.PardonReasonHistory.CountAsync(Token),
                await dbContext.PublishedMessages.CountAsync(Token))
            .ShouldBe((0, 0, 0, 0, 0));
    }

    [Fact]
    public async Task Forget_OfAnotherGuildsSin_DeletesNothing()
    {
        var sin = await this.Warn(_otherGuild);

        (await this._env.Run(Db<DatabaseRuntime>.Execute(SinSql.Forget(_guild, sin)), Token)).ShouldSucceed()
            .ShouldBe(0);
    }

    // ----- 6.7 PublishSql -----

    [Fact]
    public async Task Remember_InsertsThenReplaces_OneRowPerType()
    {
        var sin = await this.Warn();

        await this.Write<bool>(PublishSql.Remember(sin, PublishType.Ban, new MessageId(5UL))).ShouldSucceed();
        await this.Write<bool>(PublishSql.Remember(sin, PublishType.Ban, new MessageId(6UL))).ShouldSucceed();
        await this.Write<bool>(PublishSql.Remember(sin, PublishType.Unban, new MessageId(7UL))).ShouldSucceed();

        (await this._env.Run(Db<DatabaseRuntime>.QueryOptional<MessageId>(PublishSql.Stored(sin, PublishType.Ban)),
            Token)).ShouldSucceed().ShouldBe(Some(new MessageId(6UL)));
        await using var dbContext = factory.CreateDbContext();
        (await dbContext.PublishedMessages.CountAsync(Token)).ShouldBe(2);
    }

    [Fact]
    public async Task Remember_OfAForgottenSin_WritesNothing()
    {
        (await this.Write<bool>(PublishSql.Remember(new SinId(12345), PublishType.Ban, new MessageId(5UL))))
            .ShouldSucceed().ShouldBeFalse();
    }

    // ----- 6.8 UserInfoSql -----

    [Fact]
    public async Task UserInfo_ReadsTheNewestNames_AndThisGuildsXp()
    {
        await using (var dbContext = factory.CreateDbContext())
        {
            dbContext.UsernameHistory.AddRange(Enumerable.Range(0, 4).Select(i => new UsernameHistory
            {
                UserId = _user, Username = Username.Create($"name{i}"), Timestamp = _at.AddDays(i)
            }));
            dbContext.XpHistory.Add(EarnedXp.Create(PositiveXpAmount.Create(30).ShouldSucceed(), _user, _guild, _at));
            dbContext.XpHistory.Add(EarnedXp.Create(PositiveXpAmount.Create(5).ShouldSucceed(), _user, _otherGuild, _at));
            await dbContext.SaveChangesAsync(Token);
        }

        (await this._env.Run(Db<DatabaseRuntime>.Query<Username>(UserInfoSql.Usernames(_user, 3)), Token))
            .ShouldSucceed().Map(name => name.Value).ShouldBe(["name3", "name2", "name1"]);
        (await this._env.Run(Db<DatabaseRuntime>.QuerySingle<long>(UserInfoSql.TotalXp(_guild, _user)), Token))
            .ShouldSucceed().ShouldBe(30);
        (await this._env.Run(Db<DatabaseRuntime>.QuerySingle<long>(UserInfoSql.TotalXp(_guild, new UserId(5UL))),
            Token)).ShouldSucceed().ShouldBe(0);
    }
}
