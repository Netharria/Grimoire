---
paths:
  - "Grimoire.UnitTests/**"
  - "Grimoire.IntegrationTests/**"
---

# Testing

Two projects, split by what a test touches:

- **Unit** (`Grimoire.UnitTests`): logic that runs in-process with nothing outside it. This is where core logic tests
  go, and the only project Stryker mutates against.
- **Integration** (`Grimoire.IntegrationTests`): anything that needs Postgres or the fake-Discord harness. One
  Postgres container serves the run (`TestPostgres`); each collection gets its own copy of the migrated database and
  resets it with Respawn between tests. A class joins the collection for its area (`TestCollections`: Moderation,
  Logging, Leveling, …, or `"Settings collection"` for the settings layer), and the collections run side by side. A
  test that measures real time, or whose bot adds commands (`unregisteredCommands`), goes in `TestCollections.Serial`,
  which runs alone. Harness tests start the real host through `GrimoireTestBot`.
- To assert that something didn't happen, call `GrimoireTestBot.SettleAsync()` (or `SentAfterSettlingAsync`,
  `AfterSettlingAsync`) and check once: it waits until every event sent so far is handled and the bot is idle. Never
  wait a fixed time for it. Wait for something that should happen with `Rest.WaitForRequestAsync` or
  `GrimoireTestBot.EventuallyAsync`.

Effects are unit-tested against the fake runtime in `Grimoire.UnitTests/Functional/Fakes` (`TestEnv`): the production
runtime records built from recording fakes, each of which can be told to fail. `FakeDatabase` answers by statement
name (`Returns`, `Affects`, `Fails`). `FakeDiscord` is a small in-memory guild (`Has(snapshot)`; anything it doesn't
hold is `NotFound`; `Fails(operation, error)`, with `FakeDiscord.Outage()` and `FakeDiscord.MissingPermission(…)`),
and `FakeGuildIssues` records guild issue reports. `FakeSettings` holds settings documents as records with versions
(`Has(guild, document)`, `Fails<T>(error)`, `Versions<T>(guild)`), and `BridgeModules.Create()` builds a
`SettingsModule` over it for the bridge's rule tests. `FakeTelemetry` records spans (with their parents), events and
counters in its own lists, not the `Journal`. `FakePluralKitIO` answers for the messages it `Knows` and can
`Fail`; the integration tests' `FakePluralKit` stands behind the real HttpClient. Integration tests drive an `EffectBackgroundService` with
`GrimoireTestBot.RunEffectTickAsync<T>()`. Telemetry tests export the host's spans to an in-memory exporter and pick
them by trace id: other test hosts share the `Grimoire` source. SQL tests run the production `Sql` values through `DatabaseTestEnv`
(`Grimoire.IntegrationTests/Database/Dapper`), which sends every `Sql.Read` to a read-only connection.

Integration tests never use `GrimoireDbContext`, `SettingsDbContext` or `SettingsModule` (the project has no EF global
using; only the migration tests and `PooledContextTests` import EF). A test seeds and checks rows, in this order of
preference: with the production statement the feature uses (`SinSql`, `MuteSql`, `LockSql`, `XpSql`, `UserLogSql`,
`MessageLogSql`, `CustomCommandSql`, `SettingsSql`); settings through `ISettingsIO`, in harness tests with
`GrimoireTestBot`'s helpers (`UpdateSettingAsync`, `ReadSettingAsync`, `SetLogChannelAsync`, `SetMuteRoleAsync`, the
area's own such as `AddRewardAsync`); and only for what no statement does (a "nothing was written" count, a history
table only a feature fills, a state no statement makes, an aged row) with the area's rows file: `ModerationRows`,
`LoggingRows`, `LevelingRows`, `CustomCommandRows`, `SharedRows`, `SettingsRows`. Each holds `Sql` values and
extensions on `DatabaseTestEnv`, run through `database.Rows` (the fixture's `DatabaseTestEnv`). Tests never write SQL
inline.

Shared helpers (`FinShouldExtensions`, `AlertTestHelpers`) live in the unit project under the `Grimoire.TestShared`
namespace and are linked into the integration project as files. Assert a failure by its case and message:
`result.ShouldFail().ShouldBeOfType<Invalid>().Message.ShouldBe(...)`; a settings write with `ShouldBeSaved()` or
`ShouldBeUnchanged()`.

Test code must not write to the console: the bot's logs go to the test output through `TestOutputSink`. Console
writes captured by xunit deadlocked under vstest and Stryker (see `docs/langext-migration/specs/0.4-test-project-split.md`).

A test runs an effect against xunit's token through `LinkedEnvIO.To(TestContext.Current.CancellationToken)` and
`linked.Env`, never `EnvIO.New(token: …)`, which is what Rider offers for xUnit1051: in language-ext beta-78,
disposing that `EnvIO` while the token is being cancelled throws (spec 3.1,
`Grimoire.Domain/LinkedEnvIO.cs`).
