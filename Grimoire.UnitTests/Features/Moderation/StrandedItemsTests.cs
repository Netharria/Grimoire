// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation;

/// <summary>Mutes and locks in a server the bot left: expired at their end, only once Discord says it's gone.</summary>
public sealed class StrandedItemsTests
{
    private static readonly DateTimeOffset _now = TestEnv.Start;
    private readonly TestEnv _env = new();

    public StrandedItemsTests()
    {
        this._env.Database.Returns(
                MuteSql.ExpireStrandedName,
                new MuteSql.StrandedMuteRecord(new SinId(5), new UserId(40), _now.AddHours(-1))
            )
            .Returns(
                LockSql.ExpireStrandedChannelsName,
                new LockSql.StrandedLockRecord(new ChannelId(70), _now.AddMinutes(-3))
            )
            .Returns(
                LockSql.ExpireStrandedThreadsName,
                new LockSql.StrandedLockRecord(new ChannelId(71), _now.AddMinutes(-2))
            );
    }

    private Seq<string> Writes => this._env.Database.Calls.Map(call => call.Name);

    private Task<Fin<Unit>> Expire() =>
        this._env.Run(
            Telemetry<GrimoireRuntime>.Span(
                Operation.WorkerItem("StrandedItemsService", "stranded 10"),
                StrandedItems<GrimoireRuntime>.Expire(Guild, _now)
            )
        );

    [Fact]
    public async Task A_server_Discord_no_longer_has_expires_every_item_in_one_transaction()
    {
        await this.Expire().ShouldSucceed();

        this.Writes.ShouldBe([
            MuteSql.ExpireStrandedName,
            LockSql.ExpireStrandedChannelsName,
            LockSql.ExpireStrandedThreadsName,
        ]);
        this._env.Journal.Entries.ShouldContain("begin");
        this._env.Journal.Entries.ShouldContain("commit");
        this._env.Log.Entries.Count.ShouldBe(3);
        this._env.Telemetry.Spans.Last()
            .Tagged.Items.Find(tag => tag.Name == ModerationTelemetry.StrandedExpired)
            .Map(tag => tag.Value)
            .ShouldBe(Some((object)3));
    }

    [Fact]
    public async Task Each_expiry_is_counted_as_left_server()
    {
        await this.Expire().ShouldSucceed();

        this._env.Telemetry.Counts.Filter(count => count.Counter == Counter.MuteTransitions)
            .ShouldHaveSingleItem()
            .Tags.Find(MuteTelemetry.MuteVia)
            .ShouldBe(Some((object)"left_server"));
        this._env.Telemetry.Counts.Filter(count => count.Counter == Counter.LockTransitions)
            .Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_server_the_bot_is_back_in_changes_nothing()
    {
        this._env.Discord.Has(new GuildSnapshot(Guild, GuildName, Owner));

        await this.Expire().ShouldSucceed();

        this._env.Database.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_outage_at_the_guild_lookup_fails_the_item_and_changes_nothing()
    {
        this._env.Discord.Fails("Discord.GetGuild", FakeDiscord.Outage());

        (await this.Expire()).ShouldFail().ShouldBeOfType<Unavailable>();
        this._env.Database.Calls.ShouldBeEmpty();
    }

    [Fact]
    public void The_mute_and_channel_lock_expire_with_BotRemoved_and_the_thread_lock_with_none()
    {
        MuteSql.ExpireStranded(Guild, _now).Text.ShouldContain("\"LastFailure\" = 'BotRemoved'");
        LockSql
            .ExpireStrandedChannels(Guild, _now)
            .Text.ShouldContain("\"LastFailure\" = 'BotRemoved'");
        LockSql.ExpireStrandedThreads(Guild, _now).Text.ShouldContain("\"LastFailure\" = NULL");
    }
}

/// <summary>The worker's tick: the download gate and one item per stranded server.</summary>
public sealed class StrandedItemsServiceTests
{
    private readonly TestEnv _env = new();

    private Task Tick() =>
        new StrandedItemsService(this._env.Env).RunTickAsync(CancellationToken.None);

    [Fact]
    public async Task Before_the_guild_download_nothing_is_read()
    {
        this._env.Discord.Downloaded = false;
        this._env.Discord.Guilds = Seq(Guild);

        await this.Tick();

        this._env.Database.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task With_no_server_joined_nothing_is_read()
    {
        this._env.Discord.Guilds = Seq<GuildId>();

        await this.Tick();

        this._env.Database.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_server_with_mutes_and_locks_is_one_item()
    {
        var left = new GuildId(99);
        this._env.Discord.Guilds = Seq(Guild);
        this._env.Database.Returns(
                MuteSql.StrandedGuildsName,
                new StrandedGuildRecord(new GuildId(99))
            )
            .Returns(LockSql.StrandedGuildsName, new StrandedGuildRecord(new GuildId(99)))
            .Returns<MuteSql.StrandedMuteRecord>(MuteSql.ExpireStrandedName)
            .Returns<LockSql.StrandedLockRecord>(LockSql.ExpireStrandedChannelsName)
            .Returns<LockSql.StrandedLockRecord>(LockSql.ExpireStrandedThreadsName);

        await this.Tick();

        this._env.Telemetry.Spans.Filter(span => span.Operation.Kind == OperationKind.WorkerItem)
            .ShouldHaveSingleItem()
            .Operation.Tags.Items.ShouldContain(tag => Equals(tag.Value, $"stranded {left.Value}"));
    }
}

/// <summary>The bot is invited back: one setup problem lists what ended while it was away.</summary>
public sealed class StrandedItemsRejoinTests
{
    private readonly TestEnv _env = new();

    private Task<Fin<Unit>> Rejoin() =>
        this._env.Run(StrandedItemsRejoin<GrimoireRuntime>.Run(Guild));

    [Fact]
    public async Task Mutes_and_locks_that_ended_while_away_are_one_issue()
    {
        this._env.Database.Returns(
                MuteSql.BotRemovedSinceName,
                new MuteSql.StrandedMuteRecord(new SinId(5), new UserId(40), At),
                new MuteSql.StrandedMuteRecord(new SinId(6), new UserId(40), At)
            )
            .Returns(
                LockSql.ChannelsBotRemovedSinceName,
                new LockSql.StrandedLockRecord(new ChannelId(70), At)
            );

        await this.Rejoin().ShouldSucceed();

        var issue = this._env.GuildIssues.Reported.ShouldHaveSingleItem();
        issue.ShouldBe(
            GuildIssueCatalog.ItemsEndedWhileAway(Guild, [new UserId(40)], [new ChannelId(70)])
        );
        this._env.Database.Calls.Head.Map(call => call.Name)
            .ShouldBe(Some(MuteSql.BotRemovedSinceName));
    }

    [Fact]
    public async Task Nothing_ended_while_away_raises_nothing()
    {
        this._env.Database.Returns<MuteSql.StrandedMuteRecord>(MuteSql.BotRemovedSinceName)
            .Returns<LockSql.StrandedLockRecord>(LockSql.ChannelsBotRemovedSinceName);

        await this.Rejoin().ShouldSucceed();

        this._env.GuildIssues.Reported.ShouldBeEmpty();
    }

    [Fact]
    public async Task Both_reads_look_back_thirty_days()
    {
        this._env.Database.Returns<MuteSql.StrandedMuteRecord>(MuteSql.BotRemovedSinceName)
            .Returns<LockSql.StrandedLockRecord>(LockSql.ChannelsBotRemovedSinceName);

        await this.Rejoin().ShouldSucceed();

        this._env.Database.Calls.Map(call => ModerationFixture.Value(call.Parameters!, "Since"))
            .ShouldBe([TestEnv.Start.AddDays(-30), TestEnv.Start.AddDays(-30)]);
    }

    [Fact]
    public async Task Only_a_mute_is_still_an_issue()
    {
        this._env.Database.Returns(
                MuteSql.BotRemovedSinceName,
                new MuteSql.StrandedMuteRecord(new SinId(5), new UserId(40), At)
            )
            .Returns<LockSql.StrandedLockRecord>(LockSql.ChannelsBotRemovedSinceName);

        await this.Rejoin().ShouldSucceed();

        this._env.GuildIssues.Reported.ShouldBe([
            GuildIssueCatalog.ItemsEndedWhileAway(Guild, [new UserId(40)], []),
        ]);
    }

    [Fact]
    public async Task Only_a_lock_is_still_an_issue()
    {
        this._env.Database.Returns<MuteSql.StrandedMuteRecord>(MuteSql.BotRemovedSinceName)
            .Returns(
                LockSql.ChannelsBotRemovedSinceName,
                new LockSql.StrandedLockRecord(new ChannelId(70), At)
            );

        await this.Rejoin().ShouldSucceed();

        this._env.GuildIssues.Reported.ShouldBe([
            GuildIssueCatalog.ItemsEndedWhileAway(Guild, [], [new ChannelId(70)]),
        ]);
    }
}
