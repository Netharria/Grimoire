# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Documentation

[`docs/README.md`](docs/README.md) lists the current source for each topic. Work on the language-ext migration
follows [`docs/langext-migration/plan.md`](docs/langext-migration/plan.md): each section gets a design spec in
`docs/langext-migration/specs/`, reviewed by the owner, before its code.

## Project Overview

Grimoire is a Discord bot written in C# 15 (.NET 11) using the DSharpPlus library. It provides moderation, logging, leveling, custom commands, and community management features for Discord servers.

## Commands

```bash
# Build
dotnet build

# Run (requires appsettings configuration)
dotnet run --project Grimoire

# Unit tests: fast, no Docker. Run after every change.
dotnet test --project Grimoire.UnitTests

# Integration tests: Postgres via Testcontainers and the fake-Discord harness (needs Docker). Run before committing.
dotnet test --project Grimoire.IntegrationTests

# All tests
dotnet test --solution Grimoire.sln

# A specific test
dotnet test --project Grimoire.UnitTests --filter "FullyQualifiedName~TestClassName.TestMethodName"

# Mutation testing (unit tests only; config in stryker-config.json, projects in Grimoire.Mutation.sln, which must list
# every production project too)
dotnet stryker --since:main     # only code changed since main
dotnet stryker                  # everything

# Docker (full stack with PostgreSQL + pgAdmin)
docker-compose up -d

# EF migrations (run from repo root): one chain for both schemas, in Grimoire.Migrations (spec 2.0). The design-time
# host needs ConnectionStrings__Grimoire set, even for commands that don't connect.
dotnet ef migrations add <MigrationName> --context GrimoireMigrationsDbContext --project Grimoire.Migrations --startup-project Grimoire
dotnet ef database update --context GrimoireMigrationsDbContext --project Grimoire.Migrations --startup-project Grimoire
# database update from the command line doesn't use startup's 30-minute timeout: add "Command Timeout=1800" to the
# connection string for a large database (spec 2.1, OQ-4).
```

## Solution Structure

Seven projects in the solution:

- **Grimoire** — Main executable. Discord bot entry point, all slash command handlers, event listeners, and background services.
- **Grimoire.Data** — EF Core infrastructure: `GrimoireDbContext` and its entity configurations (the model is built by
  `GrimoireModel.Configure`, which the migrations context calls too). No migrations: see Grimoire.Migrations. Ids are
  `bigint` by convention (`Conventions/StronglyTypedIdConventions.cs`, linked into Settings and Migrations). The legacy
  tables from `main` are outside the model and stay in the database until P-7 (spec 2.3). Also the Dapper type
  handlers (`Dapper/DapperTypeHandlers.cs`), which use the domain's internal `FromDatabase` factories.
- **Grimoire.Domain** — Domain models only. Entity definitions, strongly-typed IDs, and the error cases (`Invalid`,
  `NotFound`, `Forbidden`, `Unavailable`, in `Errors.cs`). References `LanguageExt.Core` (pinned, `5.0.0-beta-78`):
  results are `Fin<T>`, input checks `Validation<Error, T>`, absent values `Option<T>`. `Migration/` holds the
  temporary, `[Obsolete]` bridge for `Task<Fin<T>>` chains (spec 1.1). Has `InternalsVisibleTo("Grimoire.Data")` so EF
  value converters can use `internal` factory methods (`FromDatabase`, `ParseFromDatabase`).
- **Grimoire.Settings** — Separate DbContext (`SettingsDbContext`, model built by `SettingsModel.Configure`) for
  per-guild settings, in the `Settings` schema (ids `bigint`). Guild settings are versioned JSON documents, one per
  module plus `Modules` for the on/off flags (`Domain/Documents`, C13), and the settings collections (rewards, XP
  exclusions, the two channel override lists, the diagnostics ignores) are documents too (C14, spec 2.5); mutes and locks are one state row each
  (`ItemState`, TD-1), mapped from internal rows in `Rows/` (spec 2.2). The documents are read and written through
  `ISettingsIO` (`Services/ISettingsIO.cs`; live implementation `LiveSettingsIO` in `Grimoire/Functional/Settings`,
  over Dapper), cached in the named FusionCache `Settings` (spec 3.1). `SettingsModule` is the bridge for unported
  callers: its document methods are one-liners over `ISettingsIO`, and its mutes and locks stay on EF until 3.4/3.5.
- **Grimoire.Migrations** — Migrations only (spec 2.0): `GrimoireMigrationsDbContext`, whose model is both runtime
  models together, holds the one ordered chain for both schemas and the one snapshot. Startup applies it through
  `MigrationRunner`. Never queried; the runtime contexts have no migrations of their own (a unit test checks).
- **Grimoire.UnitTests** — xUnit v3 tests of pure logic: domain types, settings domain, embed builders, decisions. No Docker,
  no network; Testcontainers and Respawn are deliberately not referenced, so a database test here doesn't compile.
- **Grimoire.IntegrationTests** — xUnit v3 tests against real Postgres (Testcontainers, Respawn) and the fake-Discord
  harness (fake gateway and REST around the real host). `Database/` holds SQL/settings tests; the other folders are
  harness tests by feature area.

## Feature Organization

Inside `Grimoire/Features/`, features are organized into modules:

- `CustomCommands/` — User-created text commands
- `Leveling/` — XP system, leaderboards, rewards
- `Logging/` — Message logs, user logs (avatar/username/nickname changes) and their settings
- `Moderation/` — Bans, kicks, mutes, channel locks, warnings, sins, publishing, Moderation's diagnostics checks,
  spam filter
- `LogCleanup/` — Background cleanup of old log entries
- `Shared/` — Cross-cutting concerns: the command error handler, alerts, guild issues, gateway health, PluralKit,
  guild sync and invites, shared commands (modules, purge, user info), and `/Diagnostics` (spec 3.8: the report
  joined from each module's checks, remedies, the ignore list)

General helpers live outside `Features/`, in `Grimoire/Extensions`, `Grimoire/Utilities` and
`Grimoire/DatabaseQueryHelpers`. The language-ext runtime (capabilities, runtimes, effects, boundaries, workers) is in
`Grimoire/Functional/`, described in [`docs/architecture.md`](docs/architecture.md).

## Key Architectural Patterns

- **DSharpPlus.Commands**: commands are plain classes with `[Command]` methods, gated by check attributes such as
  `[RequireGuild]` and `[RequireModuleEnabled]`. Most commands work both as slash commands and as `!` text commands.
  Event handlers implement `IEventHandler<TEventArgs>`. Grimoire is on a DSharpPlus 5 nightly (`5.0.0-nightly-02614`).
- **EF Core with PostgreSQL**: two runtime DbContexts, `GrimoireDbContext` for main data and `SettingsDbContext` for
  guild settings, and one migrations-only `GrimoireMigrationsDbContext` that migrates both schemas as one chain (spec
  2.0). Change a model's configuration, then add the migration to `Grimoire.Migrations`; `MigrationModelTests` fails
  if the runtime models and the migrations model drift apart. All of them run over the one `NpgsqlDataSource` the host
  registers, which Dapper shares (one connection pool). The language-ext migration (`docs/langext-migration/plan.md`) moves runtime
  queries to Dapper and keeps EF Core for migrations only.
- **Data access (section 1.3)**: ported code reads and writes through `Db<RT>` with `Sql.Read`/`Sql.Write` values
  built by pure functions in the feature's SQL module. Only reads are retried; a transaction's body is `IO`, so no
  Discord call runs inside it. Never catch a constraint exception: write the race into the statement (`ON CONFLICT`).
  Ids are sent as `bigint`; enums are passed as `ToString()`, except `Sins."SinType"`, an `integer`. A write that
  returns a row (`INSERT … RETURNING`) runs through `Db<RT>.WriteReturning`, never `QuerySingle`. A sin is recorded
  as a `NewSin` through `SinSql.Insert` (DD-4, spec 3.2), and read as a `SinRecord` through `SinSql.Find`/`ForUser`;
  where it stands (active, lapsed, pardoned) comes only from `SinStanding.Of` (DD-1, spec 3.6), never from SQL. A
  write that must find its parent row selects it `FOR KEY SHARE` in a CTE and reports whether it was found. An outbox item's retries (mutes since spec 3.4: `Attempts`,
  `NextAttemptAt`, `LastFailure`) are columns on its row, never worker memory. See `docs/architecture.md` section 5.
- **Boundaries (language-ext migration, section 1.2)**: ported code returns an `Eff` and hands it to a boundary,
  never throwing to DSharpPlus. Commands call `CommandRunner.Run(ctx, input, act)` (privacy from `[PrivateReply]`, or
  a privacy function); event handlers call `EventRunner.Run(name, guild, () => effect)`; workers derive from
  `EffectBackgroundService` and run items through `Items.Item(key, work)`. A reply can carry one text file
  (`Reply.WithFile`), and a long command shows its progress with `Command<RT>.Progress` (milestones at once, counted
  updates at most once a second; a failed edit never fails the command; spec 3.8). New code doesn't call `TryDeferAsync` or
  the `ctx.ReplyAsync`/`SendErrorResponseAsync` helpers; those stay for unported commands until Phase 5. A ported
  command is gated on its module with `[ModuleGate(Module.X)]` (method or class), which the runner enforces before
  validation; a port swaps `[RequireModuleEnabled]` for it, and a command never has both (spec 3.1). `/Warn`
  (`Features/Moderation/Warn`, spec 3.2) is the template for a ported command, laid out by spec 3.5c: one file per
  action, top to bottom trigger (shell, handler or worker), bare input, request with `Validate`, action `Run<RT>`; SQL,
  embeds and telemetry one file per kind per feature; helpers in the feature folder, the module's top level or
  `Features/Shared/` by how far they're shared (`docs/architecture.md` section 4.1). A string parameter that takes the rest of a text command needs
  `[RemainingText]`, or text keeps only the first word. Every moderator or admin command starts from a
  `ModeratorCall` (`Functional/Boundary`, spec 3.5b): the shell copies `ModeratorCallInput.From(ctx)`, the request
  holds a `Call` (guild, guild name, `ActingMembers`, time) from `ModeratorCall.Of` and only its own fields besides,
  and a settings write passes the call to `Settings<RT>.Update`. The call doesn't authorize; the check attributes do.
  The moderation commands also share `ModerationChecks`, the pure `ModerationRank.Check`, `BotRank.CanGive` and
  `ModerationEmbeds.Action` (spec 3.3). `/Ban` and `/Unban` hand who asked to their gateway events through
  `BanHandoff<RT>` (`IBanHandoffIO`, in memory); the events are the only writers of ban sins and post the mod log. A mute is recorded, given and taken only through `MuteActions<RT>`
  (`Record` writes the sin and a `Pending` mute in one transaction; `Apply`/`Give` and `Lift`), used by `/Mute`, the
  `MuteProcessor` worker, the rejoin handler and the startup check (spec 3.4, `docs/architecture.md` section 4.4),
  and by the spam filter (`CatchSpam<RT>`, spec 3.7) through `RecordUnlessMuted`, which never replaces a mute in
  force. A mute's `SetBy` is a `ModerationActor`: the spam filter's is `System`, a `NULL` `ModeratorId`. The spam
  tracker is the `ISpamTrackerIO` capability (an `Atom` of immutable `SpamState`s, scored by the pure
  `SpamScore.Next`), never a cache. Leaving the server never ends a mute early. A lock is recorded, set and restored only through `LockActions<RT>`
  (`/Lock`, `/Unlock`, `LockProcessor`, spec 3.5); a thread lock is `Active` from its record and enforced from the
  in-memory `ThreadLocks<RT>` index. Text `/Lock` reads the target first (`!lock [#channel] 2h [reason]`): the
  converters in `Lock/LockArguments.cs` reorder text, since DSharpPlus holds one command per name; a channel in text
  is a mention, link or id, never a name. A message the bot deletes is announced first through `BotDeletions<RT>`,
  so the delete log records the bot as the deleter (Q15); the thread lock and the spam filter do. A query step is a call whose type is already fixed: never a
  conditional, a switch expression, or a lambda-taking `Lift` or `Fold` (`from _ in cond ? a : b`,
  `from x in y switch { … }`, `from n in xs.Fold(…)`). Rider reports those as an ambiguous `SelectMany` (`Eff` vs
  `K<Eff>`), though they compile. Guard with `Effect.When(cond, effect)` or `Effect.Unless`, or move the expression
  into a small method or property with a declared `Eff<RT, T>` type.
- **Discord calls (section 1.4)**: ported code calls Discord through `Discord<RT>`, never DSharpPlus directly. It
  takes ids and returns snapshot records (`MemberSnapshot`, `ChannelSnapshot`, …), never DSharpPlus entities. Only
  lookups and idempotent calls are retried; anything that creates a message is never retried (Q25), nor is a
  moderation action (ban, unban, kick), since a retry after a lost answer misleads the moderator (spec 3.3).
  `GrantRole` and `RevokeRole` are idempotent, so they are retried (spec 3.4), as are `SetEveryoneOverwrite` and
  `DeleteReaction` (spec 3.5) and `EditMessage` (spec 3.6). A member's permissions in a channel come from `Discord<RT>.PermissionsIn`, never
  `PermissionsFor`. For "is this
  user in the server?" use `Discord<RT>.FindMember` (`Effect.OrNone` over `GetMember`: `NotFound` is `None`, any other
  failure still fails). A whole guild's roles, channels and overwrites, with the bot, come from
  `Discord<RT>.GetLayout` (a `GuildLayout`, through `GetGuildAsync`, spec 3.8). Live code calls DSharpPlus's API
  methods (`GetGuildAsync`, `GetChannelAsync`, `GetMemberAsync`), which check its cache first; it reads the cache
  directly only with a reason in `docs/code-notes.md` (`JoinedGuilds`). Guild logs are
  posted through `GuildLogs<RT>.Post(guild, type, build)`, which builds only when the log is on, as one
  `GuildLogMessage` record stamped with the event's time. A suspected DSharpPlus bug goes in
  `docs/upstream/dsharpplus.md` as a `DSP-` entry, for the owner to report or fix. See `docs/architecture.md`
  section 6.
- **Strongly-typed IDs**: Domain entities use custom value types for IDs (e.g., `UserId`, `GuildId`) to prevent accidental ID misuse.
- **Settings (section 3.1)**: ported code reads guild settings through `Settings<RT>`: `Read<T>`, `IsEnabled`,
  `WhenEnabled<T>` (a module's documents, in events and workers; it never loads a disabled module's document),
  `Update<T>` (a pure change; `Write<T>.Unchanged` carries no wording, the command words it, DD-10) and `History<T>`.
  Never `SettingsModule`. Each document is cached for an hour in the `Settings` FusionCache, with fail-safe for a day
  during an outage; a write stores what it wrote (write-through). See `docs/architecture.md` section 5.
- **Telemetry (section 1.6)**: OpenTelemetry through `ITelemetryIO`/`Telemetry<RT>`. The boundaries open root
  spans; every `Db`, `Discord` and `PluralKit` call is a child span, with retries as events, so features get spans
  for free and add only counters with bounded tags. Span tags come from typed error fields, never messages, content,
  names or user ids (defect 9); guild ids go on spans, never on metrics. The generic reply's id is the trace id.
  Export is on only with `OTEL_EXPORTER_OTLP_ENDPOINT` (straight to home: App Platform has no sidecars). See
  `docs/architecture.md` section 8 and `docs/operations/telemetry.md`.
- **PluralKit (section 1.5)**: ported code asks PluralKit through `PluralKit<RT>.Lookup`, which returns a `ProxyLookup`
  and asks only for deletes under 60 s old. The live capability queues lookups in a token bucket (5 a second, about
  10 s of queue) instead of refusing them; transient failures are retried in `PluralKit<RT>`, under a 15 s cap. The
  delete log uses `DeletedMessageLookup<RT>`, which never fails: a failed lookup is logged and the delete logged as
  usual. See `docs/architecture.md` section 7.

## Configuration

`Grimoire/appsettings.json` is committed with placeholder values; put real secrets in environment variables or user
secrets rather than in that file. Keys the code reads:

```json
{
  "token": "<Discord bot token>",
  "ConnectionStrings": {
    "Grimoire": "<PostgreSQL connection string>"
  },
  "ConnectionProperties": {
    "Hostname": "...", "Port": "...", "DbName": "...", "Username": "...", "Password": "..."
  },
  "validImageExtensions": "<comma-separated, required: the image embed service throws without it>",
  "channelId": "<urgent alert channel ID, optional>",
  "warningChannelId": "<warning alert channel ID, optional>",
  "warningReportTimeUtc": "<time of the daily warning report, optional>",
  "pluralkitToken": "<optional; PluralKit lookups are off unless all three PluralKit keys are set>",
  "pluralkitUserAgent": "<optional>",
  "pluralkitApiEndpoint": "<optional, an absolute URL such as https://api.pluralkit.me/v2/>",
  "telemetryTraceUrl": "<optional: a Grafana link with {traceId} in it, added to urgent alerts>"
}
```

Telemetry export uses the standard environment variables `OTEL_EXPORTER_OTLP_ENDPOINT` and
`OTEL_EXPORTER_OTLP_HEADERS` (the basic-auth header); without the endpoint nothing is exported.

`ConnectionProperties` is used only when `ConnectionStrings:Grimoire` is empty, and builds a connection string with
SSL required and without `Include Error Detail` (Postgres's `Detail` holds row values; the error logs carry the rest).
A development database can add it to its own `ConnectionStrings:Grimoire`. Serilog is configured from the `Serilog` section. `guildId` may still appear in older settings files, but
nothing reads it.

Environment variables use `__` as separator (e.g., `ConnectionStrings__Grimoire`).

## Code Style

The `.editorconfig` sets strict rules, which the build and IDE analyzers check (there is no CI pipeline yet). Notable
requirements:

- File headers: AGPL-3.0 license boilerplate on every source file
- Comments: the license header and XML docs (`///`) are the only comments allowed, in every file type (C#, SQL inside
  strings or `.sql` files, csproj, YAML, scripts), except `.editorconfig`, `.gitignore` and `docker-compose.yml`,
  which may keep comments. XML docs describe what a type or
  member is and does now, never why: no spec, decision or issue references (`spec 3.5`, `DD-4`, `Q25`, `KI-31`), no
  history, no rejected alternatives. Reasons and decisions go in the docs: the specs, `docs/review/`, or
  [`docs/code-notes.md`](docs/code-notes.md) for notes about specific code. Tool directives aren't comments and stay
  (`// <auto-generated />`, `// ReSharper disable`, `#pragma`, shebangs)
- Nullable reference types enabled; violations are errors
- `this.` qualifier required for instance members. Primary-constructor parameters are used directly: no `this.` and
  no copying them into `readonly` fields
- LF line endings (`.editorconfig` and `.gitattributes`), 4-space indentation
- C# 15 (`net11.0`, SDK pinned in `global.json`). New sum types stay `abstract record` with a private constructor and
  a `_ =>` arm until spec 4.1's Part B, which adds `closed`. Stryker 5.2.0, the pinned tool, compiles `closed` with no
  `LangVersion` setting (checked 2026-12-12); 5.1.0 needed `<LangVersion>preview</LangVersion>`, so don't add it
- Runtime async is on for every project (`Directory.Build.props`, spec 4.1 Part A2): async methods compile to
  runtime-suspended methods, not state machines. Nothing in the code may depend on state-machine types or frames
- Class initializers and collection/object initializers preferred over imperative assignment
- `using LanguageExt;` is global in `Grimoire.Domain` and `Grimoire.Settings` only. Elsewhere add it per file: a global
  import makes `HashSet<T>`, `Queryable.Distinct` and `Duration` ambiguous. `LanguageExt.Common` and
  `LanguageExt.Prelude` (static) are global everywhere except the integration tests, where `Prelude.Array` clashes
  with `System.Array`

## Testing

Two projects, split by what a test touches:

- **Unit** (`Grimoire.UnitTests`): logic that runs in-process with nothing outside it. This is where core logic tests
  go, and the only project Stryker mutates against.
- **Integration** (`Grimoire.IntegrationTests`): anything that needs Postgres or the fake-Discord harness. Database
  tests use the shared container fixture (`"Test collection"` or `"Settings collection"`) and reset with Respawn
  between tests. Harness tests start the real host through `GrimoireTestBot`.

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
