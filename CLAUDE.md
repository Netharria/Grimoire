# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Documentation

- [`docs/architecture.md`](docs/architecture.md): how the code is put together.
- [`docs/code-notes.md`](docs/code-notes.md): reasons and quirks behind specific code.
- [`docs/backlog.md`](docs/backlog.md): work put off on purpose.
- [`docs/smoke-test.md`](docs/smoke-test.md): a quick check of each feature against real Discord.
- [`docs/upstream/dsharpplus.md`](docs/upstream/dsharpplus.md): DSharpPlus problems (`DSP-` entries).
- [`docs/operations/`](docs/operations/): the telemetry runbook, and the first-deploy runbook with its scripts
  (delete them after the first deploy).

The language-ext migration is complete. Its plan, specs, reviews, decisions, known issues and manual test plan were
deleted; references to them (`spec 3.4`, `DD-1`, `Q25`, `KI-31`, `MOD-07`) resolve in the `docs-archive` tag:
`git show docs-archive:docs/langext-migration/specs/<file>`.

**Spec first.** A change bigger than a small fix gets a design spec in `docs/specs/<name>.md`, reviewed by the owner
before its code. For each issue the spec describes the issue, gives an example of it, suggests a fix, and shows an
example of the fixed code. Before writing the spec, ask the owner each open question (self-contained: background,
where, options and their effects, a suggestion), and write the spec from the answers. When the work is committed,
delete the spec: reasons that should outlive it go in `docs/code-notes.md`.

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

# Format with CSharpier (pinned in .config/dotnet-tools.json) before every commit, then rebuild
dotnet csharpier format .
dotnet csharpier check .        # changes nothing; fails if a file isn't formatted

# Mutation testing (unit tests only; config in stryker-config.json, projects in Grimoire.Mutation.sln, which must list
# every production project too)
dotnet stryker --since:main     # only code changed since main
dotnet stryker                  # everything
# Then check that every mutated file scores at least 60% (wiring files are excluded in stryker-config.json)
dotnet run tools/MutationFloor.cs -- StrykerOutput/<run>/reports/mutation-report.json

# Docker (full stack with PostgreSQL + pgAdmin)
docker-compose up -d

# EF migrations (run from repo root): one chain for both schemas, in Grimoire.Migrations (spec 2.0). The design-time
# host needs ConnectionStrings__Grimoire set, even for commands that don't connect. dotnet-ef is pinned in
# .config/dotnet-tools.json: run `dotnet tool restore` once.
dotnet ef migrations add <MigrationName> --context GrimoireMigrationsDbContext --project Grimoire.Migrations --startup-project Grimoire
dotnet ef database update --context GrimoireMigrationsDbContext --project Grimoire.Migrations --startup-project Grimoire
# database update from the command line doesn't use startup's 30-minute timeout: add "Command Timeout=1800" to the
# connection string for a large database (spec 2.1, OQ-4).
```

## Solution Structure

Seven projects in the solution:

- **Grimoire** — Main executable. Discord bot entry point, all slash command handlers, event listeners, and background services.
- **Grimoire.Data** — The Dapper type handlers (`Dapper/DapperTypeHandlers.cs`), which use the domain's internal
  `FromDatabase` factories. No EF.
- **Grimoire.Domain** — Domain models only: values, read models, strongly-typed IDs, and the error cases (`Invalid`,
  `NotFound`, `Forbidden`, `Unavailable`, in `Errors.cs`). No EF entities. References `LanguageExt.Core` (pinned, `5.0.0-beta-78`):
  results are `Fin<T>`, input checks `Validation<Error, T>`, absent values `Option<T>`. Has `InternalsVisibleTo` for
  `Grimoire.Data` (the Dapper handlers) and `Grimoire.Migrations` (the EF value converters), so they can use the
  `internal` factory methods (`FromDatabase`, `ParseFromDatabase`).
- **Grimoire.Settings** — The per-guild settings domain, in the `Settings` schema. No EF. Guild settings are versioned JSON documents, one per
  module plus `Modules` for the on/off flags (`Domain/Documents`, C13), and the settings collections (rewards, XP
  exclusions, the two channel override lists, the diagnostics ignores) are documents too (C14, spec 2.5); mutes and locks are one state row each in
  that schema (`ItemState`, TD-1, spec 2.2), though their types (`Mute`, `ChannelLock`, `ThreadLock`, `ItemState`,
  `OutboxRetry`) live in `Grimoire.Domain`. The documents are read and written through
  `ISettingsIO` (in `Grimoire/Functional/Capabilities`; live implementation `LiveSettingsIO` in
  `Grimoire/Functional/Settings`, over Dapper), cached in the named FusionCache `Settings` (`SettingsCache`, beside
  it; spec 3.1).
- **Grimoire.Migrations** — All the EF code (spec 5.4): `GrimoireMigrationsDbContext`, its entity classes
  (`Model/`, internal, one per table), configurations (`Configuration/`), value converters and id conventions
  (`Conventions/`: ids are `bigint`), the one ordered chain for both schemas and the one snapshot. Startup applies it
  through `MigrationRunner`. Never queried; `MigrationSnapshotTests` checks the model against the snapshot. The legacy
  tables from `main` are outside the model and stay in the database until P-7 (spec 2.3).
- **Grimoire.UnitTests** — xUnit v3 tests of pure logic: domain types, settings domain, embed builders, decisions. No Docker,
  no network; Testcontainers and Respawn are deliberately not referenced, so a database test here doesn't compile.
- **Grimoire.IntegrationTests** — xUnit v3 tests against real Postgres (Testcontainers, Respawn) and the fake-Discord
  harness (fake gateway and REST around the real host). `Database/` holds SQL/settings tests; the other folders are
  harness tests by feature area.

Package versions live only in `Directory.Packages.props` (central package management): a csproj names a package
without a `Version`, and a new package gets its version added there. Settings shared by every project (nullable,
runtime async, analyzers, warnings as errors) are in `Directory.Build.props`, not in each csproj.

## Feature Organization

Features live in `Grimoire/Features/<Module>/`; cross-cutting ones (diagnostics, alerts, guild sync…) in `Shared/`.

General helpers live outside `Features/`, in `Grimoire/Extensions` and `Grimoire/Utilities`. The language-ext runtime (capabilities, runtimes, effects, boundaries, workers) is in
`Grimoire/Functional/`, described in [`docs/architecture.md`](docs/architecture.md).

## Key Architectural Patterns

- **DSharpPlus.Commands**: commands are plain classes with `[Command]` methods, gated by check attributes such as
  `[RequireGuild]` and `[RequireUserGuildPermissions]`. Most commands work both as slash commands and as `!` text commands.
  Event handlers implement `IEventHandler<TEventArgs>`. Grimoire is on a DSharpPlus 5 nightly (`5.0.0-nightly-02624`).
- **EF Core for migrations only**: one context, `GrimoireMigrationsDbContext`, migrates both schemas as one chain
  (spec 2.0) and is never queried; runtime code reads and writes through Dapper. Change a configuration in
  `Grimoire.Migrations`, then add the migration; `MigrationSnapshotTests` fails while the model and the snapshot
  differ. It runs over the one `NpgsqlDataSource` the host registers, which Dapper shares (one connection pool).
- **Data access (section 1.3)**: ported code reads and writes through `Db<RT>` with `Sql.Read`/`Sql.Write` values
  built by pure functions in the feature's SQL module. Only reads are retried; a transaction's body is `IO`, so no
  Discord call runs inside it. Never catch a constraint exception: write the race into the statement (`ON CONFLICT`).
  Ids are sent as `bigint`; enums are passed as `ToString()`, except `Sins."SinType"`, an `integer`. A write that
  returns a row (`INSERT … RETURNING`) runs through `Db<RT>.WriteReturning`, never `QuerySingle`. A sin is recorded
  as a `NewSin` through `SinSql.Insert` (DD-4, spec 3.2), and read as a `Sin` through `SinSql.Find`/`ForUser`;
  where it stands (active, lapsed, pardoned) comes only from `SinStanding.Of` (DD-1, spec 3.6), never from SQL; whether
  a logged message is live or deleted, and its text, come only from `MessageState.Of` over its history (DD-3, spec
  3.10); a reaction is written only through `MessageLogSql.AddReaction`/`RemoveReaction`/`ClearReactions`, and
  whether it's present comes only from `ReactionState.Of` (spec 3.12). A
  member's history (usernames, display names, avatars) is written only through `UserLogSql.Record`/`RecordMany`,
  which add a row only when it differs from the newest, and compared against `KnownProfiles<RT>` (what was last
  recorded), never DSharpPlus's before values; avatars compare by `AvatarKey`, never by URL (spec 3.11). An XP entry is
  written as an `XpEntry` through `XpSql` (`Earn` repeats the cooldown in its insert); the cooldown is
  `IXpCooldownIO`, never a cache; a member's XP is the sum of their ledger rows, compacted daily by `XpCompaction`,
  which commits a batch only when every total matches (spec 3.14). A moderator changes a member's XP only through
  `XpSql.Award` and `XpSql.Reclaim`; a list names a member only through `MemberName.Of` (`Features/Shared/MemberNames`), from
  names read live from the history tables (spec 3.15). Custom commands are read for use only through the cached
  `CommandCatalog<RT>`, written only through `CustomCommandSql.Save` (from the editor's Save or the picker's
  Restore, based on the version newest when it opened), and every write to them calls `CommandCatalog<RT>.Forget`; a use's count is `sum("Uses")`,
  never a row count (spec 3.17); a role target pings only when `CommandPing<RT>.Checked` allows it. A
  write that must find its parent row selects it `FOR KEY SHARE` in a CTE and reports whether it was found. An outbox item's retries (mutes since spec 3.4: `Attempts`,
  `NextAttemptAt`, `LastFailure`) are columns on its row, never worker memory. See `docs/architecture.md` section 5.
- **Boundaries (language-ext migration, section 1.2)**: ported code returns an `Eff` and hands it to a boundary,
  never throwing to DSharpPlus. Commands call `CommandRunner.Run(ctx, input, act)` (privacy from `[PrivateReply]`, or
  a privacy function); event handlers call `EventRunner.Run(name, guild, () => effect)`, except `MessageCreated`, which is one
  handler (`MessageEvents`, spec 3.9) whose features are ordered steps of `HandleMessage<RT>`, each with a pure gate in
  `MessageGates` and reported by name through `EventRunner.RunSteps`: a feature adds a step, never its own
  `IEventHandler<MessageCreatedEventArgs>`; workers derive from
  `EffectBackgroundService` and run items through `Items.Item(key, work)`. A command from a member a thread lock applies to is answered by
  `ThreadLockGate` in the runner: silent as text, privately as slash. A command whose first response is a modal
  or a message with components calls `CommandRunner.Open` (no defer); that message's buttons, menus and modal submits
  go through `InteractionRunner.Run(args, routes)`, with custom ids `feature:action:token` and a pure route table
  (`EditorRoutes`, spec 3.17, `docs/architecture.md` section 4.5), never their own handler logic; as a text command it
  takes a launcher (`EditorLauncher.Of`), a public message whose button opens the editor privately. A channel setting
  with a hierarchy is a `Map<ChannelId, ChannelRule>` of Always/Never rules (nearest rule wins, `ChannelRules.Nearest`) edited through the channel rules editor
  (`ChannelRuleSet<TDoc>`), and a list of members and roles through the list editor (`ListEditorSet<TDoc>`), both in
  `Features/Shared`, never a command with a long argument list (spec 3.17c). A reply can carry one text file
  (`Reply.WithFile`), and a long command shows its progress with `Command<RT>.Progress` (milestones at once, counted
  updates at most once a second; a failed edit never fails the command; spec 3.8). The old command helpers
  (`TryDeferAsync`, `DeferPrivateAsync`, `ctx.ReplyAsync`, `SendErrorResponseAsync`) are gone since spec 3.18b. A ported
  command is gated on its module with `[ModuleGate(Module.X)]` (method or class), which the runner enforces before
  validation (spec 3.1; `[RequireModuleEnabled]` is gone since spec 3.18). `/Warn`
  (`Features/Moderation/Warn`, spec 3.2) is the template for a ported command, laid out by spec 3.5c: one file per
  action, top to bottom trigger (shell, handler or worker), bare input, request with `Validate`, action `Run<RT>`; SQL,
  embeds and telemetry one file per kind per feature; helpers in the feature folder, the module's top level or
  `Features/Shared/` by how far they're shared (`docs/architecture.md` section 4.1). A string parameter that takes the rest of a text command needs
  `[RemainingText]`, or text keeps only the first word. Every moderator or admin command starts from a
  `ModeratorCall` (`Functional/Boundary`, spec 3.5b): the shell calls the runner's moderator `Run` with an input
  `(invocation, call) => …`, and the runner reads the `ModeratorCallInput` after the module gate
  (`ModeratorCallRead<RT>`, spec 3.5d: the server and the bot through `Discord<RT>`, the invoker from the payload); the request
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
  `SpamScore.Next`), never a cache. Leaving the server never ends a mute early. A mute or lock in a server the bot was removed from expires at its end with `ItemFailure.BotRemoved`, never purged (`StrandedItems`, spec 3.8d); `/Unmute` and `/Unlock` undo it if the bot is invited back. A lock is recorded, set and restored only through `LockActions<RT>`
  (`/Lock`, `/Unlock`, `LockProcessor`, spec 3.5); a thread lock is `Active` from its record and enforced from the
  in-memory `ThreadLocks<RT>` index. Text `/Lock` reads the target first (`!lock [#channel] 2h [reason]`): the
  converters in `Lock/LockArgumentConverters.cs` reorder text, since DSharpPlus holds one command per name; a channel in text
  is a mention, link or id, never a name. A message the bot deletes is announced first through `BotDeletions<RT>`,
  so the delete log records the bot as the deleter (Q15); a reaction the bot removes is announced through
  `BotDeletions<RT>.ExpectReaction`, so the reaction removal log skips it (spec 3.12); the thread lock, the spam filter and `/Purge` do (a
  `BotDeletion` union; `/Purge`'s names who ran it, and the bulk delete log takes it with `TakeAny` before the audit
  log, spec 3.18b). Any other deleter
  comes only from `DeleteAttribution<RT>`, which reads the audit log through `Discord<RT>.RecentDeletes` and claims
  one unit of an entry's count per delete (spec 3.10). Other bots' messages aren't saved; webhooks' are. An alert is raised only through `Alerts<RT>.Send` (urgent ones queued for `UrgentAlertPoster`, warnings batched and written by `WarningReports`), a guild issue only through `GuildIssues<RT>.Report` (`ReportIssue<RT>` records it and posts it to the mod log at most once a day), and the gateway's health comes only from `IGatewayHealthIO`, fed by `TimedTransport` (spec 3.20). A query step is a call whose type is already fixed: never a
  conditional, a switch expression, or a lambda-taking `Lift` or `Fold` (`from _ in cond ? a : b`,
  `from x in y switch { … }`, `from n in xs.Fold(…)`). Rider reports those as an ambiguous `SelectMany` (`Eff` vs
  `K<Eff>`), though they compile. Guard with `Effect.When(cond, effect)` or `Effect.Unless`, or move the expression
  into a small method or property with a declared `Eff<RT, T>` type.
- **Discord calls (section 1.4)**: ported code calls Discord through `Discord<RT>`, never DSharpPlus directly. It
  takes ids and returns snapshot records (`MemberSnapshot`, `ChannelSnapshot`, …), never DSharpPlus entities. Only
  lookups and idempotent calls are retried; anything that creates a message is never retried (Q25), nor is a
  moderation action (ban, unban, kick), since a retry after a lost answer misleads the moderator (spec 3.3). An
  audit-log reason is cut to 512 by `AuditLogReason.Fit` in `LiveDiscordIO`; callers pass the full text.
  `GrantRole` and `RevokeRole` are idempotent, so they are retried (spec 3.4), as are `SetOverwrite` (a role's or a
  member's, whole; `SetEveryoneOverwrite` is a helper over it) and `DeleteReaction` (spec 3.5, 3.8b) and `EditMessage`
  (spec 3.6); `CreateRole` is never retried, nor is `BulkDelete` (2 to 100 messages by id, through DSharpPlus's
  `DiscordRestApiClient`; `GetMessages` reads a page of a channel and is retried; spec 3.18b). Discord refuses a bot's overwrite that allows Manage Roles, or changes a
  bit the bot doesn't hold in the server or the category, unless a person granted it Manage Permissions in the
  channel, and any edit of a voice or stage channel without Connect there (`BotWrites.CanWrite`, spec 3.8b section 0). A member's permissions in a channel come from `Discord<RT>.PermissionsIn`, never
  `GetPermissionsForMemberAsync`. A log channel is checked and set only through `LogChannelSetting<RT>`
  (`Features/Shared/Commands`, spec 3.16). For "is this
  user in the server?" use `Discord<RT>.FindMember` (`Effect.OrNone` over `GetMember`: `NotFound` is `None`, any other
  failure still fails). The bot as a member comes from `Discord<RT>.GetBotMember`, never
  `DiscordGuild.CurrentMember` (a cache read, `null` on a miss; spec 3.5d). A whole guild's roles, channels and overwrites, with the bot, come from
  `Discord<RT>.GetLayout` (a `GuildLayout`, through `GetGuildAsync`, spec 3.8). Live code calls DSharpPlus's API
  methods (`GetGuildAsync`, `GetChannelAsync`, `GetMemberAsync`), which check its cache first; it reads the cache
  directly only with a reason in `docs/code-notes.md` (`JoinedGuilds`). Guild logs are
  posted through `GuildLogs<RT>.Post(guild, type, build)`, which builds only when the log is on, as one
  `GuildLogMessage` record stamped with the event's time. Which invite a join used comes only from
  `InviteTracking.Listed` through `Invites<RT>.Used` (a `Discord<RT>.GetInvites` listing compared with the in-memory
  `IInviteTrackerIO`); invite deletes never read the audit log (spec 3.19). A suspected DSharpPlus bug goes in
  `docs/upstream/dsharpplus.md` as a `DSP-` entry, for the owner to report or fix. See `docs/architecture.md`
  section 6.
- **Settings (section 3.1)**: ported code reads guild settings through `Settings<RT>`: `Read<T>`, `IsEnabled`,
  `WhenEnabled<T>` (a module's documents, in events and workers; it never loads a disabled module's document),
  `Update<T>` (a pure change; `Write<T>.Unchanged` carries no wording, the command words it, DD-10) and `History<T>`.
  A setting that names a channel or role is declared in `SettingReferences`, `Cleanup` and
  `Cleanup<RT>.Many` (`Features/Shared/SettingsCleanup`), which clear it when Discord deletes that channel or role
  (spec 3.8c) and at the weekly scan (`SettingsScan`, spec 3.8d), which writes only after
  `Discord<RT>.ConfirmJoined` says, past the cache, that the bot is still in the server. A guild issue
  is recorded per guild for a week (`GuildIssues`, spec 3.8c Part B) with an `IssueCheck` (how to recheck it) and an
  `IssueFix`; a new catalog entry gives both.
  Each document is cached for an hour in the `Settings` FusionCache, with fail-safe for a day
  during an outage; a write stores what it wrote (write-through). See `docs/architecture.md` section 5.
- **Telemetry (section 1.6)**: OpenTelemetry through `ITelemetryIO`/`Telemetry<RT>`. The boundaries open root
  spans; every `Db`, `Discord` and `PluralKit` call is a child span, with retries as events, so features get spans
  for free and add only counters with bounded tags. Span tags come from typed error fields, never messages, content,
  names or user ids (defect 9); guild ids go on spans, never on metrics. A command's options go on its root span by
  type (`CommandOptions`, spec 1.6b): a string never, a user only as `given`; a new argument type of ours gets a tag
  only by implementing `ISpanOption`. A ported command's "finished" line is written by its boundary, inside the span. The generic reply's id is the trace id.
  Export is on only with `OTEL_EXPORTER_OTLP_ENDPOINT` (straight to home: App Platform has no sidecars). See
  `docs/architecture.md` section 8 and `docs/operations/telemetry.md`.
- **PluralKit (section 1.5)**: ported code asks PluralKit through `PluralKit<RT>.Lookup`, which returns a `ProxyLookup`
  and asks only for deletes under 60 s old. The live capability queues lookups in a token bucket (5 a second, about
  10 s of queue) instead of refusing them; transient failures are retried in `PluralKit<RT>`, under a 15 s cap. The
  delete log uses `DeletedMessageLookup<RT>`, which never fails: a failed lookup is logged and the delete logged as
  usual. See `docs/architecture.md` section 7.

## Configuration

`Grimoire/appsettings.json` is committed with placeholder values; put real secrets in environment variables or user
secrets rather than in that file (its keys are the ones the code reads). `validImageExtensions` is required: the image
embed service throws without it. PluralKit lookups are off unless all three `pluralkit*` keys are set.

Telemetry export uses the standard environment variables `OTEL_EXPORTER_OTLP_ENDPOINT` and
`OTEL_EXPORTER_OTLP_HEADERS` (the basic-auth header); without the endpoint nothing is exported.

`ConnectionProperties` is used only when `ConnectionStrings:Grimoire` is empty (production uses it), and builds a
connection string without `Include Error Detail` (Postgres's `Detail` holds row values; the error logs carry the rest).
`ConnectionProperties:CaCertificate` holds the database CA's PEM: with it the connection verifies the server
(`VerifyFull`), without it it's encrypted but unverified (`Require`) and the host warns at startup; a value holding no
certificate stops the host. The CA is trusted for a full `ConnectionStrings:Grimoire` too.
A development database can add it to its own `ConnectionStrings:Grimoire`. Serilog is configured from the `Serilog` section. `guildId` may still appear in older settings files, but
nothing reads it.

Environment variables use `__` as separator (e.g., `ConnectionStrings__Grimoire`).

## Code Style

The `.editorconfig` sets strict rules, which the build and IDE analyzers check (there is no CI pipeline yet). Notable
requirements:

- Comments: the license header and XML docs (`///`) are the only comments allowed, in every file type (C#, SQL inside
  strings or `.sql` files, csproj, YAML, scripts), except `.editorconfig`, `.gitignore` and `docker-compose.yml`,
  which may keep comments. XML docs describe what a type or
  member is and does now, never why: no spec, decision or issue references (`spec 3.5`, `DD-4`, `Q25`, `KI-31`), no
  history, no rejected alternatives. Reasons and decisions go in the spec while the work is open, and in
  [`docs/code-notes.md`](docs/code-notes.md) for notes about specific code. Tool directives aren't comments and stay
  (`// <auto-generated />`, `// ReSharper disable`, `#pragma`, shebangs)
- Nullable reference types enabled; violations are errors
- `this.` qualifier required for instance members. Primary-constructor parameters are used directly: no `this.` and
  no copying them into `readonly` fields
- C# 15 (`net11.0`, SDK pinned in `global.json`). A sum type is a `closed record` with `sealed` cases (no private
  constructor), and a switch over one names its cases: no `_` or catch-all `var` arm, `A or B` for cases that share an
  arm. An incomplete switch is a build error (`CS8509`). Switches over enums, strings and DSharpPlus types keep their
  `_` arm. Stryker 5.2.0, the pinned tool, compiles `closed` with no `LangVersion` setting; don't add one
- Every union declares `public Union As() => this;` (the EF model in `Grimoire.Migrations` excepted), and a case is
  widened to its union with `.As()`: never a cast (`(Union)new Union.Case()`), a typed lambda (`Union (x) => …`) or a
  type argument given only to widen (`Match<Union>(…)`). Where branches of a `Match` or ternary return cases, each
  branch calls `.As()`
- A member nests at most 3 levels: lambdas, anonymous methods, local functions, switch arms and sections, and the
  bodies of `if`, `else`, loops, `using`, `lock` and `try` each count one (`else if` counts once; a ternary doesn't
  count). Deeper code moves into a named method, placed after its first caller. `CodeShapeTests`
  (`Grimoire.UnitTests/CodeShape`) checks both rules in every project
- Runtime async is on for every project (`Directory.Build.props`, spec 4.1 Part A2): async methods compile to
  runtime-suspended methods, not state machines. Nothing in the code may depend on state-machine types or frames
- Class initializers and collection/object initializers preferred over imperative assignment
- `using LanguageExt;` is global in `Grimoire.Domain` and `Grimoire.Settings` only. Elsewhere add it per file: a global
  import makes `HashSet<T>`, `Queryable.Distinct` and `Duration` ambiguous. `LanguageExt.Common` and
  `LanguageExt.Prelude` (static) are global everywhere except the integration tests, where `Prelude.Array` clashes
  with `System.Array`

## Testing

Test-project conventions (fakes, fixtures, assertions, no console writes, `LinkedEnvIO`) are in
[`.claude/rules/testing.md`](.claude/rules/testing.md), loaded when working in the test projects.
