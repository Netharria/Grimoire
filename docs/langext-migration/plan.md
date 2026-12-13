# language-ext v5 migration plan

Status: **approved direction, 2026-11-14.** The conflicts in part 2 are settled. No section has a spec yet.

This plan moves Grimoire to the effect style from the `spike/language-ext-v5` spike, which is described in
`docs/language-ext-spike.md` on that branch. It also folds in every decision in `docs/review/design-decisions.md` and
every known issue still open in `docs/testing/known-issues.md`. It's split into sections that are small enough to
review one at a time.

## 1. Ground rules for every section

1. **The spec comes first.** Before any code, the section gets a design spec in `docs/langext-migration/specs/`, built
   from the template in part 6. The owner reviews it. Code starts only after the spec is approved.
2. **One section is one reviewable change.** It builds, all tests pass, and it's committed before the next section
   starts. Old and new code run side by side: the spike showed that the runner and the harness allow this.
3. **Tests split by what they test** (part 4). A section that ports a feature also moves that feature's logic tests to
   the unit project, and keeps only real integration tests in the integration project.
4. **Docs are updated in the same section.** That covers the area's manual test doc, known-issues, and the architecture
   doc. Each fixed KI is marked fixed in `known-issues.md`.
5. **Decisions keep their IDs.** Specs cite `Q`/`TD`/`KI` IDs, so you can trace what each section implements.
6. **DSharpPlus problems go in `docs/upstream/dsharpplus.md`** (owner, 2026-11-15), as `DSP-` entries, for the owner to
   review and then report or fix. A KI covers only Grimoire's side (a workaround, a containment, a skipped test) and
   links to its DSP entry.

## 2. Settled conflicts (owner, 2026-11-14)

These override `design-decisions.md` where they differ.

| # | Topic | Decision |
|---|-------|----------|
| C1 | Error model | **Extend language-ext's errors** with Grimoire types that match the Discord error mapping (TD-12): `NotFound`, `Invalid`, `Forbidden`, `Unavailable`, all deriving from `Expected`. The error is its case plus a message; codes aren't used (Q2b). The boundary matches these cases. Any other `Error` (`Exceptional`) is a defect. |
| C2 | Outermost edge | **The runner renders the error replies** and raises the alerts itself. Nothing is rethrown to DSharpPlus. Its handlers stay only for failures that happen before our code runs (checks, converters). |
| C3 | Data access | **Dapper for all runtime code, EF Core only for migrations** and the model snapshot. Q28 becomes a non-retrying streaming query path. TD-6's documents are `jsonb` with System.Text.Json type handlers. Q16's upsert is a `Sql` value. |
| C4 | Domain types | **Replace** `Grimoire.Domain.Result/Validation/Error/Unit` with `Fin`, `Validation<Error, _>` and `Unit`. `Grimoire.Domain` references `LanguageExt.Core`. |
| C5 | Discord types in the core | **Builder types such as `DiscordEmbedBuilder` are allowed in the core.** Discord types that tests can't construct (`DiscordMember`, `DiscordGuild`, `DiscordChannel`, `DiscordMessage`, …) stay in the shell, which copies what the core needs into Grimoire records. |
| C6 | In-memory state | **`Atom` and `AtomHashMap`** for the spam tracker (replacing Q20's `ConcurrentDictionary`), the XP cooldown (Q18), the last-known member cache (Q17d) and similar state. |
| C7 | Integration tests | Integration covers SQL, migrations, DSharpPlus wiring, event dispatch, PluralKit/HTTP, and **one end-to-end happy-path smoke test per command and handler**. Everything else is a unit test. |
| C8 | Unmerged KI branches | **Discard** `ki/leveling`, `ki/message-logging`, `ki/guild-sync-invites`, `ki/alerts-background` and `ki/pluralkit-crosscutting`. Their KIs stay open in `known-issues.md` and are fixed in the Phase 3 sections that own them (checked: every one is assigned below). |
| C9 | First production deploy | **Wait for the whole migration.** Phase 2 edits the undeployed migrations in place (Q6). |
| C10 | `/Warn` reason | **Warn requires a reason**, as an exception to Q30. |
| C11 | Text-command replies (owner, 2026-11-15, spec 1.2 OQ-1) | **Text commands reply publicly**, refusals and the generic error included, which amends Q3. The exceptions: a private command run as text reacts 🔒 and doesn't run (the user-command-channel commands `/Level` and `/Leaderboard`); a non-moderator's text `/SinLog` gets its log by DM, which reverses Q36's silent reply; text custom commands react ❓ for both "not found" and "not allowed", so Q44 holds (3.17, spec 1.2 OQ-7). |
| C12 | One migration chain (owner, 2026-11-18, spec 2.1 OQ-6) | **Both schemas are migrated by one migrations-only context, as one ordered chain**, so each data copy comes right before the drop or rewrite that depends on it, and the order no longer rests on startup code (P-7's trap). This partly amends Q6: the post-`main` migrations of both contexts are re-expressed in the merged chain, while `main`'s deployed migrations stay as they are. Section 2.0. |
| C13 | Module states in one document (owner, 2026-11-19, spec 2.2 OQ-1) | **All six module on/off flags are one `Modules` settings document**, and each module's document holds only its settings. This amends TD-6 ("Disabled is `Enabled = false`"); a null channel still turns a log off. The gate reads one small document, and a disabled module's document is never loaded or cached. SET-1's single cache entry per guild becomes one entry per document (3.1 decides the final layout). |
| C14 | Settings collections as documents (owner, 2026-11-19, domain review DD-2) | **Rewards, XP exclusions, the two channel overrides and the diagnostics ignores become versioned documents per guild**, like TD-6's settings, instead of append-only logs where the newest row decides. This amends Q5 for these tables: history is kept as document versions with who/when, not as event rows. `Inherit`, the `Watched…` types and `RewardRemoved` go: a missing entry means "no override", "not excluded" or "no reward". Section 2.5. |

These spike deviations will be corrected to follow the decisions:

- **Q3b:** the DM is sent before the reply. The spike replies first.
- **TD-11:** the boundary defers, and a privacy attribute replaces `Command.Defer(...)` in the pipeline.
- **TD-12:** Discord lookups return `Fin` with the C1 cases, instead of `Option` plus a `DiscordError` code.
- **Spike records holding Discord types:** they become Grimoire records (C5).
- **Run summary:** `GenericBackgroundService`'s run summary gets ported.
- **Version pin:** language-ext stays pinned to an exact version. The spike used `5.0.0-beta-78`; section 1.1 checks for a newer release.

### Domain decisions (owner, 2026-11-19)

From a review of both domains against the principles (no invalid state, no primitive obsession, no implicit state
machines, functional core). Each is done by the section named, and its spec cites the ID. Only DD-2 changes the schema.

| # | Decision | Section |
|---|----------|---------|
| DD-1 | **A sin's standing is one union, computed by one pure function**: `Active`, `Lapsed(at)` (out of the auto-pardon window) or `Pardoned(by, at, reason)`, from the sin, its pardon, the setting and the time. Never stored, since a setting change moves it. Pardoned wins over lapsed. `/SinLog`, `/UserInfo` and the spam escalation use it. | 3.6 |
| DD-2 | **Settings collections as versioned documents** (C14). | 2.5 |
| DD-3 | **Hidden state machines become unions over today's columns:** `Reaction` (`Present`/`Removed(at)` for `RemovedAt`), log cleanup (`Pending(attempts)`/`GaveUp(at)` for `TimesTried`), alerts (`Unreported`/`Reported(at)` for `ReportedAt`), and a message's current state as one pure fold over its history (`Live`/`Deleted`). The history rows stay. | 3.12, 3.13, 3.20, 3.10 |
| DD-4 | **`NewSin` and `Sin` split**, as `NewMute`/`Mute` are: a sin exists only with its id, from the database (`RETURNING "Id"`). | 3.2 |
| DD-5 | **Each XP entry owns its typed amount** (`Earned(PositiveXpAmount)`, `Reclaimed(NegativeXpAmount, ModerationActor)`, …). `RawXp` stays at the row edge. `TimeOut` becomes `At`. A legacy reclaim with no moderator is `System`. | 3.14 |
| DD-6 | **No magic values or legacy nulls:** an invite's limit is `Unlimited`/`UpTo(n)` (not `MaxUses = 0`), and a custom command version's author is a `ModerationActor` (not `ModeratorId?`). | 3.19, 3.17 |
| DD-7 | **`Level` and `XpTotal` value types and a `LevelCurve`** (`LevelAt`, `Threshold`, `ToNext`), replacing `int`/`long` levels and `GetXpNeededForLevel(level, levelModifier)`. A reward's level is a `Level` (at least 1, Q41b). | 3.14, 3.15 |
| DD-8 | **Targets as a union:** `XpTarget` (`Channel`/`Member`/`Role`) and a diagnostics equivalent, instead of six subtypes over a raw `ulong`. Callers get the current set (`XpExclusions.Excludes(...)`), never "lifted" rows. Takes in SIN-9. | 3.16, 3.8 |
| DD-9 | **Strings with meaning get types:** `AlertKey`, `AlertType` (a closed set), `ExceptionTypeName`, `OccurrenceCount`, and `EmojiName` for custom emoji. | 3.20, 3.12 |
| DD-10 | **No user wording in the domain:** `Write<T>.Unchanged` carries no message; each command's renderer words it. | 3.1 |
| DD-11 | **Ported read models drop EF navigations** (`ICollection<T>`, `Sin?`, `Message?`) for immutable sequences of what the query returned. Phase 5 deletes the rest with the EF entities. | each Phase 3 port, Phase 5 |

## 3. Sections

The phases are in order. Sections inside a phase can run in parallel unless they list a dependency. KIs are listed in
the section that fixes them.

### Phase 0: groundwork (no language-ext yet)

| § | Section | Contents |
|---|---------|----------|
| 0.1 | Save the spike **(done 2026-11-14, 4a3f8ac)** | Commit the spike to `spike/language-ext-v5`. It's uncommitted in `../Grimoire-langext-spike`. |
| 0.2 | KI branches and known-issues **(done 2026-11-14)** | Delete the five unmerged `ki/*` branches and all eight worktrees in `.claude/worktrees/` (C8). Check that `known-issues.md` still lists those branches' KIs as open. Confirm that the custom-command KIs committed in fb1b29e (83–88, 113, 114) are fixed, test each one, and mark them fixed, since the doc still lists them as open. |
| 0.3 | Configuration **(done 2026-11-14)** | Q23, Q23b and SH-1: delete the extra `ConfigurationBuilder` and put a placeholder in place of the tracked password. Finding (tested): the block only beat environment variables for **non-empty** file values, because a chained source treats an empty value as missing. So `main` works, and the risk was this branch's non-empty dev connection string. Rollup defect 1 overstated it. |
| 0.4 | Split the test projects **(done 2026-11-14)** | Create `Grimoire.UnitTests` (no Docker, no network) and `Grimoire.IntegrationTests` (Testcontainers and the fake Discord harness). Move existing tests by what they touch: `Grimoire.Domain.Test.Unit` and the pure Settings tests go to Unit; the DB-backed `Features/*` tests, the Settings DB tests and `Integration/*` go to Integration. Shared fixtures go in a small `Grimoire.Tests.Common` only if both projects need them. Fix Stryker: `mtp` runner, unit project only, solution mode (spec: `specs/0.4-test-project-split.md`). Update CLAUDE.md and the `dotnet test` commands. Tests are moved, not rewritten. |
| 0.5 | Docs, first pass **(done 2026-11-14)** | Part 5, step 1: fix CLAUDE.md's wrong facts, mark the superseded docs, and add `docs/README.md` as an index. |

### Phase 1: foundations

| § | Section | Depends on | Contents |
|---|---------|------------|----------|
| 1.1 | Error and result types **(done 2026-11-15, spec `specs/1.1-error-and-result-types.md`)** | C1, C4 | Add `LanguageExt.Core`, pinned. Add the `Expected` subtypes `NotFound`, `Invalid`, `Forbidden` and `Unavailable`. In one sweep, Domain and Settings domain move to `Fin`/`Validation<Error, _>`/`Unit`. Apply TD-5 (`Create` returns `Validation` only when it can fail) and F-4 (assertions move from `Code` to the case). Retire `GetOrElse` (TD-13). |
| 1.2 | Runtime and boundary **(done 2026-11-15, 63647bb, spec `specs/1.2-runtime-and-boundary.md`)** | 1.1, C2 | Productionise `Grimoire/Functional`: the capabilities, the runtimes and `Has<>`. Command boundary: validate, then defer (TD-11, with a privacy attribute), then run, then render (Q2c colours, Q3 ephemeral refusals, text commands per C11 (public replies, 🔒 for private commands, DM for `/SinLog`), the generic "[ID …]" reply plus an alert for `Unavailable` and defects). Event boundary and worker boundary, with the run summary ported and F-9. A fake runtime for unit tests. |
| 1.3 | Data access **(done 2026-11-15, spec `specs/1.3-data-access.md`)** | 1.2, C3 | Dapper type handlers (strongly typed ids, `jsonb`), `Sql` values, transactions, a retry schedule only for idempotent reads, and a non-retrying streaming path (Q28 → `IAsyncEnumerable` through `IO`). Postgres errors map to `Unavailable` (Q1) at this one edge. Pattern for SQL tests in the integration project. |
| 1.4 | Discord edge **(done 2026-11-16, ed32d54, spec `specs/1.4-discord-edge.md`)** | 1.2 | TD-12 lookups (NotFound, Invalid, Forbidden, Unavailable). SH-15 retry split (Q25). SH-10 one log message record with the event's time (Q26). LOG-2 log gate on `GuildLog` (Q26b). KI-54. |
| 1.5 | PluralKit **(done 2026-11-16, 20fffa8, spec `specs/1.5-pluralkit.md`)** | 1.4 | SH-2 token bucket with a small queue (Q24), the deleted-member branch (Q37), LOG-3 and LOG-4. KI-101, KI-111. |
| 1.6 | Telemetry **(done 2026-11-16, 2a1c681, spec `specs/1.6-telemetry.md`)** | 1.2, 1.3, 1.4 | OpenTelemetry traces and metrics, exported over OTLP. **Traces:** the command, event and worker boundaries each open a root span (command or event name, guild id, outcome case). The database, Discord, PluralKit, settings and cache capabilities open child spans, so a failed command's trace shows which step failed and why. Npgsql's and `HttpClient`'s own instrumentation adds the SQL and REST detail. **Metrics:** duration histograms for commands, events, worker ticks and each capability call; counters by outcome case (`Invalid`, `NotFound`, `Forbidden`, `Unavailable`, defect); gauges for the outbox backlog, the cache hit rate, the PluralKit queue and the guild log queue. **Logs:** Serilog logs carry the trace id. The "[ID …]" in the generic error reply becomes the trace id, so a user's report leads straight to its trace. No message content or names in spans or tags (defect 9). **Owner, 2026-11-14:** the backend is `grafana/otel-lgtm` on the owner's home server, which has plenty of storage, so retention can be long. Grafana's UI goes behind the existing Nginx Proxy Manager (TLS plus an access list or Grafana login). **The bot runs on DigitalOcean App Platform and the backend at home** (owner, 2026-11-16). App Platform has no sidecars and wipes its disk on every deploy, so the bot exports straight to home over OTLP/HTTP (TLS and basic auth through NPM), from background threads with bounded queues that never block it. A home outage longer than a few minutes loses traces and logs, while metrics recover their totals and App Platform's console logs keep every line with its trace id (spec 1.6, OQ-3). Tail sampling runs in `otel-lgtm`'s own collector and drops only successful worker ticks that did nothing (OQ-2). The error reply's ID is the trace id. Unit tests check spans and metrics with in-memory exporters. |
| 1.6b | Command options on spans, and logs linked to their traces **(done 2026-12-12, 9678a726, spec `specs/1.6b-command-options-and-log-links.md`, approved 2026-12-12 with the suggested answers)** | 1.6 | Amends 1.6. A command's root span gets its options as `grimoire.command.option.*` tags, by type: enums, booleans, numbers, lengths of time, sin, channel, role and message ids; a user option only as given; text never; other types opt in through `ISpanOption`. The "finished" and "Slow command" lines of a ported command move from `CommandHandler` into the command boundary, inside the root span, so Loki links them to the trace (today they're written after the span ends). Sin and role ids are tags, a user option is `given`, the slow-command alert carries the trace id, unported commands get no span until they're ported (OQ-1 to OQ-6) |

### Phase 2: schema before the first deploy (EF migrations, edited in place per Q6, in one chain per C12)

2.0 and 2.1 can run in parallel. 2.2, 2.3 and 2.5 start after 2.0, so they edit migrations in the merged chain. 2.4,
the rehearsal, runs last, after 2.5.

| § | Section | Contents |
|---|---------|----------|
| 2.0 | One migration chain **(done 2026-11-19, 94d2809, spec `specs/2.0-one-migration-chain.md`)** | C12. One migrations-only context that maps both the `public` and `Settings` schemas. (Both contexts already share `public.__EFMigrationsHistory`, spec 2.0; what they don't share is one chain.) The post-`main` migrations of `GrimoireDbContext` and `SettingsDbContext` (`ModelRedesign` onwards, and Settings `Initial` onwards) become one ordered chain, so Settings `Initial`'s copy from the legacy tables runs before anything that changes or drops them. `main`'s deployed migrations stay byte for byte, so production's history still matches. Startup migrates once, with P-3's timeout. The two runtime contexts stay until their features are ported (Phase 5), with no migrations of their own. The two test fixtures stay, both migrating through the chain (OQ-3). EF 10 runs each migration in its own transaction (checked), an input to the squash decision after 2.3 (OQ-2). Dev and test databases are rebuilt. **The spec decides:** where the context lives (Grimoire.Data referencing Grimoire.Settings, or a new migrations project), whether the post-`main` migrations are squashed or kept as steps, and how a check proves the merged chain produces the same schema as today's two chains. |
| 2.1 | Production measurements **(done 2026-11-19, fd3c9c3, spec `specs/2.1-production-measurements.md`, results `measurements/2.1-results.md`)** | Q7: run the size query and the `EXPLAIN` plans from rollup part 6. This sets the time budget for 2.3. **Result:** the first deploy's migrations are estimated at about 6 minutes, the longest statement at about 2 minutes (`XpHistory`), against 30 minutes per statement and two hours in total. Both guards are 0. P-16's compaction is needed (3.14). |
| 2.2 | Settings schema **(done 2026-11-19, a6ebe77, spec `specs/2.2-settings-schema.md`; the production equivalence check is still to run)** | TD-6 settings as JSON per module, with module states in their own `Modules` document (C13) (versioned, with who/when). TD-1 and TD-2 state rows for mutes and locks (they replace `ClosedAt` from 876e460). P-9 bigint. Q6 redundant index pairs. Migration of the legacy data into the new shapes. Decide what the 3 overdue mutes on production become (2.1). |
| 2.3 | Grimoire schema **(done 2026-11-19, 8349ee0, spec `specs/2.3-grimoire-schema.md`; the production copy run is still to run)** | Q8 `Pardon` 1:1 plus `PardonReasonHistory`. Q11/D-19 column drops. Q10/D-20 obsolete types leave the model. TD-9 rename to `ServerDisplayNameHistory`. Q6 index pairs. P-9 bigint with the view recreated: tie-break (defect 23), names from the database (TD-9), 0 XP excluded (Q12b). Q9 string discriminators, rewritten once together with P-9. **Budget (2.1):** no statement over 15 minutes. Fold the `XpHistory."Type"` rewrite into P-9's rewrite of that table (one `ALTER TABLE`), and drop the `IX_XpHistory_GuildId_Xp` pair. Decide what a pardon with no reason becomes (24 of 38). |
| 2.5 | Settings collections as documents **(done 2026-11-19, 4f936fa, spec `specs/2.5-settings-collections.md`; the production equivalence check is still to run)** | C14, DD-2. Rewards, XP exclusions, the message log and spam filter channel overrides, and the diagnostics ignores become versioned `jsonb` documents per guild in Settings `GuildSettings` (or a sibling table; the spec decides), written with 2.2's version race. Settings `Initial`'s legacy copy builds them from `main`'s tables, keeping only what is in force. The append-only tables, `Inherit`, the `Watched…` types and `RewardRemoved` go. `SettingsModule` keeps its public API, as in 2.2. **The spec decides:** one document per collection or fewer, how a reward's level is held before DD-7's `Level` exists, and what the cache entries become (feeds 3.1). |
| 2.4 | Rebuild and rehearse **(done 2026-11-20, 03c63cf, spec `specs/2.4-rebuild-and-rehearse.md`, results `measurements/2.4-results.md`, runbook `docs/operations/first-deploy.md`)**: every check passed on a fresh production backup; about 5.3 minutes estimated for the chain, 2.8 for the longest statement; the dev database rebuilt with no drift. | Rebuild the dev database from `main`'s backup (or empty, OQ-1). Run the one chain (C12) against a copy of production, through the bot's .NET 11 image (OQ-3, OQ-4), with 2.2's, 2.3's and 2.5's deferred checks. The rehearsal is rerun before the deploy (OQ-5). From 2.1: check that autovacuum is on (production's statistics were reset). The runbook ends with `ANALYZE`, plus `VACUUM` on `Messages` and `MessageHistory`. The fallback of migrating from the owner's machine sets `Command Timeout=1800` (spec 2.1 OQ-4). |

### Phase 3: feature ports

Each section ports its slice to `Eff`, implements its decisions and KIs, adds its telemetry (1.6), moves its logic tests to unit tests, and
proposes UX changes in its spec. A ported command swaps `[RequireModuleEnabled]` for `[ModuleGate]` and reads settings
through `Settings<RT>` (spec 3.1); a ported event handler or worker reads a module's documents with `WhenEnabled<T>`. A port lays its feature out by spec 3.5c: one file per action, trigger first.

| § | Section | Decisions | KIs |
|---|---------|-----------|-----|
| 3.1 | Settings service **(done 2026-11-20, 23fdc9a, spec `specs/3.1-settings-service.md`)** | SET-1/2/3 typed cache (one entry per settings document since C13, spec 2.2, and the C14 documents), Q19 1-hour expiry, SET-10 fail-safe, DD-10 (KI-103 fixed by 2.2 and 2.5); also `[ModuleGate]`, the runner's module gate (spec OQ-5), SET-7, and `/settings history` | 105 |
| 3.2 | `/Warn` (the template command) **(done 2026-11-20, e8407c2, spec `specs/3.2-warn.md`)** | Q3b, C10 (reason required), T-1 shape, DD-4 | — |
| 3.3 | Ban, Unban, Kick **(done 2026-11-21, 03c122c, spec `specs/3.3-ban-unban-kick.md`)** | MOD-1/2/3/4, Q30, Q32, KI-03 handoff, MOD-11 leak (defect 8), Q33 publish (in the unported `/Publish`, OQ-1). `/Ban` lost `delete_messages` and `delete_days` (owner, OQ-2b) | 117 (`/Kick`, `/Ban`) |
| 3.4 | Mute processor **(done 2026-11-21, dae89ab, spec `specs/3.4-mute-processor.md`)** | TD-1/3/4 (adds the outbox's retry columns by editing Settings `Initial`, spec 2.2), Q31, KI-55 order, MOD-6, `UserJoinedWhileMuted` replaced | 53, 117 (`/Mute`) |
| 3.5 | Lock processor (channels, threads, voice) **(done 2026-11-22, 02e6e86, spec `specs/3.5-lock-processor.md`)** | TD-1/2/3 (the same retry columns; an expiry records why it ended, which 2.2 dropped), permission capture, Q15 locked-thread handoff. Reuses 3.4's `OutboxRetry`, `ItemFailure`, `OutboxSchedule` and `ModerationDuration` (Q31), and its outbox pattern: record first, the first try inline under a lease (spec 3.4 OQ-1) | 102, 112, 117 (`/Lock`) |
| 3.5b | `ModeratorCall` **(done 2026-11-23, a97d8d5, spec `specs/3.5b-moderator-call.md`)** | Every moderator or admin command starts from one `ModeratorCall` (guild, guild name, `ActingMembers`, the time to the microsecond) in `Functional/Boundary`; the eight moderation requests and `/Settings History` moved onto it, `Settings<RT>.Update` takes it, `BotRank.CanGive` replaces `MuteRoles.CanGive`. Doesn't authorize: the check attributes still do | — |
| 3.5c | Vertical slices **(done 2026-11-23, 24d55f5, spec `specs/3.5c-vertical-slices.md`)** | A pure move of the ported code (Warn, Ban, Kick, Mute, Lock) to one file per action, read trigger → input → request → action; SQL, embeds and telemetry one file per kind per feature; helpers by how far they're shared. `SinSql`, `OutboxBacklog` and `ModerationTelemetry<RT>` move to `Moderation/`'s top level | — |
| 3.6 | Sins **(done 2026-11-25, 12a5fa82, spec `specs/3.6-sins.md`)** | SIN-1..5 and SIN-15 (SIN-6 moved to 3.8, spec OQ-1; SIN-4's two messages done in 3.3), Q8/8b, Q34/34b, Q36 as amended by C11 (text `/SinLog` DMs a non-moderator), DD-1; starts from `ModeratorCall` (spec 3.5b) | 117 (`/Pardon`, `/Reason`) |
| 3.7 | Spam filter **(done 2026-11-25, d4eeba45, spec `specs/3.7-spam-filter.md`)**; also ported `/SpamFilter` (OQ-4) | Q20, Q14b, the spam deletes through 3.5's `BotDeletions<RT>` (Q15's handoff, so the delete log records the bot), Q35/SIN-12 through the mute processor: `MuteActions<RT>.Record` and `Give` with the `System` actor (spec 3.4), replacing `SettingsModule.AddMute` and `Sin.ForMute` | 63, 107 |
| 3.8 | Diagnostics **(done 2026-12-12, fd64de6e, spec `specs/3.8-diagnostics.md`; amended the same day: diagnostics for every module, section 0)** | **The frame is guild-wide** (owner, 2026-12-12): `/Diagnostics Check` loses the Moderation gate and reports one section per module that's on, with the shared code in `Features/Shared/Diagnostics`; Moderation's checks are the only ones ported here, and 3.8c adds the rest. SIN-6 (from 3.6, spec 3.6 OQ-1), SIN-14 moved to 3.18 (spec 3.8, OQ-1; SIN-15 went to 3.6 with `/UserInfo`), the parts of D-23 that are already decided, DD-8 (2.5 added `DiagnosticsTarget` and the `DiagnosticsIgnoreList` document; what is left is the callers). Flag channels without the bot's own overwrite from `/Mutes Refresh` (spec 3.5, section 2.7), which the snapshot already leaves out of the member checks; starts from `ModeratorCall` (spec 3.5b) | — |
| 3.8b | `/Diagnostics Fix` **(done 2026-12-12, 8f3e33f2; owner, 2026-12-12, from spec 3.8's review; spec `specs/3.8b-diagnostics-fix.md`, approved and amended 2026-12-12: section 0, what Discord allows; the implementation's choices are in its section 11.2)** | Depends on 3.8; must land before the first deploy (C9), since 3.8's report and `/Lock`'s refusal already name it. Carries out 3.8's pure `FixPlan` (spec 3.8, section 3.2.2), recomputed when it runs, and shows its progress through 3.8's `Command<RT>.Progress` (a counted update per channel, at most once a second). Resolves every finding whose `Remedy` is `Automatic` (spec 3.8, section 3.2.1), from the modules that are on and the mute role: the bot's member overwrite on every channel it checks (Manage Roles written first on its own, then the rest of `BotOverwrite.Allows`), though Check reports only what its absence breaks (spec 3.8, OQ-4), and the mute role's deny **on every channel it checks, whether or not it leaks today** (owner, 2026-12-12: as Refresh does, so a channel opened up later is already covered); never removes a role's or member's allow. **A channel synced with its category is fixed at the category** (owner, 2026-12-12): Fix gives the category and every channel synced with it the same change, so none is unsynced; a category's mute deny covers both the text and voice sets. Today's Refresh unsyncs every synced voice and stage channel (it denies the text set on the category and the voice set on them), which Fix mustn't repeat. An API edit of a category doesn't change its synced channels (checked by the owner, 2026-12-12); only Discord's client keeps them in step. Checks again and replies with what changed, what failed and what's left by hand, and logs to the moderation log. **Supersedes `/Mutes Refresh`, which is deleted; `/Mutes Create` runs Fix once the role exists**, replacing its two-second follow-up and the spec 3.8 bridge. **The spec decides:** the gate (suggested: Refresh's, Manage Guild for the invoker and Manage Roles for the bot); whether `/Mutes Set` runs Fix too; whether `/Mutes Create` is ported here or reaches Fix through a bridge until 3.18; how Create waits for the new role to reach the cache; whether the bot's member overwrite counts for Discord's Manage Roles exception (spec 3.5, section 11), falling back to its managed role (spec 3.5, OQ-10) | — |
| 3.8c | Logging and Leveling diagnostics **(owner, 2026-12-12)** | Depends on 3.8's frame. New checks, not a port: each is a pure function over `GuildLayout` and its module's documents, read with `Settings<RT>.WhenEnabled`, rendered as one `DiagnosticsSection` of `/Diagnostics Check` (spec 3.8, section 0). **Logging:** each configured log channel (message delete, bulk delete and edit; user join, leave, username, nickname and avatar) still exists, is a channel the bot can post in, and gives the bot View Channel, Send Messages and Embed Links there, plus Attach Files where that log sends files; the same for the moderation log and the public ban log. **Leveling:** each reward role still exists, isn't managed, and is below the bot's highest role; the bot has Manage Roles; the level log channel passes the log channel check. Also reported: settings that point at a channel or role Discord no longer has (the message log and spam filter channel overrides, the XP exclusions, the diagnostics ignore list), which 3.8d removes. Every problem here is fixed by hand. **The spec decides:** the new `Remedy` cases (moving the bot's role above a role, choosing another channel or role, with the command that sets it); which logs send files; whether Custom Commands' role rows are checked here or in 3.17; whether a log channel the bot can't see counts as missing or as not postable | — |
| 3.8d | Weekly scan of configured roles and channels **(owner, 2026-12-12; to explore in its spec)** | Depends on 3.8c's list of what settings point at. The orphan cleanup asked for in November (owner, 2026-11-11): role and channel deletions the bot missed while offline (KI-62, KI-71, KI-78, KI-79) leave settings pointing at nothing, and no command can remove some of them. A worker visits each server about once a week. **Only servers the bot is in,** each confirmed through DSharpPlus's API methods (cache first, then Discord), never by reading the cache alone; a server that's unavailable during an outage is skipped, never taken as left. For each role and channel a setting names that isn't in the layout, it confirms the deletion with a lookup that answers `NotFound` (Discord's 404). It never acts on a failed or empty lookup, so an outage can't wipe settings. Each confirmed item comes off its document (`Settings<RT>.Update`, written by the bot), and the moderation log gets one post listing what was removed. **Servers the bot was removed from keep their settings, frozen** (owner, 2026-12-12), so a server that invites the bot back has them again: nothing deletes settings on leaving. **Except items with an end time, such as locks and mutes** (owner, 2026-12-12, decided). The mute and lock workers keep skipping servers the bot isn't in, so nothing is tried there. Once an item's whole retry window has passed (its end time plus the time its lift would have spent retrying, about 15 minutes by spec 3.4's `OutboxSchedule`), it's **purged**, not kept as Expired, unless the bot rejoined in time; a rejoin before then just lets the worker process it as usual. The longer the bot is away, the more likely the moderators have fixed it by hand, so the row is worth nothing. **The spec decides:** **purging only after the startup download has finished,** since the workers' server list (`JoinedGuilds`) fills in server by server as Discord sends them; today's "empty list, do nothing" guard isn't enough; confirming the removal with one API lookup per server (`NotFound`) before purging, so a cache gap never deletes anything; a Pending mute that never applied (its window counts from its end time too); whether purges are logged on our side (a log line and a counter; the server can't be told). **The spec also decides:** how the week is kept across restarts (App Platform wipes the disk: a row per server, or each server's turn worked out from its id); which documents and collections it covers; whether it posts when it found nothing; whether to record when the bot left a server; telemetry | — |
| 3.5d | Acting members through the API **(owner, 2026-12-12; lands after 3.8)** | Amends 3.5b. `ActingMembers.From` reads the server (`ctx.Guild`) and the bot (`guild.CurrentMember`) from DSharpPlus's cache only, so a missing entry is a null and a crash: the generic reply and an Urgent alert. The owner's rule is to use DSharpPlus's API methods (cache first, then Discord) unless there's a good reason. The entry point copies only ids. The runner reads the invoker and the bot through `Discord<RT>.GetMember`, cache-first through `GetMemberAsync`, before validation, so a failed lookup is the normal outage reply, never a crash; `ModeratorCall.Of` stays pure over what was read. Touches every ported command's entry point by about a line, the runner and `ModeratorCall`. **The spec decides:** where the read sits in the runner (beside the privacy read, before the module gate or after it); how a command that isn't a moderator command opts out; how the server's name and owner are read (`Discord<RT>.GetGuild`, through `GetGuildAsync`); the tests the fake runtime needs | — |
| 3.9 | `MessageCreated` pipeline | Q14, HOT-3/4, Q15's order (the lock check first, no XP or custom command for a message it deletes; 3.7's `CatchSpam<RT>.Run` and its `SpamMessage` copy are ready to move in; 3.5 did the handoff, `BotDeletions`, and moved the lock check to `ThreadLockEnforcement<RT>`) | — |
| 3.10 | Message logging (edit, delete, bulk delete) | The bulk-delete dump is a Markdown file since spec 3.8's UX 13 (each message's text in a code block, through `MarkdownText`); the port keeps it. LOG-5 (Q39), defect 9, defects 12/13, DD-3 (message state); keep `DeleteMessageEvent`'s take of `BotDeletions` (spec 3.5, section 2.6) | 64, 69, 70, 104 |
| 3.11 | User logging and last-known cache | LOG-1 `Diff`, Q17/17b/17d, TD-7, TD-8, TD-9 | 67, 68, 97, 118 |
| 3.12 | Reactions | Q16 single upsert, DD-3 (reaction state), DD-9 (`EmojiName`) | 72 (re-check) |
| 3.13 | Log cleanup worker | Q38/LOG-6, streaming, DD-3 (retry state) | — |
| 3.14 | XP gain and rewards | Q18 cooldown, Q41 (Q41b's minimum level done in 2.5), LVL-5 `PlanRewards`, P-16 ledger compaction (2.1: three members over 50,000 rows) into a new `EarnedCompacted` entry, not `MigratedXp`, which means XP carried over from the previous bot, Anubis (owner, 2026-11-19), DD-5, DD-7 | 74, 75, 76, 109, 117 (`/Rewards Add`) |
| 3.15 | `/Level`, Leaderboard, Award, Reclaim | TD-10, Q12, Q40, LVL-3/7, C11 (🔒 on private text use), DD-7; starts from `ModeratorCall` (spec 3.5b) | 77, 79, 80, 81 |
| 3.16 | Leveling settings and ignores | LVL-12, DD-8 (2.5 added `XpTarget` and `XpExclusions.Excludes`; what is left is the callers); starts from `ModeratorCall` (spec 3.5b) | 73, 78 |
| 3.17 | Custom commands | CC-1..9, Q21 (and dropping `fuzzystrmatch`), Q42–45, C11 (❓ reaction for not found and not allowed), DD-6; starts from `ModeratorCall` (spec 3.5b) | 87 (decide: case-insensitive names). Keep the fixes for 83–86, 88, 113 and 114 |
| 3.18 | Log and moderation settings commands, Modules | SIN-14 (from 3.8, spec 3.8 OQ-1: `ChannelSettingCommand.SetAsync`, the channel setter of the log, level, mod log, public ban log and user command channel settings, reshaped with `BotChecks<RT>.CanPostIn`); `/Mutes Refresh` is gone (3.8b) and `/Mutes Create` is ported and runs `/Diagnostics Fix` (3.8b); `/Mutes Set` and `/Mutes View` remain to port; starts from `ModeratorCall` (spec 3.5b), and adds `BotChecks<RT>.CanPostIn(call, channel, needs)` next to `BotRank` for the log channels' check | 65, 66, 71 |
| 3.19 | Guild sync and invites | DD-6 | 89, 90, 98, 100, 108, 116 |
| 3.20 | Alerts, guild issues, gateway health | The daily warning report's file is Markdown since spec 3.8's UX 13 (samples in code blocks, through `MarkdownText`); the port keeps it. SH-11 (defect 10), DD-3 (alert state), DD-9 | 48, 91–96, 99, 106, 110 |

### Phase 4: .NET 11 and C# 15 (the SDK is installed, 2026-11-19; can be slotted in anywhere after 1.2)

| § | Section | Contents |
|---|---------|----------|
| 4.1 | .NET 11 and C# 15 **(spec `specs/4.1-dotnet-11.md`, approved 2026-11-19)** | **Part A, platform (done 2026-11-19):** every project on `net11.0` (C# 15), `global.json` pinned to SDK 11.0.100 with `latestFeature`, Docker images on 11.0. Packages unchanged. **Part A2, runtime async (owner, 2026-11-19, spec section 12):** `runtime-async=on` for every project through `Directory.Build.props`. **Part B, language (planned; no longer blocked, 2026-12-12):** `closed` on the 14 existing sum types, the closed `GrimoireError` base under `Expected` (C1), the `_ =>` arms removed (T-3, D-23), `CS8509` as an error. The EF `closed` spike is done (no model change). It was held because Stryker 5.0.0 and 5.1.0 couldn't compile `closed` (`CS8652`, spec 4.1 OQ-5). Stryker 5.2.0 can, with no `LangVersion` setting (checked 2026-12-12, spec 4.1 section 11), so Part B now waits only for its turn. Each Phase 3 spec adds its own new sum types to Part B's list. 3.6 adds `SinStanding`, `SinLogQuery` and `PublishPost`; 3.7 adds `SpamVerdict`, `SpamOutcome` and `MuteRecording`; 3.8 adds `MuteRoleState`, `ChannelFinding` and `Remedy`; 3.8b adds `StepResult` and `GuildFinding`. |
| 4.2 | Packages to 11 | EF Core, Npgsql, `Microsoft.Extensions.*`, Serilog, all together, once the Npgsql EF provider (rc.3 on 2026-11-19) and `EntityFrameworkCore.Exceptions.PostgreSQL` (none) have stable 11 releases. Reruns 2.0's SQL check, since a new EF could generate different migration SQL. Checks that `ModerationActorConverter`'s `convertsNulls` (EF internal API, warning EF1001) still reads a `NULL` moderator as System, through the KI-31 tests (`BanTests.ClientBan_TheAuditLogCannotAttribute_IsRecordedAsSystem`, `SinLogTests`), while unported EF readers of sins remain. |
| 4.3 | DSharpPlus nightly-02621 **(owner, 2026-11-20: a separate change, after Phase 3)** | Move DSharpPlus, DSharpPlus.Commands and DSharpPlus.Interactivity from nightly-02614 to nightly-02621 together, the first nightly built for `net11.0`. Checked against the diff (8 commits, `6d4bff4…935176f`): **no open DSP entry is fixed.** #2466 makes the gateway fall back from resume to a full reconnect with backoff during Discord outages (5xx, missing HELLO or READY), but still raises no disconnect, zombie or resume events, so KI-48 stays open. **Breaking for us:** #2482 makes `DiscordChannel.PermissionsFor(member)` internal, which Grimoire called six times; since spec 3.5 three remain (`LiveDiscordIO.PermissionsIn`, the one place ported code asks, `DiagnosticsSnapshotBuilder` and `ChannelSettingCommand`); each becomes `GetPermissionsForMemberAsync(member)`, keeping the cached calculation (`skipCache: false`) on `PermissionsIn`, which the thread-lock enforcement calls per message. `ITransportService` gained `CancellationToken` parameters, which the harness's `FakeGatewayTransport` must match. **Re-check on 02621 and record in `docs/upstream/dsharpplus.md`:** DSP-2 (the two skipped KI-48 tests), DSP-9 (spec 2.4's bad-token repro: `TerminateCurrentFrameAsync` now throws its own `GatewayConnectionException` when not connected), DSP-4 (KI-54's startup window). The spec decides whether to set the new `GatewayClientOptions` (`HelloEventTimeout`, `ZombiedThreshold`, `HeartbeatsBeforeReadyThreshold`, the write retry) or keep the defaults. |

### Phase 5: cleanup

- Remove the EF runtime query helpers, and the EF navigations left on domain records (DD-11). 3.7 moved the spam filter off the EF `Sin` entity, so once its remaining readers are gone, rename 3.6's `SinRecord` to `Sin` (spec 3.6, section 3.1).
- **All EF code moves into `Grimoire.Migrations`** (owner, 2026-11-19). Once nothing queries them, delete
  `GrimoireDbContext` and `SettingsDbContext`. Move the entity configurations (`Grimoire.Data/Configuration`,
  `Grimoire.Settings/Configurations`), the EF value converters and the id conventions into `Grimoire.Migrations`, so
  `GrimoireMigrationsDbContext` declares its own model. Delete 2.0's sharing code: `GrimoireModel`, `SettingsModel`,
  `EntitySetConventions` and `MigrationModelTests`, keeping explicit names only where a Settings table still shares a
  name with a `public` one (none once P-7 drops the legacy tables). The domain's `InternalsVisibleTo("Grimoire.Data")`
  for the `FromDatabase` factories points at `Grimoire.Migrations` instead. `Grimoire.Data` keeps only the Dapper type
  handlers, and may merge into `Grimoire`. The runtime projects drop their EF packages. The spec checks that the moved
  model produces no pending changes against the snapshot. `ModerationActorConverter` drops `convertsNulls` when it
  moves (only the column type matters to migrations), which ends warning EF1001.
- Remove `SettingsModule`'s document bridge, `[RequireModuleEnabled]` and its check (spec 3.1), and move
  `ISettingsIO` from `Grimoire.Settings/Services` to `Grimoire/Functional/Capabilities` once nothing in
  `Grimoire.Settings` depends on it.
- Remove `GenericBackgroundService`, the bridges and the old command helpers (`TryDeferAsync`). (3.5 removed
  `ExpiredItemTriage`, `PermissionsExtensions` and `PermissionValues.LockPermissionsFor`.) Also
  `ModerationDirectMessage`. (3.4 removed `ModerationRank.GetRefusalReasonAsync`; 3.7 removed `Sin.ForMute`,
  `SettingsModule.AddMute` and `GetEffectiveMuteRole`, and made the bridge's two spam override reads `internal`, read
  only by tests, which go with the bridge.) (`IPluralkitService`,
  the 1.5 bridge, goes earlier, in 3.10.)
- Remove the old Discord lookups (`Get…OrDefaultAsync`, `GetUserAvatar`), `DiscordRetryPolicy`, and the old guild
  log classes (`GuildLogMessageBase`, `GuildLogTextMessage`, `GuildLogMessageCustomEmbed`,
  `GuildLogMessageCustomMessage`) with `GuildLog`'s bridge overloads (spec 1.4).
- Delete the integration tests that duplicate unit tests.
- Write the backlog items into `docs/backlog.md`: Q29, the DM-based `/SinLog` (Q36), the UX pass from Q40, and the DSharpPlus upstream report: every open entry in `docs/upstream/dsharpplus.md` (Q17 is DSP-1), reviewed by the owner first.
- Final docs pass (part 5, step 4).

## 4. Test strategy

| Project | Holds | May touch |
|---------|-------|-----------|
| `Grimoire.UnitTests` | Smart constructors, pure decisions, embed builders, state machines (mute/lock transitions), `Diff`, scoring, and whole `Eff` pipelines run against the fake runtime: outages, `Forbidden`, absent members, retries and ordering. | Nothing outside the process. |
| `Grimoire.IntegrationTests` | Every `Sql` value against Postgres (Testcontainers + Respawn). Migrations. Live capabilities against the fake Discord REST/gateway. Command registration, options and checks, slash/text parity, ephemeral flags. PluralKit/HTTP. One end-to-end smoke test per command and handler (C7). | Docker, the fake Discord harness. |

**Mutation testing:** Stryker runs against `Grimoire.UnitTests` only. Each Phase 3 spec records the area's score before and after (`dotnet stryker --since:main`), and surviving mutants in the pure core are treated as missing tests.

A port counts as done when every behavior pinned by the old integration tests is covered by a unit test or a kept
integration test. Each spec lists that mapping.

## 5. Documentation

Conflicts found so far:

- ~~**CLAUDE.md is wrong in four places.**~~ Fixed in 0.5, together with the `SettingsDbContext` name and the feature folders. Line endings are LF everywhere (owner, 2026-11-14): `.editorconfig` set to `lf`, `.gitattributes` added, and the 33 CRLF/mixed files converted.
  - It names `Grimoire.Test.Unit`, which doesn't exist.
  - It says commands use `ApplicationCommandModule`, but the code uses DSharpPlus.Commands.
  - It says the `this.` qualifier is always required, which no longer holds for primary-constructor parameters (Q27).
  - The five-project list is out of date.
- *(Banner added in 0.5.)* **`docs/domain-model/error-result-validation-strategy.md`** describes the native `Result`/`Validation` that C4 removes.
- *(Banner added in 0.5.)* **`docs/domain-model/migration-strategy.md`** says Settings is append-only. TD-1 and TD-6 changed that.
- *(Banners added in 0.5.)* **`docs/domain-model/*` from April** is a review whose findings are now resolved or superseded.
- **`design-decisions.md`** has crossed-out entries (Q13, Q17c) and amendments in place. *(0.5 added a banner listing the plan's overrides; the clean `docs/decisions.md` is step 3.)*
- **The root `README.md` dates from 2024.** *(0.5 fixed its facts: .NET 10 and the configuration keys; 0.3 made its env-var claim true. The full refresh is in Phase 5.)*
- ~~`known-issues.md` listed the KIs fixed in fb1b29e as open.~~ Fixed in 0.2.

Steps:

1. **Phase 0.5:** fix CLAUDE.md. Add a "Superseded by …" banner to the conflicting docs. Add `docs/README.md` as an index that names the current source of truth for each topic.
2. **Phase 1.2 (done 2026-11-15):** add `docs/architecture.md` as the single current description: layers, effects and runtimes, the error model, the boundary rules, and the test strategy. It replaces the domain-model strategy docs.
3. **As sections land:** keep a clean `docs/decisions.md` that holds only the current decisions, merged from review-decisions and design-decisions. Superseded wording moves to an appendix.
4. **Phase 5:** move the finished reviews, the implemented specs and the automation backlog to `docs/archive/`. Refresh the README.

## 6. Spec template (`docs/langext-migration/specs/NN-name.md`)

1. **Scope:** the files, and the decision and KI IDs it covers.
2. **Flow:** the steps from input to the reply or log, as a list or diagram. Mark which steps are pure and which are effects.
3. **Types:** new records and unions, their smart constructors, and the error cases.
4. **Edge cases:** a table of each case, what happens, and the error case and color it gets.
5. **UX suggestions:** wording, ephemerality, embed layout and option changes, each marked "suggested", for the owner to accept or reject.
6. **SQL:** each statement and its test.
7. **Telemetry:** the spans, tags and metrics the section adds, and what a failure looks like in a trace.
8. **Tests:** the unit tests, the integration tests that are kept, and the old tests mapped to their replacements.
9. **Docs to update.**
10. **Open questions.**
