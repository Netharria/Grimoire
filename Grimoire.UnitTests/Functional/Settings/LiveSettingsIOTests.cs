// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json;
using Grimoire.Data.Dapper;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Settings;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ZiggyCreatures.Caching.Fusion;
using Row = Grimoire.Functional.Settings.SettingsSql.DocumentRow<Grimoire.Settings.Domain.Documents.ModuleStates>;

namespace Grimoire.UnitTests.Functional.Settings;

/// <summary>
///     The live settings capability over the fake database and a real in-memory FusionCache, configured as production
///     configures it.
/// </summary>
public sealed class LiveSettingsIOTests : IDisposable
{
    private static readonly GuildId _guild = new(10);
    private static readonly ModeratorId _moderator = new(30);
    private static readonly string _key = SettingsCache.Document(SettingsDocument.Modules, _guild);
    private readonly IFusionCache _cache;
    private readonly TestEnv _env = new();
    private readonly RecordingLogger<LiveSettingsIO> _logger = new();

    private readonly ServiceProvider _services;

    public LiveSettingsIOTests()
    {
        var services = new ServiceCollection();
        services
            .AddFusionCache(SettingsCache.Name)
            .WithDefaultEntryOptions(options =>
            {
                options.Duration = SettingsCache.Duration;
                options.IsFailSafeEnabled = true;
                options.FailSafeMaxDuration = SettingsCache.FailSafeMaxDuration;
                options.FailSafeThrottleDuration = TimeSpan.Zero;
            });
        this._services = services.BuildServiceProvider();
        var caches = this._services.GetRequiredService<IFusionCacheProvider>();
        this._cache = caches.GetCache(SettingsCache.Name);
        this.Live = new LiveSettingsIO(
            this._env.Database,
            this._env.Telemetry,
            caches,
            this._logger
        );
    }

    private LiveSettingsIO Live { get; }

    private GrimoireRuntime Runtime => new(this._env.Env with { Settings = this.Live });

    private int Loads =>
        this._env.Journal.Entries.Count(entry => entry == $"db {SettingsSql.LatestDocumentName}");

    private Seq<RecordedSpan> ReadSpans =>
        this._env.Telemetry.Spans.Filter(span => span.Name == "settings Modules.Read");

    /// <summary>What the cache did on each read, from the reads counter.</summary>
    private Seq<object> CacheOutcomes =>
        this
            ._env.Telemetry.Counts.Filter(count => count.Counter == Counter.SettingsReads)
            .Map(count => count.Tags.Find(TelemetryNames.SettingsCache).IfNone("none"));

    private Seq<(Counter Counter, Tags Tags)> StaleCounts =>
        this._env.Telemetry.Counts.Filter(count => count.Counter == Counter.SettingsStale);

    public void Dispose() => this._services.Dispose();

    private async Task<Fin<A>> Run<A>(Eff<GrimoireRuntime, A> effect)
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        return await effect.RunAsync(this.Runtime, linked.Env);
    }

    private Task<Fin<ModuleStates>> Read() =>
        this.Run(Settings<GrimoireRuntime>.Read<ModuleStates>(_guild));

    private Task<Fin<ModuleStates>> ReadInASpan() =>
        this.Run(
            Telemetry<GrimoireRuntime>.Span(
                Operation.Event("probe", None),
                Settings<GrimoireRuntime>.Read<ModuleStates>(_guild)
            )
        );

    private Task<Fin<Write<bool>>> TurnOnLeveling() =>
        this.Run(
            Settings<GrimoireRuntime>.Update<ModuleStates, bool>(_guild, _moderator, modules =>
                Fin.Succ((modules.With(ToggleableModule.Leveling, true), true))
            )
        );

    private static Error Outage() => new Unavailable("down");

    private static Error Unparsable() => Error.New(new JsonException("not a Modules document"));

    [Fact]
    public async Task AMiss_LoadsOnce_AndTheNextReadIsAHit()
    {
        this._env.Database.Returns(
            SettingsSql.LatestDocumentName,
            new Row(3, new Jsonb<ModuleStates>(new ModuleStates { Leveling = true }))
        );

        (await this.Read()).ShouldSucceed().Leveling.ShouldBeTrue();
        (await this.Read()).ShouldSucceed().Leveling.ShouldBeTrue();

        this.Loads.ShouldBe(1);
        this.CacheOutcomes.ShouldBe(["miss", "hit"]);
        this.ReadSpans.Count.ShouldBe(1, "a hit opens no span");
    }

    [Fact]
    public async Task EachRead_IsCountedByDocument()
    {
        this._env.Database.Returns<Row>(SettingsSql.LatestDocumentName);

        await this.Read();

        this._env.Telemetry.Counts.Single(count => count.Counter == Counter.SettingsReads)
            .Tags.Find(TelemetryNames.SettingsDocument)
            .ShouldBe(Some<object>("Modules"));
    }

    [Fact]
    public async Task AMiss_IsAChildSpanOfTheSettingsSpan()
    {
        this._env.Database.Returns<Row>(SettingsSql.LatestDocumentName);

        await this.Read();

        this._env.Telemetry.Single($"db {SettingsSql.LatestDocumentName}")
            .Parent.ShouldBe(Some("settings Modules.Read"));
    }

    [Fact]
    public async Task NothingStored_ReadsAsEmpty_AndIsCached()
    {
        this._env.Database.Returns<Row>(SettingsSql.LatestDocumentName);

        (await this.Read()).ShouldSucceed().ShouldBe(ModuleStates.Empty);
        await this.Read();

        this.Loads.ShouldBe(1);
    }

    [Fact]
    public async Task ColdAndTheDatabaseDown_IsUnavailable_NotADefect()
    {
        this._env.Database.Fails(SettingsSql.LatestDocumentName, Outage());

        (await this.Read()).ShouldFail().ShouldBeOfType<Unavailable>().Message.ShouldBe("down");
    }

    [Fact]
    public async Task ColdAndTheDocumentUnparsable_IsADefect()
    {
        this._env.Database.Fails(SettingsSql.LatestDocumentName, Unparsable());

        (await this.Read()).ShouldFail().IsExceptional.ShouldBeTrue();
    }

    [Fact]
    public async Task ExpiredAndTheDatabaseDown_ServesTheLastGoodValue_AndSaysSo()
    {
        this._env.Database.Returns(
            SettingsSql.LatestDocumentName,
            new Row(1, new Jsonb<ModuleStates>(new ModuleStates { Moderation = true }))
        );
        await this.Read();
        await this._cache.ExpireAsync(_key, token: TestContext.Current.CancellationToken);
        this._env.Database.Fails(SettingsSql.LatestDocumentName, Outage());

        (await this.ReadInASpan()).ShouldSucceed().Moderation.ShouldBeTrue();

        this.CacheOutcomes.Last.ShouldBe(Some<object>("stale"));
        var failSafe = this
            ._env.Telemetry.Single("event probe")
            .Events.Single(e => e.Name == TelemetryNames.FailSafeEvent);
        failSafe.Tags.Find(TelemetryNames.Outcome).ShouldBe(Some<object>("Unavailable"));
        failSafe.Tags.Find(TelemetryNames.SettingsDocument).ShouldBe(Some<object>("Modules"));
        var (_, tags) = this.StaleCounts.ShouldHaveSingleItem();
        tags.Find(TelemetryNames.SettingsDocument).ShouldBe(Some<object>("Modules"));
        tags.Find(TelemetryNames.ErrorType)
            .ShouldBe(Some<object>("Unavailable"), "the load failed: it wasn't slow");
        this._logger.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
    }

    [Fact]
    public async Task ExpiredAndUnparsable_AlsoServesTheLastGoodValue()
    {
        this._env.Database.Returns(
            SettingsSql.LatestDocumentName,
            new Row(1, new Jsonb<ModuleStates>(new ModuleStates { Moderation = true }))
        );
        await this.Read();
        await this._cache.ExpireAsync(_key, token: TestContext.Current.CancellationToken);
        this._env.Database.Fails(SettingsSql.LatestDocumentName, Unparsable());

        (await this.Read()).ShouldSucceed().Moderation.ShouldBeTrue();
        this.CacheOutcomes.Last.ShouldBe(Some<object>("stale"));
        this.StaleCounts.ShouldHaveSingleItem()
            .Tags.Find(TelemetryNames.ErrorType)
            .ShouldBe(Some<object>("Defect"));
        var (level, _, exception) = this._logger.Entries.ShouldHaveSingleItem();
        level.ShouldBe(LogLevel.Error, "a document that doesn't parse is a defect");
        exception.ShouldBeOfType<JsonException>();
    }

    [Fact]
    public async Task AWrite_StoresTheNextVersion_AndCachesIt()
    {
        this._env.Database.Returns(
                SettingsSql.LatestDocumentName,
                new Row(2, new Jsonb<ModuleStates>(new ModuleStates { UserLog = true }))
            )
            .Affects(SettingsSql.InsertNextVersionName, 1);

        (await this.TurnOnLeveling()).ShouldBeSaved().ShouldBeTrue();

        var insert = this._env.Database.Calls.Single(sql =>
            sql.Name == SettingsSql.InsertNextVersionName
        );
        insert
            .Parameters.ShouldNotBeNull()
            .GetType()
            .GetProperty("Expected")!
            .GetValue(insert.Parameters)
            .ShouldBe(2);
        var loadsBefore = this.Loads;
        (await this.Read())
            .ShouldSucceed()
            .ShouldBe(new ModuleStates { UserLog = true, Leveling = true });
        this.Loads.ShouldBe(loadsBefore, "write-through: the read after a write is a hit");
        var write = this._env.Telemetry.Single("settings Modules.Write");
        write.Tagged.Find(TelemetryNames.SettingsWrite).ShouldBe(Some<object>("saved"));
        write.Tagged.Find(TelemetryNames.SettingsAttempts).ShouldBe(Some<object>(1));
    }

    [Fact]
    public async Task AWrite_IsStampedWithTheClocksTimeAndTheModerator()
    {
        this._env.Database.Returns<Row>(SettingsSql.LatestDocumentName)
            .Affects(SettingsSql.InsertNextVersionName, 1);

        await this.TurnOnLeveling();

        var parameters = this
            ._env.Database.Calls.Single(sql => sql.Name == SettingsSql.InsertNextVersionName)
            .Parameters!;
        parameters
            .GetType()
            .GetProperty("SetAt")!
            .GetValue(parameters)
            .ShouldBe(this._env.Clock.Now);
        parameters.GetType().GetProperty("SetBy")!.GetValue(parameters).ShouldBe(_moderator);
    }

    [Fact]
    public async Task AWriteThatChangesNothing_StoresNothing_AndCachesWhatItRead()
    {
        this._env.Database.Returns<Row>(SettingsSql.LatestDocumentName);
        await this.Read();
        this._env.Database.Returns(
            SettingsSql.LatestDocumentName,
            new Row(7, new Jsonb<ModuleStates>(new ModuleStates { Leveling = true }))
        );

        (await this.TurnOnLeveling()).ShouldBeUnchanged();

        this._env.Database.Calls.ShouldNotContain(sql =>
            sql.Name == SettingsSql.InsertNextVersionName
        );
        (await this.Read()).ShouldSucceed().Leveling.ShouldBeTrue();
        this._env.Telemetry.Spans.Last(span => span.Name == "settings Modules.Write")
            .Tagged.Find(TelemetryNames.SettingsWrite)
            .ShouldBe(Some<object>("unchanged"));
    }

    [Fact]
    public async Task ARefusedChange_StoresNothing_AndLeavesTheCacheAlone()
    {
        this._env.Database.Returns<Row>(SettingsSql.LatestDocumentName);
        await this.Read();

        var refused = await this.Run(
            Settings<GrimoireRuntime>.Update<ModuleStates>(_guild, _moderator, _ =>
                Fin.Fail<ModuleStates>(new Invalid("refused"))
            )
        );

        refused.ShouldFail().ShouldBeOfType<Invalid>();
        this._env.Database.Calls.ShouldNotContain(sql =>
            sql.Name == SettingsSql.InsertNextVersionName
        );
        (
            await this._cache.TryGetAsync<StoredDocument<ModuleStates>>(
                _key,
                token: TestContext.Current.CancellationToken
            )
        ).HasValue.ShouldBeTrue();
    }

    [Fact]
    public async Task ALostRace_ReReadsAndReApplies_ToTheNewerVersion()
    {
        var reads = 0;
        this._env.Database.Returns(SettingsSql.LatestDocumentName, _ =>
            reads++ == 0
                ? Seq(new Row(1, new Jsonb<ModuleStates>(ModuleStates.Empty)))
                : Seq(new Row(2, new Jsonb<ModuleStates>(new ModuleStates { AntiSpam = true })))
        );
        var inserts = 0;
        this._env.Database.Affects(SettingsSql.InsertNextVersionName, _ => inserts++ == 0 ? 0 : 1);

        (await this.TurnOnLeveling()).ShouldBeSaved();

        (await this.Read())
            .ShouldSucceed()
            .ShouldBe(new ModuleStates { AntiSpam = true, Leveling = true });
        var span = this._env.Telemetry.Single("settings Modules.Write");
        span.Events.ShouldContain(e => e.Name == TelemetryNames.ConflictEvent);
        span.Tagged.Find(TelemetryNames.SettingsAttempts).ShouldBe(Some<object>(2));
    }

    [Fact]
    public async Task ThreeLostRaces_AreUnavailable()
    {
        this._env.Database.Returns<Row>(SettingsSql.LatestDocumentName)
            .Affects(SettingsSql.InsertNextVersionName, 0);

        (await this.TurnOnLeveling())
            .ShouldFail()
            .ShouldBeOfType<Unavailable>()
            .Message.ShouldBe("The Modules settings kept changing while they were being saved.");
        this._env.Database.Calls.Count(sql => sql.Name == SettingsSql.InsertNextVersionName)
            .ShouldBe(LiveSettingsIO.WriteAttempts);
    }

    [Fact]
    public async Task TheInsert_IsNeverRetried()
    {
        this._env.Database.Returns<Row>(SettingsSql.LatestDocumentName)
            .Fails(SettingsSql.InsertNextVersionName, Outage());

        (await this.TurnOnLeveling()).ShouldFail().ShouldBeOfType<Unavailable>();

        this._env.Database.Calls.Count(sql => sql.Name == SettingsSql.InsertNextVersionName)
            .ShouldBe(1);
    }

    [Fact]
    public async Task AWrite_ReadsTheDatabase_NotTheCache()
    {
        this._env.Database.Returns(
            SettingsSql.LatestDocumentName,
            new Row(1, new Jsonb<ModuleStates>(ModuleStates.Empty))
        );
        await this.Read();
        this._env.Database.Returns(
                SettingsSql.LatestDocumentName,
                new Row(5, new Jsonb<ModuleStates>(new ModuleStates { Commands = true }))
            )
            .Affects(SettingsSql.InsertNextVersionName, 1);

        await this.TurnOnLeveling();

        (await this.Read())
            .ShouldSucceed()
            .ShouldBe(new ModuleStates { Commands = true, Leveling = true });
    }

    [Fact]
    public async Task History_MapsTheRows_AndTheTotal()
    {
        var at = new DateTimeOffset(2026, 11, 19, 9, 0, 0, TimeSpan.Zero);
        this._env.Database.Returns(
            SettingsSql.HistoryName,
            new SettingsSql.HistoryRow<ModuleStates>(
                2,
                new Jsonb<ModuleStates>(new ModuleStates { Leveling = true }),
                new ModeratorId(30),
                at,
                2
            ),
            new SettingsSql.HistoryRow<ModuleStates>(
                1,
                new Jsonb<ModuleStates>(ModuleStates.Empty),
                new ModeratorId(0),
                DateTimeOffset.MinValue,
                2
            )
        );

        var history = (
            await this.Run(Settings<GrimoireRuntime>.History<ModuleStates>(_guild, 11))
        ).ShouldSucceed();

        history.Total.ShouldBe(2);
        history
            .Newest.Map(version => version.Provenance)
            .ShouldBe([new Provenance.SetBy(_moderator, at), new Provenance.Copied()]);
    }

    [Fact]
    public async Task History_OfNothing_IsEmpty()
    {
        this._env.Database.Returns<SettingsSql.HistoryRow<ModuleStates>>(SettingsSql.HistoryName);

        var history = (
            await this.Run(Settings<GrimoireRuntime>.History<ModuleStates>(_guild, 11))
        ).ShouldSucceed();

        history.ShouldBe(new SettingsHistory<ModuleStates>([], 0));
    }

    /// <summary>
    ///     A load that read the old version before a write, and finished after it, leaves the old version in the
    ///     cache; the read sees it is older than the write and loads again, and later reads are hits on the new one.
    /// </summary>
    [Fact]
    public async Task ALoadThatFinishesAfterAWrite_DoesNotHideIt()
    {
        using var loading = new SemaphoreSlim(0);
        using var release = new SemaphoreSlim(0);
        var latest = 0;
        this._env.Database.Returns(SettingsSql.LatestDocumentName, _ =>
            {
                if (Interlocked.Increment(ref latest) == 1)
                {
                    loading.Release();
                    release.Wait(TestContext.Current.CancellationToken);
                }

                return latest <= 2
                    ? Seq(new Row(1, new Jsonb<ModuleStates>(ModuleStates.Empty)))
                    : Seq(
                        new Row(2, new Jsonb<ModuleStates>(new ModuleStates { Leveling = true }))
                    );
            })
            .Affects(SettingsSql.InsertNextVersionName, 1);
        var slowRead = Task.Run(this.Read, TestContext.Current.CancellationToken);
        await loading.WaitAsync(TestContext.Current.CancellationToken);

        (await this.TurnOnLeveling()).ShouldBeSaved();
        release.Release();
        (await slowRead).ShouldSucceed().Leveling.ShouldBeTrue();

        (await this.Read()).ShouldSucceed().Leveling.ShouldBeTrue();
        (await this.Read()).ShouldSucceed().Leveling.ShouldBeTrue();
        this.Loads.ShouldBe(3);
    }

    /// <summary>A cached version older than the one written, however it got there, is read again.</summary>
    [Fact]
    public async Task ACachedVersionOlderThanTheOneWritten_IsReadAgain()
    {
        this._env.Database.Returns(
                SettingsSql.LatestDocumentName,
                new Row(4, new Jsonb<ModuleStates>(ModuleStates.Empty))
            )
            .Affects(SettingsSql.InsertNextVersionName, 1);
        await this.TurnOnLeveling();
        await this._cache.SetAsync(
            _key,
            new StoredDocument<ModuleStates>(4, ModuleStates.Empty),
            token: TestContext.Current.CancellationToken
        );
        this._env.Database.Returns(
            SettingsSql.LatestDocumentName,
            new Row(5, new Jsonb<ModuleStates>(new ModuleStates { Leveling = true }))
        );

        (await this.Read()).ShouldSucceed().Leveling.ShouldBeTrue();
    }

    /// <summary>A database that keeps answering with an older version is read at most three times in all.</summary>
    [Fact]
    public async Task AnOlderVersionThatKeepsComingBack_IsReadAtMostThreeTimes()
    {
        this._env.Database.Returns(
                SettingsSql.LatestDocumentName,
                new Row(4, new Jsonb<ModuleStates>(ModuleStates.Empty))
            )
            .Affects(SettingsSql.InsertNextVersionName, 1);
        await this.TurnOnLeveling();
        await this._cache.SetAsync(
            _key,
            new StoredDocument<ModuleStates>(4, ModuleStates.Empty),
            token: TestContext.Current.CancellationToken
        );
        var loadsBefore = this.Loads;

        (await this.Read()).ShouldSucceed().ShouldBe(ModuleStates.Empty);

        this.Loads.ShouldBe(loadsBefore + LiveSettingsIO.ReadAttempts - 1);
    }
}
