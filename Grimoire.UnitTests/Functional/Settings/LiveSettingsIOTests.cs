// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json;
using Grimoire.Data.Dapper;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Settings;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Helpers;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ZiggyCreatures.Caching.Fusion;
using Row = Grimoire.Functional.Settings.SettingsSql.DocumentRow<Grimoire.Settings.Domain.Documents.ModuleStates>;

namespace Grimoire.UnitTests.Functional.Settings;

/// <summary>
///     The live settings capability over the fake database and a real in-memory FusionCache, configured as production
///     configures it (spec 3.1, section 8).
/// </summary>
public sealed class LiveSettingsIOTests : IDisposable
{
    private static readonly GuildId Guild = new(10);
    private static readonly ModeratorId Moderator = new(30);
    private static readonly string Key = SettingsCache.Document(SettingsDocument.Modules, Guild);

    private readonly ServiceProvider _services;
    private readonly TestEnv _env = new();
    private readonly IFusionCache _cache;
    private readonly RecordingLogger<LiveSettingsIO> _logger = new();

    public LiveSettingsIOTests()
    {
        var services = new ServiceCollection();
        services.AddFusionCache(SettingsCache.Name).WithDefaultEntryOptions(options =>
        {
            options.Duration = SettingsCache.Duration;
            options.IsFailSafeEnabled = true;
            options.FailSafeMaxDuration = SettingsCache.FailSafeMaxDuration;
            options.FailSafeThrottleDuration = TimeSpan.Zero;
        });
        this._services = services.BuildServiceProvider();
        var caches = this._services.GetRequiredService<IFusionCacheProvider>();
        this._cache = caches.GetCache(SettingsCache.Name);
        this.Live = new LiveSettingsIO(this._env.Database, this._env.Telemetry, caches, this._logger);
    }

    private LiveSettingsIO Live { get; }

    private GrimoireRuntime Runtime => new(this._env.Env with { Settings = this.Live });

    public void Dispose() => this._services.Dispose();

    private async Task<Fin<A>> Run<A>(Eff<GrimoireRuntime, A> effect)
    {
        using var envIO = EnvIO.New();
        return await effect.RunAsync(this.Runtime, envIO);
    }

    private Task<Fin<ModuleStates>> Read() => this.Run(Settings<GrimoireRuntime>.Read<ModuleStates>(Guild));

    private Task<Fin<Write<bool>>> TurnOnLeveling() =>
        this.Run(Settings<GrimoireRuntime>.Update<ModuleStates, bool>(Guild, Moderator,
            modules => modules.With(Module.Leveling, true).Map(updated => (updated, true))));

    private int Loads => this._env.Journal.Entries.Count(entry => entry == $"db {SettingsSql.LatestDocumentName}");

    private RecordedSpan ReadSpan => this._env.Telemetry.Spans.Last(span => span.Name == "settings Modules.Read");

    private static Error Outage() => new Unavailable("down");

    private static Error Unparsable() => Error.New(new JsonException("not a Modules document"));

    // ── Reads ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AMiss_LoadsOnce_AndTheNextReadIsAHit()
    {
        this._env.Database.Returns(SettingsSql.LatestDocumentName,
            new Row(3, new Jsonb<ModuleStates>(new ModuleStates { Leveling = true })));

        (await this.Read()).ShouldSucceed().Leveling.ShouldBeTrue();
        this.ReadSpan.Tagged.Find(TelemetryNames.SettingsCache).ShouldBe(Some<object>("miss"));
        (await this.Read()).ShouldSucceed().Leveling.ShouldBeTrue();

        this.Loads.ShouldBe(1);
        this.ReadSpan.Tagged.Find(TelemetryNames.SettingsCache).ShouldBe(Some<object>("hit"));
    }

    [Fact]
    public async Task AMiss_IsAChildSpanOfTheSettingsSpan()
    {
        this._env.Database.Returns<Row>(SettingsSql.LatestDocumentName);

        await this.Read();

        this._env.Telemetry.Single($"db {SettingsSql.LatestDocumentName}").Parent
            .ShouldBe(Some("settings Modules.Read"));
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
        this._env.Database.Returns(SettingsSql.LatestDocumentName,
            new Row(1, new Jsonb<ModuleStates>(new ModuleStates { Moderation = true })));
        await this.Read();
        await this._cache.ExpireAsync(Key, token: TestContext.Current.CancellationToken);
        this._env.Database.Fails(SettingsSql.LatestDocumentName, Outage());

        (await this.Read()).ShouldSucceed().Moderation.ShouldBeTrue();

        var span = this.ReadSpan;
        span.Tagged.Find(TelemetryNames.SettingsCache).ShouldBe(Some<object>("stale"));
        span.Events.ShouldContain(e => e.Name == TelemetryNames.FailSafeEvent);
        span.Events.Single(e => e.Name == TelemetryNames.FailSafeEvent).Tags.Find(TelemetryNames.Outcome)
            .ShouldBe(Some<object>("Unavailable"));
        var (counter, tags) = this._env.Telemetry.Counts.ShouldHaveSingleItem();
        counter.ShouldBe(Counter.SettingsStale);
        tags.Find(TelemetryNames.SettingsDocument).ShouldBe(Some<object>("Modules"));
        tags.Find(TelemetryNames.ErrorType).ShouldBe(Some<object>("Unavailable"), "the load failed: it wasn't slow");
        this._logger.Entries.ShouldHaveSingleItem().Level.ShouldBe(Microsoft.Extensions.Logging.LogLevel.Warning);
    }

    [Fact]
    public async Task ExpiredAndUnparsable_AlsoServesTheLastGoodValue()
    {
        this._env.Database.Returns(SettingsSql.LatestDocumentName,
            new Row(1, new Jsonb<ModuleStates>(new ModuleStates { Moderation = true })));
        await this.Read();
        await this._cache.ExpireAsync(Key, token: TestContext.Current.CancellationToken);
        this._env.Database.Fails(SettingsSql.LatestDocumentName, Unparsable());

        (await this.Read()).ShouldSucceed().Moderation.ShouldBeTrue();
        this.ReadSpan.Tagged.Find(TelemetryNames.SettingsCache).ShouldBe(Some<object>("stale"));
        this._env.Telemetry.Counts.ShouldHaveSingleItem().Tags.Find(TelemetryNames.ErrorType)
            .ShouldBe(Some<object>("Defect"));
        var (level, _, exception) = this._logger.Entries.ShouldHaveSingleItem();
        level.ShouldBe(Microsoft.Extensions.Logging.LogLevel.Error, "a document that doesn't parse is a defect");
        exception.ShouldBeOfType<JsonException>();
    }

    // ── Writes ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AWrite_StoresTheNextVersion_AndCachesIt()
    {
        this._env.Database
            .Returns(SettingsSql.LatestDocumentName, new Row(2, new Jsonb<ModuleStates>(new ModuleStates { UserLog = true })))
            .Affects(SettingsSql.InsertNextVersionName, 1);

        (await this.TurnOnLeveling()).ShouldBeSaved().ShouldBeTrue();

        var insert = this._env.Database.Calls.Single(sql => sql.Name == SettingsSql.InsertNextVersionName);
        insert.Parameters.ShouldNotBeNull().GetType().GetProperty("Expected")!.GetValue(insert.Parameters).ShouldBe(2);
        var loadsBefore = this.Loads;
        (await this.Read()).ShouldSucceed().ShouldBe(new ModuleStates { UserLog = true, Leveling = true });
        this.Loads.ShouldBe(loadsBefore, "write-through: the read after a write is a hit");
        var write = this._env.Telemetry.Single("settings Modules.Write");
        write.Tagged.Find(TelemetryNames.SettingsWrite).ShouldBe(Some<object>("saved"));
        write.Tagged.Find(TelemetryNames.SettingsAttempts).ShouldBe(Some<object>(1));
    }

    [Fact]
    public async Task AWrite_IsStampedWithTheClocksTimeAndTheModerator()
    {
        this._env.Database.Returns<Row>(SettingsSql.LatestDocumentName).Affects(SettingsSql.InsertNextVersionName, 1);

        await this.TurnOnLeveling();

        var parameters = this._env.Database.Calls.Single(sql => sql.Name == SettingsSql.InsertNextVersionName).Parameters!;
        parameters.GetType().GetProperty("SetAt")!.GetValue(parameters).ShouldBe(this._env.Clock.Now);
        parameters.GetType().GetProperty("SetBy")!.GetValue(parameters).ShouldBe(Moderator);
    }

    [Fact]
    public async Task AWriteThatChangesNothing_StoresNothing_AndCachesWhatItRead()
    {
        // KI-103's rule: an unchanged write still refreshes the entry, so a direct SQL edit is picked up.
        this._env.Database.Returns<Row>(SettingsSql.LatestDocumentName);
        await this.Read();
        this._env.Database.Returns(SettingsSql.LatestDocumentName,
            new Row(7, new Jsonb<ModuleStates>(new ModuleStates { Leveling = true })));

        (await this.TurnOnLeveling()).ShouldBeUnchanged();

        this._env.Database.Calls.ShouldNotContain(sql => sql.Name == SettingsSql.InsertNextVersionName);
        (await this.Read()).ShouldSucceed().Leveling.ShouldBeTrue();
        this._env.Telemetry.Spans.Last(span => span.Name == "settings Modules.Write").Tagged
            .Find(TelemetryNames.SettingsWrite).ShouldBe(Some<object>("unchanged"));
    }

    [Fact]
    public async Task ARefusedChange_StoresNothing_AndLeavesTheCacheAlone()
    {
        this._env.Database.Returns<Row>(SettingsSql.LatestDocumentName);
        await this.Read();

        var refused = await this.Run(Settings<GrimoireRuntime>.Update<ModuleStates>(Guild, Moderator,
            modules => modules.With(Module.General, false)));

        refused.ShouldFail().ShouldBeOfType<Invalid>();
        this._env.Database.Calls.ShouldNotContain(sql => sql.Name == SettingsSql.InsertNextVersionName);
        (await this._cache.TryGetAsync<ModuleStates>(Key, token: TestContext.Current.CancellationToken)).HasValue.ShouldBeTrue();
    }

    [Fact]
    public async Task ALostRace_ReReadsAndReApplies_ToTheNewerVersion()
    {
        var reads = 0;
        this._env.Database
            .Returns(SettingsSql.LatestDocumentName, _ => reads++ == 0
                ? Seq(new Row(1, new Jsonb<ModuleStates>(ModuleStates.Empty)))
                : Seq(new Row(2, new Jsonb<ModuleStates>(new ModuleStates { AntiSpam = true }))));
        var inserts = 0;
        this._env.Database.Affects(SettingsSql.InsertNextVersionName, _ => inserts++ == 0 ? 0 : 1);

        (await this.TurnOnLeveling()).ShouldBeSaved();

        (await this.Read()).ShouldSucceed().ShouldBe(new ModuleStates { AntiSpam = true, Leveling = true });
        var span = this._env.Telemetry.Single("settings Modules.Write");
        span.Events.ShouldContain(e => e.Name == TelemetryNames.ConflictEvent);
        span.Tagged.Find(TelemetryNames.SettingsAttempts).ShouldBe(Some<object>(2));
    }

    [Fact]
    public async Task ThreeLostRaces_AreUnavailable()
    {
        this._env.Database.Returns<Row>(SettingsSql.LatestDocumentName).Affects(SettingsSql.InsertNextVersionName, 0);

        (await this.TurnOnLeveling()).ShouldFail().ShouldBeOfType<Unavailable>().Message
            .ShouldBe("The Modules settings kept changing while they were being saved.");
        this._env.Database.Calls.Count(sql => sql.Name == SettingsSql.InsertNextVersionName)
            .ShouldBe(LiveSettingsIO.WriteAttempts);
    }

    [Fact]
    public async Task TheInsert_IsNeverRetried()
    {
        this._env.Database.Returns<Row>(SettingsSql.LatestDocumentName)
            .Fails(SettingsSql.InsertNextVersionName, Outage());

        (await this.TurnOnLeveling()).ShouldFail().ShouldBeOfType<Unavailable>();

        this._env.Database.Calls.Count(sql => sql.Name == SettingsSql.InsertNextVersionName).ShouldBe(1);
    }

    [Fact]
    public async Task AWrite_ReadsTheDatabase_NotTheCache()
    {
        this._env.Database.Returns(SettingsSql.LatestDocumentName,
            new Row(1, new Jsonb<ModuleStates>(ModuleStates.Empty)));
        await this.Read();
        this._env.Database.Returns(SettingsSql.LatestDocumentName,
                new Row(5, new Jsonb<ModuleStates>(new ModuleStates { Commands = true })))
            .Affects(SettingsSql.InsertNextVersionName, 1);

        await this.TurnOnLeveling();

        (await this.Read()).ShouldSucceed().ShouldBe(new ModuleStates { Commands = true, Leveling = true });
    }

    // ── History ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task History_MapsTheRows_AndTheTotal()
    {
        var at = new DateTimeOffset(2026, 11, 19, 9, 0, 0, TimeSpan.Zero);
        this._env.Database.Returns(SettingsSql.HistoryName,
            new SettingsSql.HistoryRow<ModuleStates>(2, new Jsonb<ModuleStates>(new ModuleStates { Leveling = true }),
                30, at, 2),
            new SettingsSql.HistoryRow<ModuleStates>(1, new Jsonb<ModuleStates>(ModuleStates.Empty), 0,
                DateTimeOffset.MinValue, 2));

        var history = (await this.Run(Settings<GrimoireRuntime>.History<ModuleStates>(Guild, 11))).ShouldSucceed();

        history.Total.ShouldBe(2);
        history.Newest.Map(version => version.Provenance).ShouldBe(
            [new Provenance.SetBy(Moderator, at), new Provenance.Copied()]);
    }

    [Fact]
    public async Task History_OfNothing_IsEmpty()
    {
        this._env.Database.Returns<SettingsSql.HistoryRow<ModuleStates>>(SettingsSql.HistoryName);

        var history = (await this.Run(Settings<GrimoireRuntime>.History<ModuleStates>(Guild, 11))).ShouldSucceed();

        history.ShouldBe(new SettingsHistory<ModuleStates>([], 0));
    }
}
