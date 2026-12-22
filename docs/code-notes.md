# Code notes

What the code comments used to say: the reasons, history, decisions, library quirks and test rationale behind specific
code. Comments in the code now hold only the license header and XML docs that describe current behaviour (see
`CLAUDE.md`, Code Style). When a reason or decision about a piece of code needs recording, it goes here or in the
spec or decision document it belongs to.

Entries name code as `Type.Member` with the file path, never line numbers. References such as `spec 3.4`, `DD-1`,
`Q25`, `KI-31` and `DSP-4` point to [`langext-migration/`](langext-migration/plan.md), [
`review/`](review/design-decisions.md),
[`testing/known-issues.md`](testing/known-issues.md) and [`upstream/dsharpplus.md`](upstream/dsharpplus.md); test case
ids (`MOD-`, `SPAM-`, `LOG-`, …) point to the manual test plans in [`testing/`](testing/README.md).

Written 2026-12-03 from the comments removed that day. Where a note and the code disagree, the code wins: fix the note.

## Contents

1. [Domain, data and settings](#part-1-domain-data-and-settings)
2. [The language-ext runtime (`Grimoire/Functional`)](#part-2-the-language-ext-runtime-grimoirefunctional)
3. [Features: moderation](#part-3-features-moderation)
4. [Features: other modules, helpers and the host](#part-4-features-other-modules-helpers-and-the-host)
5. [Migrations, build, deployment and scripts](#part-5-migrations-build-deployment-and-scripts)
6. [Unit tests](#part-6-unit-tests)
7. [Integration tests: moderation and database](#part-7-integration-tests-moderation-and-database)
8. [Integration tests: fake Discord and shared tests](#part-8-integration-tests-fake-discord-and-shared-tests)
9. [Integration tests: harness, custom commands, leveling and logging](#part-9-integration-tests-harness-custom-commands-leveling-and-logging)

## Part 1: Domain, data and settings

### Domain: errors and runtime helpers

#### `Errors` (`Grimoire.Domain/Errors.cs`)

- The four error cases (`Invalid`, `NotFound`, `Forbidden`, `Unavailable`) come from plan C1 and spec 1.1. An error is
  its case plus a message (Q2b). The boundary matches these four; any other `Error` is a defect.
- `Forbidden`'s message names what's missing (TD-12).
- `Forbidden.Refusal` is set only for a Discord refusal of a missing permission in a guild so that a boundary can tell
  the guild how to fix it (spec 1.4, section 3.7).
- `Unavailable` covers Q1: a dependency down. From section 1.2 on, the user sees the generic reply rather than the
  message.
- `Unavailable.From` builds the inner error with `Error.New(message, exception)`, not `Error.New(exception)`: the latter
  turns a `TimeoutException` or an `OperationCanceledException` into language-ext's own expected error and drops the
  exception.
- `ErrorCase`'s fixed codes are not Q2b's per-error code. They exist only because `Expected` needs a code, and
  language-ext's `Is` and `@catch` compare codes.

#### `InvariantViolationException` (`Grimoire.Domain/InvariantViolationException.cs`)

- Used instead of `System.Diagnostics.UnreachableException` so it can't be confused with one thrown by a library.

#### `LinkedEnvIO` (`Grimoire.Domain/LinkedEnvIO.cs`)

- Spec 3.1, section 11. language-ext 5.0.0-beta-78's `EnvIO.New(token: …)` is not safe to dispose while the parent token
  cancels on another thread: the parent's `Cancel()` throws `ObjectDisposedException`. A stress test hit it 5,430 times
  in 20,000 runs, and it surfaced as a failed host shutdown.
- `LinkedEnvIO` owns the registration on the parent and disposes it first. `CancellationTokenRegistration.Dispose` waits
  for a callback that is already running, so nothing cancels the `EnvIO` after it is gone.

#### `FinTaskExtensions` (`Grimoire.Domain/Migration/FinTaskExtensions.cs`)

- A bridge for the language-ext migration (spec 1.1, 3.4): the chain methods `Task<Result<T>>` had, moved onto
  `Task<Fin<T>>` and `Fin<T>` so that callers of the `Task`-based settings services changed only their types.
- Every member is `[Obsolete]` so each use is a build warning to burn down. The Phase 3 ports replace the uses with
  `Eff` pipelines, and Phase 5 deletes the class.
- `OrDefaultDuringMigration` replaces `GetOrElse`; `OrNullDuringMigration` replaces `GetOrElse(() => null)` for code
  that still uses `null` for an absent id.
- The `Task<Fin<T>>.Match(Func<T, Task>, Func<Error, Task>)` overload exists because without it the generic overload
  returns a `Task<Task>`, and `await` would finish before the handler does.

### Domain: entities and values

#### Value `Create`/`FromDatabase` factories (`Grimoire.Domain/Attachment.cs`, `Avatar.cs`, `Invite.cs`, `UsernameHistory.cs`, `CustomCommand.cs`, `XpHistory.cs`)

- Stored rows and Discord's own data are both trusted as they come, so the `Create` factories of `AttachmentUrl`,
  `AvatarFileName`, `InviteCode`, `InviteUrl` and `Username` don't validate.
- `FromDatabase` factories don't revalidate: rechecking stored data would let one legacy row break every query that
  loads it.
- `CustomCommandContent.FromDatabase` reads content as stored: rerunning `Create` would unescape it again on every read.
- `PositiveXpAmount.FromDatabase` and `NegativeXpAmount.FromDatabase` bypass validation for EF Core materialisation;
  database data is trusted after the migration.

#### `AttachmentUrl` (`Grimoire.Domain/Attachment.cs`)

- Rows saved before full signed URLs were stored hold only the file name.

#### `CustomCommand` (`Grimoire.Domain/CustomCommand.cs`)

- `AsNewVersion` copies each role without the link to its version because a role row belongs to one version.
- `BuildRoles` follows `spec-custom-command-role-policy.md`.
- `CustomCommandContent.Create`: slash options can't hold a newline, so the two characters `\n` stand for one. Nothing
  else is unescaped, because a backslash is usually meant literally, as in `C:\temp`.

#### `ModerationDuration` (`Grimoire.Domain/ModerationDuration.cs`)

- The bounds come from Q31 and MOD-5 (spec 3.4, section 3.2). The 1 to 36,500 range keeps an end time computed from it
  from overflowing.
- `MaxAmount` is 100 years in days, matching the commands' `[MinMaxValue(1, 36_500)]`.
- `From` is the one switch over `DurationType`, with its enum guard (T-4).
- `Parse` accepts the forms the owner chose on 2026-11-21.
- `ToString` wording ("1 Minute", "5 Minutes") is spec 3.4, UX 3.

#### `Pardon` and `PardonReasonHistory` (`Grimoire.Domain/Pardon.cs`)

- One pardon per sin, and a second `/Pardon` adds a reason without changing who pardoned or when (Q8, Q8b). The latest
  reason is the one shown (Q8).
- `PardonReasonHistory.Create` truncates the time to the microsecond because .NET keeps 100 ns ticks, which Postgres
  would round away, and the time is part of the key.

#### `ServerDisplayNameHistory` (`Grimoire.Domain/ServerDisplayNameHistory.cs`)

- Introduced by TD-9; it was `NicknameHistory`. Until section 3.11 it records nicknames, as before.

#### `Sin`, `NewSin` (`Grimoire.Domain/Sin.cs`)

- Only the database makes a `Sin` (DD-4). `NewSin` is total, so its factories return it directly (TD-5).
- `Sin.Id` is set by EF Core through field access after the insert, for the PostgreSQL identity column.
- The `Sin` summary used to mention `For…` factories as a bridge for unported EF callers (3.3, 3.4, 3.7). No such
  factories exist on `Sin` any more; the sentence was stale and was dropped.
- `NewSin.At` is truncated to microseconds because it is part of the reason's key.
- `NewSin.Warn` takes a required reason because a warn always has one (C10).

#### `SinRecord`, `SinPardon` (`Grimoire.Domain/SinRecord.cs`)

- `SinRecord` is spec 3.6, SIN-2. It is built only from a row, so a sin exists only with its id (DD-4), and it has no EF
  navigations (DD-11). It is named apart from the EF `Sin` entity, which unported readers still use.
- `SinPardon` follows Q8b. A legacy pardon may have no reason (spec 2.3, OQ-1).

#### `AutoPardonWindow`, `SinStanding`, `SinCounts` (`Grimoire.Domain/SinStanding.cs`)

- `AutoPardonWindow.Default` is 30 years so that, in practice, sins never lapse unless a guild sets a window.
- `AutoPardonWindow.Of`: on `main`, a setting of 0 meant "at once"; this branch chose the default instead (SIN-53).
- `SinStanding` is DD-1. `SinStanding.Counts` is what Q34 and the spam escalation of section 3.7 use.
- `SinStanding.Of` lets a pardon win over a lapse because a pardon is someone's decision and a lapse only time.
- `SinStanding.Pardoned` reports the first pardon's moderator and time with the newest reason (Q8b).
- `SinCounts` is SIN-5. Callers choose which sins to count (Q34).

#### Strongly-typed ids (`Grimoire.Domain/StronglyTypedIds.cs`)

- The ids implement `IComparable` so they can key language-ext's sorted `Map` and `Set` (spec 2.5).
- `SinId` uses `long`, not `ulong`, because its column is a PostgreSQL `bigserial`. Switching to `ulong` would silently
  truncate any id above `long.MaxValue` on a round trip through EF Core.

#### `XpHistoryEntry` and subtypes (`Grimoire.Domain/XpHistory.cs`)

- `RawXp` is the raw `Xp` column. Use the typed `Xp` property on a concrete subtype when possible; use `RawXp` for EF
  Core aggregate queries across all subtypes.
- `ReclaimedXp.ModeratorId` is optional because older rows may not have recorded one.
- `MigratedXp` is XP carried over from Anubis, the previous bot. It has no factory because no new migrated entries will
  be created.
- The time column is `At` (`TimeOut` until spec 3.14): it is when the entry was made, and the cooldown is worked out
  from it. DomainReview #23 is settled by spec 3.14's OQ-1.
- Ported code writes and reads entries as `XpEntry` (`Grimoire.Domain/XpEntry.cs`); `EarnedCompacted` is compaction's
  sum of older earned rows, kept apart from `MigratedXp` (owner, 2026-11-19).

#### `ReactionEmoji.Standard` (`Grimoire.Domain/Reaction.cs`)

- `Standard.Create` refuses a value starting with `<` to keep the stored form unambiguous: only custom emoji start with
  `<`.

### Data: EF configuration and conventions

#### `EmbedCustomCommandConfiguration` (`Grimoire.Data/Configuration/CustomCommandConfiguration.cs`)

- `main` let a blank colour through. A blank stored colour reads as no colour, since `DiscordColor` can't parse it.

#### `PardonConfiguration`, `PardonReasonHistoryConfiguration` (`Grimoire.Data/Configuration/PardonConfiguration.cs`)

- The key of one pardon per sin is `main`'s key, kept (Q8).
- A reason belongs to its pardon, not straight to the sin: deleting a sin cascades through the pardon.

#### `SinConfiguration` (`Grimoire.Data/Configuration/SinConfiguration.cs`)

- `IX_Sin_UserId_GuildId_SinOn` serves the primary query pattern: filter by user and guild, order by `SinOn`.
- `IX_Sin_ModeratorId_GuildId_SinType` serves moderator stats: group by `SinType` after filtering by actor and guild.

#### `XpHistoryConfiguration` (`Grimoire.Data/Configuration/XpHistoryConfiguration.cs`)

- `RawXp` maps the `Xp` column used for storage and aggregate queries.
- `IX_XpHistory_UserId_GuildId_Xp` serves user-specific queries: filter by user and guild, then aggregate `RawXp`.
- `ReclaimedXp.ModeratorId` shares the `AwarderId` column with `AwardedXp`: `main` stored the moderator of a reclaim
  there, and those rows keep it.

#### `EntitySetConventions` (`Grimoire.Data/Conventions/EntitySetConventions.cs`)

- Spec 2.0. EF registers each `DbSet`'s entity type and names its table after the property at convention level, so an
  explicit `ToTable` still wins. The migrations context has no `DbSet`s, so it does both through this class for each
  runtime context it covers.
- The file is linked into Grimoire.Settings and Grimoire.Migrations, which don't reference each other.
- `FixConstraintNames` exists because EF makes key, index and foreign key names unique across the whole model, ignoring
  schemas. In the migrations context a Settings table that shares a name with a legacy public table (`Mutes`, since spec
  2.5 dropped the Settings `Rewards` and `SpamFilterOverrides`) would get a "1" suffix on one side that the database
  doesn't have. On its own, each runtime model has the same names either way.

#### `ModerationActorConverter` (`Grimoire.Data/Conventions/ModerationActorConverter.cs`)

- The `bigint` column is P-9, spec 2.3.
- `convertsNulls` is what lets a `NULL` column come back as a `System` actor (KI-31). Without it EF never calls the
  converter for a null, and the actor reads back as null.
- `convertsNulls` is EF's internal API, hence warning EF1001. The warning is left unsuppressed on purpose, as a
  reminder.
- Only the unported EF readers of sins need it (`/SinLog`, `/Publish`, `/UserInfo`, until 3.6). Ported code reads the
  column through Dapper and `DatabaseColumns.Actor`.
- Plan 4.2's EF 11 upgrade checks it still works (the KI-31 tests). Phase 5 drops it when the converter moves into
  Grimoire.Migrations, where only the column type matters.
- `ToColumn` and `FromColumn` are separate methods because expression trees can't hold a switch.

#### `StronglyTypedIdConventions` (`Grimoire.Data/Conventions/StronglyTypedIdConventions.cs`)

- One convention replaces a `HasConversion` on each property.
- The file is compiled into both Grimoire.Data and Grimoire.Settings, which share no project, as a linked file.
- Every id is stored as `bigint` (P-9, spec 2.3). Snowflakes stay below 2^63 until about 2084, so the cast keeps order
  and equality.

#### `GrimoireModel` (`Grimoire.Data/GrimoireModel.cs`)

- The model is built in one place so `GrimoireDbContext` and the migrations context can't drift apart (spec 2.0).
- `FixConstraintNames(_ => true)` takes every type because every type in this model is a `public`-schema one; the
  migrations context adds Settings after it.

### Data: Dapper

#### `DapperTypeHandlers` (`Grimoire.Data/Dapper/DapperTypeHandlers.cs`)

- Spec 1.3, section 3.7. The handlers live in Grimoire.Data, not in the bot, because the domain's `FromDatabase`
  factories are internal and visible only to this project.
- Types deliberately left without a handler:
    - enums: Dapper sends their number and ignores handlers for them, so SQL takes `ToString()`;
    - `ModerationActor`: Dapper never hands a `NULL` to a class's handler, so it is read as `long?` through
      `DatabaseColumns`;
    - arrays: handlers don't apply to elements, so `= ANY(@ids)` takes `DatabaseColumns.Ids`' `long[]`.
- `Register` runs once because Dapper's handler table is process-wide.
- Ids are sent as `bigint` even while columns were `numeric(20,0)`: Postgres casts the parameter, so the index is still
  used, and P-9's change to `bigint` needed no change here. Snowflakes stay below 2^63 until about 2084, so the cast is
  exact.
- `RegisterDocument` is TD-6.
- `DateTimeOffsetHandler` exists because Npgsql refuses a `timestamptz` with a non-zero offset and reads one back as a
  UTC `DateTime`.
- `OptionHandler` sets the inner type on a `NULL` parameter so Postgres doesn't have to guess the type of a NULL.

### Settings: EF configuration and rows

#### `GuildSettingRowConfiguration`, `ItemRowConfiguration` and the row configurations (`Grimoire.Settings/Configurations/SettingsRowConfigurations.cs`)

- Guild settings as versioned documents are TD-6 and C13 (spec 2.2, section 6.1).
- The key (`GuildId`, `Document`, `Version`) serves both reads: the latest version of one document, and the latest of
  each of a guild's documents.
- There is no check constraint on `Document`'s values so that a new kind of document needs no migration.
- The three state tables share columns and rules per TD-1 and TD-2.
- The `EndTime` index is filtered to items in force (Q31, widened for TD-4): the expiry poll reads only what is in
  force, and a Pending item can expire too.
- The retry columns are TD-4 (spec 3.4 section 6.1, spec 3.5 section 6.1). They are on every state table so that the
  three read the same way. The `Attempts` default covers the rows from the legacy copy.
- A mute's key is its sin because each mute comes from exactly one sin.
- `IX_Mutes_InForce` enforces at most one mute in force per member.
- Channel locks have no `RoleGone` failure: a lock has no role to lose (spec 3.5, section 6.1).
- `IX_ChannelLocks_InForce` enforces at most one lock in force per channel. Its `GuildId` prefix also serves
  `IsChannelLocked`'s per-guild set.
- A thread lock never retries. Its retry columns exist so the three tables read the same way, and so an Expired lock can
  record that its thread was deleted (spec 3.5, OQ-8).

#### `GuildSettingRow`, `ItemRow`, `MuteRow` (`Grimoire.Settings/Rows/SettingsRows.cs`)

- Spec 2.2, section 3.2. EF maps the rows, not the domain records, because a state union isn't a column. Dapper reads
  the same rows from sections 3.1 and 3.4 on.
- `ItemRow` follows TD-1. Who set an item is on each table's row type because a mute's may be the system (spec 3.7,
  OQ-5) and a lock's is always a moderator.
- The retry columns are TD-4 (spec 3.4 section 6.1, spec 3.5 section 6.1).
- `MuteRow.ModeratorId` is null for a spam mute (spec 3.7).

### Settings: domain

#### `ChannelLock`, `LockOrder`, `NewChannelLock` (`Grimoire.Settings/Domain/ChannelLock.cs`)

- One row per lock moving through `ItemState` is TD-1 (spec 2.2). The retry state is TD-4 (spec 3.5).
- `LockOrder` is Q31, spec 3.5 section 3.3. Its set time is truncated because .NET keeps 100 ns ticks, which Postgres
  would round away, and the time is part of the lock's key.
- `NewChannelLock` can't fail (TD-5): Q31 removed its only rule. A lock on a locked channel keeps the first lock's bits
  (MOD-151).

#### `ThreadLock`, `NewThreadLock` (`Grimoire.Settings/Domain/ThreadLock.cs`)

- One row per lock moving through `ItemState` is TD-1 (spec 2.2).
- An Expired thread lock's failure records a deleted thread (spec 3.5, OQ-8).
- A thread lock is recorded Active and enforced by the bot from the commit (spec 3.5, OQ-1). `NewThreadLock` can't fail
  (TD-5).

#### `Mute`, `MuteOrder`, `NewMute` (`Grimoire.Settings/Domain/Mute.cs`)

- One row per mute moving through `ItemState` is TD-1 (spec 2.2). The retry state is TD-4 (spec 3.4).
- `Mute.SetBy` can be the system for the spam filter's mutes (spec 3.7, defect 28).
- `Mute.MuteRoleId` is empty for legacy mutes, whose role wasn't known.
- `MuteOrder` is DD-4 and spec 3.4 section 3.3: the insert gives the mute its sin.
- `EndTime` on `MuteOrder` and `LockOrder` follows Q31.
- `NewMute.Create` returns a `Validation` because it can fail (TD-5); the self-mute rule is Q32.

#### `ItemState` (`Grimoire.Settings/Domain/ItemState.cs`)

- The state union is TD-1.
- `ItemState.Stored` truncates to the microsecond because a lock's set time is part of its key, and .NET keeps 100 ns
  ticks, which Postgres would round away.
- Nothing wrote `Pending` until the processors of sections 3.4 and 3.5.
- A Pending item can expire before it is applied per TD-4.

#### `ItemFailure`, `OutboxRetry`, `ItemFailures`, `OutboxSchedule` (`Grimoire.Settings/Domain/Outbox.cs`)

- The outbox failures and retry state are TD-4 (spec 3.4 section 3.3). `ItemFailure` was introduced for mutes and shared
  with the locks in section 3.5.
- An outage is never a failure because it isn't the item's fault.
- `ItemFailures` follows spec 3.4 section 3.4 and spec 3.5 section 3.4. `OutboxSchedule` follows TD-4 and spec 3.4
  section 3.4.

#### `LevelingSettingEntry` (`Grimoire.Settings/Domain/LevelingSettingEntry.cs`)

- The curve itself is `LevelCurve` (spec 3.14); `Curve` builds it from the stored settings.

#### `LevelCurve` (`Grimoire.Settings/Domain/LevelCurve.cs`)

- `LevelAt` uses a binary search because the thresholds never go down. Counting up one level at a time would take
  billions of steps for a huge award and freeze the bot; an estimate to skip ahead could land past the answer for small
  Base and Modifier.
- The search widens the range until it holds the first step whose threshold is above the XP, then halves it.
- Thresholds round half to even, as the old code did, so the flattest curve (Base 1, Modifier 1) has levels 2 to 52
  sharing a threshold of 1; `Reached` reports the highest of them.

#### `RewardEntry` (`Grimoire.Settings/Domain/RewardEntry.cs`)

- `MinimumLevel` is Q41b.

#### Value types (`Grimoire.Settings/Domain/Values/LevelScalingBase.cs`, `LevelScalingModifier.cs`, `XpGainAmount.cs`, `XpTimeoutPeriod.cs`)

- `FromDatabase` trusts stored values so that a guild keeps its curve or timeout when a value is outside today's limits,
  as `main` allowed (S-1).
- `XpTimeoutPeriod` is stored as whole seconds (spec 2.2).

#### `Write<T>` (`Grimoire.Settings/Domain/Write.cs`)

- Spec 1.1 and 3.3. Neither case holds wording; each command words an unchanged write itself (DD-10, spec 3.1).

### Settings: documents

#### `SettingsDocument`, `IModuleDocument` (`Grimoire.Settings/Domain/Documents/SettingsDocument.cs`)

- The document kinds are spec 2.2 and TD-6 as amended by C13. The settings collections (`Rewards` onwards) were added by
  spec 2.5 (C14).
- `IModuleDocument` is spec 3.1, section 3.2. Tying a document to its module means the module is never passed separately
  and got wrong.

#### `ModuleStates`, `ModerationConfig` (`Grimoire.Settings/Domain/Documents/GuildConfigs.cs`)

- `ModuleStates` is C13: one document for all six modules, so the check every gated command and event makes reads one
  small document, and a disabled module's own document is never loaded.
- `ModerationConfig.AutoPardon` is spec 3.6, DD-1.

#### `MessageLogOverrides`, `SpamFilterOverrides` (`Grimoire.Settings/Domain/Documents/ChannelOverrides.cs`)

- The override documents are C14, spec 2.5. The spam filter's default (filter when no override) is spec 3.7, section
  3.4.

#### `DiagnosticsIgnoreList` (`Grimoire.Settings/Domain/Documents/DiagnosticsIgnoreList.cs`)

- The document is C14, spec 2.5. `DiagnosticsTarget` is the diagnostics equivalent of DD-8.
- `Targets` uses `Enumerable.Select`, not `Set.Select`: the latter would build another sorted set of targets, and
  targets have no order.

#### `XpExclusions` (`Grimoire.Settings/Domain/Documents/XpExclusions.cs`)

- The document is C14, spec 2.5. `XpTarget` is DD-8. A channel exclusion covering its threads is X-12.
- `ExcludesMessage` walks the message's whole parent chain (thread, channel, category), bounded by the chain's size
  so a loop in bad data can't spin (spec 3.16, KI-73). A forum needed nothing new: its posts are threads, whose parent
  is the forum.
- `Targets` uses `Enumerable.Select`, not `Set.Select`, for the same reason as `DiagnosticsIgnoreList.Targets`.

#### `LevelRewards`, `RewardChange` (`Grimoire.Settings/Domain/Documents/LevelRewards.cs`)

- The document is C14, spec 2.5.
- `RewardChange` is decided against the version the write replaced so that a reply can't be wrong after a race (spec
  2.5, UX change 1).

#### `DocumentWrite`, `WritePlan` (`Grimoire.Settings/Domain/Documents/DocumentWrite.cs`)

- Spec 3.1, section 3.3. `WritePlan` is pure so that the write loop's only effects are SQL.
- `DocumentWrite.Plan` compares with `EqualityComparer<T>.Default` because on a generic `T`, `==` compares references,
  so every write would count as a change (the bug spec 2.2 found).

#### `SettingsJson` (`Grimoire.Settings/Domain/Documents/SettingsJson.cs`)

- Spec 2.2, section 3.1. The encoding is shared by EF and by Dapper's `RegisterDocument` (from section 3.1).
- Snowflakes are strings because JavaScript readers round numbers above 2^53 (OQ-3).
- `Parse` throws on a document that doesn't parse because reading it as defaults would quietly turn a guild's modules
  and logs off (spec 2.2, section 3.2).
- `SnowflakeConverter` reads and writes property names so a snowflake can key a `Map` (spec 2.5): an object's property
  names are strings, like the values.
- `RewardMessageConverter` reads through `FromDatabase` so a stored message outside today's limits still reads (S-1).
- The `Map` and `Set` converters are spec 2.5. `Map` keeps its keys sorted and compares by value, so the same content
  always writes the same JSON and a document's "unchanged" check works.

#### `Provenance` (`Grimoire.Settings/Domain/Documents/SettingsVersion.cs`)

- Spec 3.1, section 3.8. `Copied` versions came from `main`'s tables through the legacy copy (specs 2.2 and 2.5), which
  wrote `SetBy` 0 and `SetAt` 0001-01-01 because neither was known.
- `FromDatabase` is the only place the sentinels become `Copied` (DD-6).

### Settings: services and cache

#### `ISettingsIO` (`Grimoire.Settings/Services/ISettingsIO.cs`)

- Spec 3.1. The interface lives in Grimoire.Settings, not with the other capabilities in Grimoire, because the bridge
  (`SettingsModule`) depends on it and this project can't reference Grimoire.

#### `SettingsModule` (`Grimoire.Settings/Services/SettingsModule*.cs`)

- The settings API for unported code (spec 3.1, section 2.5). The mute methods the unported callers still need stay on
  EF (spec 3.4); the lock methods went with section 3.5. Phase 5 deletes the bridge.
- `UpdateDocument` is TD-6; the result-returning overload is spec 2.5.
- `Bridge` turns a defect into `Unavailable` as before section 3.1, because the old reply helpers show an error's
  message and a defect's message is an exception's (spec 3.1, section 2.5). Ported code reads through `Settings<RT>` and
  sees the defect.
- `ExecuteSafelyAsync` was the IO edge for the remaining EF code (mutes and locks, until 3.4 and 3.5); the exception is
  kept for the log per Q1.
- `IgnoreXpAsync` returning only newly excluded targets is X-12. When none are new, nothing is reported as changed.
- `GetLevelingSettings` trusts stored values (S-1), so a legacy value outside today's limits keeps the guild's curve.
- `SetRewardAsync` reporting which change it made is spec 2.5, UX change 1.
- `IsLogChannelSet` counts a failed lookup as no because the publisher would make the same lookup and drop the log too.
- `GetAllOverriddenChannels`, `GetAllSpamFilterOverrideAsync` and `GetAllIgnoredItems` return a failure, not an empty
  collection, so a caller can't mistake an outage for "nothing set" (spec 2.5, OQ-4).
- `GetSpamFilterOverrideAsync` and `GetAllSpamFilterOverrideAsync` are read only by tests since spec 3.7: the spam
  filter and `/SpamFilter View` read the document through `Settings<RT>`.
- `RemoveDiagnosticsIgnoredItemsAsync` returns `NotFound` when none were ignored, as before spec 2.5.
- `RemoveDiagnosticsIgnoredRoleAsync` exists because a deleted role can't be picked in `/Diagnostics Ignore Remove`, so
  it would stay on the list for good (KI-62). `setBy` is the bot because a version needs a who.
- The `SettingsModule.Moderation.Items.cs` partial is TD-1 (spec 2.2, section 2.4). The state changes moved to the
  ported SQL (specs 3.4, 3.5); the last one, the spam filter's `AddMute`, went in spec 3.7.
- `SetModuleState` changes only the Modules document (C13).

#### `SettingsCache` (`Grimoire.Settings/Helpers/SettingsCache.cs`)

- Spec 3.1, section 3.4. Thread locks keep their own in-memory index (spec 3.5), not this cache.
- `Duration` is Q19. It bounded SET-9 (a fill that overlapped a write kept the old value) to an hour until KI-119's
  version check, below, closed it.
- `FailSafeMaxDuration` is SET-10 (OQ-4).
- `Document` keys one entry per guild and document (C13, C14), so a disabled module's document is never cached.

#### `SettingsServiceRegistration` (`Grimoire.Settings/SettingsServiceRegistration.cs`)

- Spec 3.1, section 3.4. The 1-hour expiry is Q19 and the 1-day fail-safe SET-10.
- There is no distributed cache level because cached documents are immutable records shared by every reader.

#### `SettingsModel` (`Grimoire.Settings/SettingsModel.cs`)

- The model is built in one place so `SettingsDbContext` and the migrations context can't drift apart (spec 2.0).
- `Configure` puts each table in the `Settings` schema explicitly because the migrations context's default schema is
  `public`. Settings has no sequences or owned types, the other things a default schema would place.

## Part 2: The language-ext runtime (`Grimoire/Functional`)

### Boundaries

#### `ModuleGateAttribute` (`Grimoire/Functional/Boundary/ModuleGateAttribute.cs`)

- The gate is spec 3.1, section 2.4. `CommandRunner` enforces it rather than DSharpPlus so that a failed settings
  lookup takes the boundary's outage path.
- It is the only module gate: spec 3.18 removed `[RequireModuleEnabled]` and its check with the last commands that used
  them.

#### `Replies` (`Grimoire/Functional/Boundary/Replies.cs`)

- `Replies.Refusal` puts each distinct message on its own line (UX-1) and has no title (UX-4); its colour rule (red
  for `Invalid` or `Forbidden`, yellow when every error is `NotFound`) is Q2c.
- `Replies.Generic` says nothing about the cause under UX-2.

#### `Reply` (`Grimoire/Functional/Boundary/Reply.cs`)

- Later pages go out as follow-ups with the reply's visibility (KI-30, KI-113).
- The log posted after the reply is T-1; it is timestamped with the time the command ran under Q26.

#### `BotRefusals` (`Grimoire/Functional/Boundary/Boundary.cs`)

- `BotRefusals` (the guild-issue half of a Discord refusal) is spec 1.4, section 3.7.

#### `ModeratorCall` and `ActingMembers` (`Grimoire/Functional/Boundary/ModeratorCall.cs`)

- `ModeratorCall` is spec 3.5b; `ActingMembers` is spec 3.3, section 3.2; `BotRank` is spec 3.5b.
- `ModeratorCall.At` is truncated to the microsecond. Discord's times count milliseconds, so the truncation only
  matters to a key compared with what Postgres stored.
- `ModeratorCall.Of` checks the guild even though `[RequireGuild]` makes the failure unreachable: the check keeps
  each request's `Validate` total.
- `ActingMembers.ModeratorName` exists for audit-log reasons because the audit log shows a mention as a raw id.

#### `CommandRunner`, `CommandOutcomes` (`Grimoire/Functional/Boundary/CommandRunner.cs`)

- The runner never throws to DSharpPlus under plan C2. Data-dependent privacy is TD-11.
- `CommandRunner.Execute` lifts the privacy function into the effect (`Pure(unit).Bind(...)`), so a throw while
  building the privacy effect is a defect inside the boundary, not an exception to DSharpPlus.
- The boundary effect itself only fails when the run was cancelled before it could report, or a logging call failed;
  `CommandRunner.Execute` then logs and classifies the error itself.
- `CommandOutcomes.Of` returns `Success` for unported commands, which don't use the runner yet.

#### `CommandBoundary` (`Grimoire/Functional/Boundary/CommandBoundary.cs`)

- The command boundary is spec 1.2, section 2.1; its module gate is spec 3.1, section 2.4; its root span is spec 1.6.
  The module-disabled refusal raising no guild issue is spec 3.1, OQ-6.
- When the privacy read fails, nothing is known about the privacy yet, so the boundary answers publicly; on slash,
  `RefusalDelivery` makes the refusal ephemeral anyway.
- `[ModuleGate]` requires `[RequireGuild]` (a unit test checks), so only a misconfigured command reaches the gate
  outside a guild.
- The input and the act are lifted into the effect so a throw while building them is a defect like any other.
- A failed reply isn't retried (Q25): the act's work is already done.
- Refusals and the generic reply are ephemeral on slash even for a public command (Q3).
- An outage or a defect is logged and alerted before the reply because the reply is the step most likely to fail.

#### `Invocation`, `Privacy`, `DeliveryRules` (`Grimoire/Functional/Boundary/Invocation.cs`)

- `Invocation` holds no Discord type a test can't construct under plan C5.
- Both private cases being ephemeral on slash, and `[PrivateReply]`, are TD-11. The 🔒 reaction on a private text
  command is plan C11.
- `DeliveryRules.For` has no `_` arm (spec 4.1 Part B): the two private cases match any `InvocationKind` after the
  slash arm, so the switch is complete over the closed `Privacy` without naming the enum's values.

#### `CommandOutcome`, `Outcome` (`Grimoire/Functional/Boundary/Outcome.cs`)

- `CommandOutcome.CheckFailed`, `ParseError` and `BotMissingPermissions` are set by `CommandHandler`, for failures
  DSharpPlus reports before the command method runs, or for unported commands.
- The span tag from the outcome came in section 1.6. The tags read from `Outcome.WorstOf` are spec 1.6, section 3.3.
- Any error that isn't one of the four Grimoire cases is a defect: plan C1. The `_ => Defect` arm of `Outcome.CaseOf`
  is that rule itself, not a hidden case.
- Some language-ext errors (`Errors.None` among them) iterate as nothing at all; `Outcome.Classify` still calls them a
  defect.

#### `EventBoundary`, `EventRunner` (`Grimoire/Functional/Boundary/EventBoundary.cs`)

- The event boundary is spec 1.2, section 2.2; its root span is spec 1.6. Handlers build their effect from a Grimoire
  record copied out of the event args (C5).
- A `NotFound` from a handler means the thing was deleted while the handler ran: there's nothing to do and nothing to
  report, so it's only logged at debug.

### Capabilities

#### `LiveCommandIO` (`Grimoire/Functional/Capabilities/LiveCommandIO.cs`)

- Nothing that creates a message is retried (Q25): past Discord's 3-second window a retry of the initial response or
  the defer can't succeed, and a retried follow-up or DM could post twice. Error mapping through `DiscordErrors` is
  spec 1.4.
- `LiveCommandIO.Refuse` deletes a deferred response before following up (KI-21): a follow-up straight after a defer
  only edits the deferred response, which keeps the defer's visibility, so an ephemeral refusal would otherwise show
  with the defer's visibility.

#### Live capabilities (`Grimoire/Functional/Capabilities/LiveCapabilities.cs`)

- The live capabilities are the imperative shell. Each method only builds an `IO`; the work happens when the effect
  runs. A thrown exception becomes an error in the effect, so these classes have no try/catch.
- `LiveLogIO.Write` suppresses CA2254: the template is a constant at each call site and is passed through, not built.
- `LiveAlertIO` and `LiveGuildIssueIO` live in their features (`Alerts/WarningBatch.cs`, `GuildIssues/ReportIssue.cs`),
  as 3.19's capabilities do.

#### Capability interfaces (`Grimoire/Functional/Capabilities/Capabilities.cs`)

- Capabilities are the side effects the bot is allowed to have (spec 1.2). Each is an interface whose methods return
  `IO<A>`, a description of the effect rather than its result, so nothing happens until a runtime runs it. A runtime
  (`GrimoireRuntime`, `CommandRuntime`) holds one implementation of each, and code asks for the ones it needs through
  `Has<Eff<RT>, ...>` constraints. Unit tests swap in recording fakes.
- `IGuildLogIO` is spec 1.4, section 3.9. `IGuildLogIO.IsLogged` counts a failed settings lookup as no because the
  publisher would drop the log too.
- `IGuildIssueIO.Report` doesn't wait: its callers (the publisher, workers, commands) never depend on the post, and
  the post needs settings and a Discord call.
- `IDiscordIO` is spec 1.4: it takes ids and returns snapshots so pipelines run against a fake.
- `IDiscordIO.SendMessage` is never retried (Q25) because a 502 may come after Discord already posted the message.
- Closed DMs carry no `BotRefusal` because they are the user's setting, not the guild's.
- `IDiscordIO.EditMessage` is spec 3.6; `GrantRole`, `RevokeRole` and `JoinedGuilds` (MOD-6) are spec 3.4;
  `PermissionsIn`, `GetOverwrites`, `SetEveryoneOverwrite` and `DeleteReaction` are spec 3.5.
- `IDiscordIO.PermissionsIn` is the one place Grimoire asks for a channel's permissions, so DSharpPlus 02621's change
  (plan 4.3) is made there only.
- `IDiscordIO.Ban` deletes no messages since the owner's decision of 2026-11-20 (the delete options went). `Ban`,
  `Unban` and `Kick` are never retried (spec 3.3): they are moderation actions the moderator sees.
- `IPluralKitIO` is spec 1.5. `ITelemetryIO` is spec 1.6; it is one capability because a span and its duration metric
  share the outcome.
- `ICommandIO.Refuse` on a deferred slash command deletes the deferred response first (KI-21).
- `IDatabaseIO` is spec 1.3. `IDatabaseIO.Fold` holding the connection only while it runs is Q28; reading bounded pages
  for work that calls Discord per row is P-15.

### Runtime

#### `FunctionalServiceRegistration` (`Grimoire/Functional/FunctionalServiceRegistration.cs`)

- The database capability sharing the host's `NpgsqlDataSource` with the EF contexts is spec 1.3, OQ-1. The telemetry
  wiring is spec 1.6, PluralKit's spec 1.5, the settings cache spec 3.1.

#### `GrimoireEnv` (`Grimoire/Functional/Runtime/Runtimes.cs`)

- Sections added the env's fields in turn: 1.3 (database), 1.4 (Discord, guild issues), 1.5 (PluralKit), 1.6 (telemetry,
  renamed from trace), 3.1 (settings), 3.3 (the ban handoff), 3.5 (the thread lock index, the bot
  deletion handoff) and 3.7 (the spam tracker). Each added a field and a `Has` per runtime.

### Effects

#### Effect modules (`Grimoire/Functional/Effects/Effects.cs`)

- These are the functions feature code calls. Each module is generic in the runtime and names the one capability it
  needs, so a function's where-clause lists exactly the effects it can have: code constrained only by
  `Has<Eff<RT>, ITimeIO>` can't reply to a command, because that call wouldn't compile.
- `GuildLogs<RT>.Post` builds the log only when someone will see it (Q26b, LOG-2).
- `Discord<RT>` is spec 1.4. The retry choice is made per call in `Discord<RT>` so unit tests see it. Calls that create
  something are never retried (Q25).
- `Discord<RT>.GetMember`'s `NotFound` meaning "the member left" and `Effect.OrNone` are TD-12: only `NotFound` means
  gone, so an outage can't pass for an absence.
- `Discord<RT>.SendMessage` and `SendDirectMessage` are never retried because a 502 may come after Discord already
  posted the message, and a retry would post twice (Q25).
- `Discord<RT>.EditMessage` retried is spec 3.6; `GrantRole` and `RevokeRole` retried are Q25 and spec 3.4 (giving a
  role twice changes nothing the moderator sees); `GetOverwrites`, `SetEveryoneOverwrite` and `DeleteReaction`
  retried are spec 3.5.
- `Discord<RT>.Ban` is never retried though Discord treats it as idempotent: a retry after a lost answer would mislead
  the moderator (spec 3.3, section 3.4). `Unban` is never retried because a retry after an unban that went through
  gets a 404, "not banned"; `Kick` because a retry after a kick that went through gets "Unknown Member" (spec 3.3).
- `PluralKit<RT>` is spec 1.5. In `PluralKit<RT>.Ask`, the timeout cancels the call, so a capped lookup ends as
  `Cancelled` too; only the run's own token means shutdown, and anything else was the cap.
- `Telemetry<RT>` is spec 1.6. Features rarely need to open spans, because every database, Discord and PluralKit call
  already has one.
- `Db<RT>` is spec 1.3; writes, transactions and streams are never retried (Q25).
- `Db<RT>.WriteReturning` is spec 3.2, section 3.7. It is never retried (Q25) because a retry after a commit whose
  reply was lost would write twice. A read sent to it is a defect so a read can't go down the write path by mistake.
- `DbCalls` is spec 1.3 and Q25; it is shared with `LiveSettingsIO` (spec 3.1) so the retry rule is in one place.
- `Settings<RT>` is spec 3.1. Module states being one document is C13. A command is gated by `[ModuleGate]` before it
  runs, so its body uses `Settings<RT>.Read`. The `ModeratorCall` overloads of `Update` are spec 3.5b.
- `Effect.When` and `Effect.Unless` exist because a conditional in a query step is target-typed, which Rider reports as
  an ambiguous `SelectMany` although the compiler picks the `Eff` overload. Building the effect either way costs
  nothing.
- `Effect.Require` exists because binding an `Option` directly in a `from` clause fails with language-ext's own
  `Errors.None`, which the boundary treats as a defect.

### Data access

#### `DatabaseRetry` (`Grimoire/Functional/Data/DatabaseRetry.cs`)

- The read retry policy is spec 1.3, section 3.3.
- `DatabaseRetry.Reads` stays under a second in all: a command's user is waiting, a worker's next tick is its retry,
  and a longer outage is better reported than hidden.

#### `Sql` (`Grimoire/Functional/Data/Sql.cs`)

- `Sql` as a value is spec 1.3, section 3.1.
- Whether a statement only reads is part of the value because the Dapper method can't say: an `INSERT … RETURNING`
  goes through `Query`, and retrying it would insert twice.
- `Sql.Name` became the span name in section 1.6.

#### `NpgsqlDatabaseIO` (`Grimoire/Functional/Data/NpgsqlDatabaseIO.cs`)

- `Transaction` begins, runs the body, commits and disposes inside one plain `async` method, with the dispose in
  `await using`, never through language-ext's `Bracket`, `Finally` or an IO step between opening and disposing. In
  beta-78 `Bracket` is `Use(x).Finally(Fin(x))`, and `IOFinal` skips the release twice over (checked in the source
  and a probe, 2026-12-17): `IOFinalAsync` runs it with `Final.RunAsync(envIO)` on the same `EnvIO`, and
  `RunAsync` returns `FromCanceled` before running anything once that token is cancelled; and `IOFinal.Invoke` clears
  `finalShouldRun` before reading a completed task's result, so a use that fails at once (`IO.fail` first) skips it
  too. `Uninterruptible()` on the release doesn't help: the outer `RunAsync` returns before reaching it. A skipped
  release left the connection idle in a transaction, holding its locks, until collected: found in spec 3.17 when a
  compaction tick cancelled at a test host's shutdown blocked Respawn (`TransactionCancellationTests`, which fail on
  the `Bracket` form). Begin also stays out of IO: the runner stops at the next step once the token is cancelled,
  which would lose a session just opened.
- A commit that succeeds just before cancellation can still report the run as cancelled; the transaction is
  committed. This was so before.
- The live database capability is spec 1.3.
- The transaction's release step only disposes the session: disposing an Npgsql transaction that wasn't committed
  rolls it back.

#### `DatabaseErrors`, `DatabaseException` (`Grimoire/Functional/Data/DatabaseErrors.cs`)

- `DatabaseErrors` is Q1 and spec 1.3, section 3.6; keeping row and parameter values and Postgres's `Detail` out of
  `DatabaseException` is section 3.6.1. The span tags on `DatabaseException` came in spec 1.6.
- In `DatabaseErrors.Kind`, a `query_canceled` that isn't from the run's token is a statement timeout, and an
  `OperationCanceledException` that isn't from it means Npgsql gave up on its own. Npgsql marks a lost or refused
  connection and a timeout (an inner socket, IO or timeout exception) transient.
- `serialization_failure` and `deadlock_detected` are not transient because only reads are retried, and these need a
  write or a serializable transaction, which aren't.
- `DatabaseErrors.Messages` walks the inner-exception chain because the socket or timeout exception says what really
  failed.

### Discord

#### `DiscordRetry` (`Grimoire/Functional/Discord/DiscordRetry.cs`)

- The schedule of `DiscordRetry.Reads` (three retries, under 4 s) is spec 1.4, OQ-2. Calls that create something are
  never retried under Q25.

#### `DiscordOperation` (`Grimoire/Functional/Discord/DiscordOperation.cs`)

- The operation record is spec 1.4, section 3.3; section 1.6 made `DiscordOperation.Name` the span name too.
- `DiscordOperation.IsGuildLookup` (a 403 on the guild lookup means the bot isn't in the guild) is spec 1.4, OQ-9.

#### Snapshots (`Grimoire/Functional/Discord/Snapshots.cs`)

- Snapshots are copies of what Discord said at the time of a lookup (spec 1.4, section 3.2). DSharpPlus's entities
  can't be built in a test (plan C5), so `IDiscordIO` returns these instead, and pipelines that call Discord run
  against a fake. A snapshot isn't a domain entity and isn't stored.
- Each snapshot's `From` is the one place its entity is read; a section that needs another field adds it there.
- `MemberSnapshot.AvatarUrl` takes the guild avatar or the user's from one lookup, not two (SH-4).
- `MemberSnapshot.TopRolePosition` serves the hierarchy checks of sections 3.3 to 3.5; `RolePositions` serves the
  rank check of spec 3.3; `Colour` serves /UserInfo (spec 3.6).
- `MemberSnapshot.RolePositions` and `MemberSnapshot.Colour` are init properties, not positional parameters, so a test
  that doesn't rank anyone needn't build them.
- `MemberSnapshot.DisplayName` is TD-9's display name.
- `MemberSnapshot.TopPositionOf` replaces `DiscordMember.Hierarchy`, which throws (DSP-10).
- `GuildSnapshot` carries the name because the mute expiry's DM names the server (spec 3.4). `BanSnapshot`,
  `AuditLogSnapshot` and `AuditLogAction` are spec 3.3; `OverwriteTarget` and `OverwriteSnapshot` are spec 3.5.

#### Reading DSharpPlus's cache directly (`Grimoire/Functional/Discord/LiveDiscordIO.cs`)

- The rule (owner, 2026-12-12): call DSharpPlus's API methods (`GetGuildAsync`, `GetChannelAsync`,
  `GetMemberAsync`, …), which answer from its cache first and ask Discord only for what it doesn't hold. Reading the
  cache directly misses anything that happens not to be cached, so it needs a reason, recorded here.
- `JoinedGuilds` (`Client.Guilds.Keys`) is the accepted exception (owner, 2026-12-12). The mute and lock workers use
  it every few seconds to pick only servers the bot is in. DSharpPlus has no cache-first method for "which servers
  am I in", and the API equivalent, Discord's paged list of the bot's servers, would be a rate-limited request on
  every tick for what the gateway already keeps current. How the list behaves at the pinned commit (corrected in
  spec 3.8d, section 2.6): READY adds every server at once, each as an unavailable stub with no channels or roles,
  and `GUILD_CREATE` fills each in; a server the bot is removed from while connected leaves it
  (`OnGuildDeleteEventAsync`), one down in an outage stays, marked unavailable; the cache is cleared only when the
  client is built, so a server the bot was removed from while disconnected stays until a restart (DSP-12). So the
  list is "probably joined": before anything is written on the strength of a server being joined, the settings scan
  asks Discord (`ConfirmJoined`), and the stranded items wait for a lookup that says Unknown Guild.
- `GuildsDownloaded` is our own flag (`GuildDownload`, set by `GuildDownloadHandler`), not a DSharpPlus property:
  `GuildDownloadCompleted` fires once per process and DSharpPlus keeps whether it fired private. Since READY fills
  the list with stubs at once, a non-empty `JoinedGuilds` no longer means the download finished; the scan waits for
  the flag. It's never cleared: a reconnect's servers are already cached.
- `Guild` (and so `GetLayout`) fails with `Unavailable` for a cached server that's still an unavailable stub (spec 3.8d,
  OQ-5): its empty channel and role lists would read as "everything deleted". `GetGuildAsync` returns the
  stub from the cache without asking Discord.
- `ConfirmJoined` calls `GetGuildAsync(guild, withCounts: true)`, which skips the cache (DSharpPlus asks REST for a
  guild with counts, then its channels): the one place Grimoire bypasses the cache on purpose, because the question
  is whether the cache is stale. Unknown Guild or Missing Access is `false`; an outage fails, as for any lookup.
- `Existence` reads Discord's codes instead of going through `Classify`: a plain `NotFound` can't tell Unknown
  Channel (10003) or Unknown Role (10011), which mean deleted, from Unknown Guild (10004), which means the scan must
  stop for that server. A 403 is `Hidden`, never deleted. A channel is looked up through `GetChannelAsync`, which
  also answers for threads and channels the bot can't see in the layout; one in another server is `OtherGuild`.
- `ModeratorCallRead<RT>` (spec 3.5d) reads the server and the bot through `GetGuildAsync` and `GetMemberAsync`, but
  takes the invoker from the command's `ctx.Member`. That isn't a cache read: DSharpPlus builds it from the
  interaction's or the message's own payload. With the GuildMembers intent on, an interaction doesn't update the cached
  member (`DiscordClient.UpdateUser`, `DiscordClient.cs:1167` at 6d4bff4d), so `GetMemberAsync` could return roles
  older than the payload's, and the rank checks would use them. The lookup is only the fallback when there's no payload
  member.
- `GetLayout` reads through `GetGuildAsync`, which fills in a fetched guild's channels and their overwrites, and
  `GetMemberAsync` for the bot (spec 3.8, section 3.6).

#### `DiscordFailure`, `DiscordCallException`, `DiscordErrors` (`Grimoire/Functional/Discord/DiscordErrors.cs`)

- `DiscordFailureKind.LibraryFault` is the NullReferenceException inside DSharpPlus's REST client of KI-54 and DSP-4
  (the outage message still names them).
- `DiscordFailure.Message` never holds Discord's `errors` object because it can echo our content.
- `DiscordCallException.Status` and `Code` became span tags in spec 1.6.
- `DiscordErrors.Classify` is spec 1.4, section 3.5; attaching a `BotRefusal` only when the call names a permission and
  a guild is section 3.7.
- A 403 on the guild lookup counting as "the bot isn't in the guild" is provisional until OQ-9's check against real
  Discord. It gets no `BotRefusal`, so no guild issue goes to a guild the bot can't post in.
- Missing Access without a named permission means the bot can't see the channel, so the refusal names View Channel.
- `DiscordErrors.Defect` puts the description in the exception's own message because language-ext rethrows an
  exceptional error's exception while an effect runs and rebuilds the error from it; only the exception's message
  survives.

#### `LiveDiscordIO` (`Grimoire/Functional/Discord/LiveDiscordIO.cs`)

- The live Discord capability is spec 1.4. Treating an already-deleted message or channel as deleted is spec 1.4,
  section 4.
- `DiscordClient` is resolved on first use, as `LiveAlertIO` does, because it depends on the error handler: resolving
  it at construction would be a dependency cycle.
- Sending a message with uploads is never retried (Q25).
- `LiveDiscordIO.PermissionsIn` calls `DiscordChannel.GetPermissionsForMemberAsync` with the default `skipCache:
  false`, which runs DSharpPlus's own calculation over its cache (`PermissionsFor`, internal since 02621) and makes no
  request: the thread-lock enforcement asks for every message in a locked thread (spec 4.3).

### PluralKit

#### `PluralKitProblem`, `PluralKitCallException`, `PluralKitErrors` (`Grimoire/Functional/PluralKit/PluralKitErrors.cs`)

- The problem cases and `PluralKitErrors` are spec 1.5, section 3.4. `PluralKitCallException.Status` became a span tag
  in spec 1.6.
- `PluralKitProblem.Refused` gets a Warning alert because it won't fix itself.
- A defect (`PluralKitProblem.Unexpected`) keeps the description as the exception's own message because language-ext
  rebuilds an exceptional error from its exception while an effect runs (spec 1.4, section 3.13).

#### `PluralKitRetry` (`Grimoire/Functional/PluralKit/PluralKitRetry.cs`)

- The lookup's time budget is spec 1.5, section 3.6.

#### `LivePluralKitIO`, `DisabledPluralKitIO`, `PluralKitServiceRegistration` (`Grimoire/Functional/PluralKit/LivePluralKitIO.cs`)

- The live capability is spec 1.5. The queue gauge fed by `LivePluralKitIO.Statistics` is section 1.6's; the queue
  wait recorded on the lookup's span is the shell's part of that span (spec 1.6, section 3.7).
- `LivePluralKitIO.Limits`: 5 a second is half of PluralKit's published 10 for reads, since PluralKit's docs don't say
  what the limit is per (Q24, spec 1.5 OQ-1). One token every 200 ms with a burst of 2 keeps any second under 7: a
  bucket of 5 refilled 5 at a time would let 10 through when the refill lands mid-second.
- `DisabledPluralKitIO` and the lazy settings read in `AddPluralKit` are KI-101: with a key missing, the HttpClient's
  setup can't throw. The settings are read from the built configuration so that a source added after `AddGrimoire`
  (as the tests do) still counts.
- The PluralKit client adds its `User-Agent` and `Authorization` headers without validation: a user agent the header
  parser dislikes would otherwise throw while the client is set up.

### Settings

#### `LiveSettingsIO` (`Grimoire/Functional/Settings/LiveSettingsIO.cs`)

- The live settings capability is spec 3.1. Running statements through `DbCalls` gives them section 1.3's error
  cases, read retry and database spans.
- `LiveSettingsIO.WriteAttempts` (re-read and re-apply after a lost race) is spec 2.2, section 2.3.
- `LiveSettingsIO.Latest` reads the database, never the cache, because a stale value must not be a write's base.
- Write-through (`LiveSettingsIO.Store`) is OQ-1: the next read is a hit, and fail-safe has the new value to fall back
  on.
- In `LiveSettingsIO.ReadCached` the load runs inside FusionCache's factory as a task, so its error is thrown out as
  an `ErrorException` and turned back into the `Error` by `ToError`; that keeps a cold-cache outage `Unavailable`.
- The cache holds `StoredDocument<T>` so a read can tell an old version from a new one (KI-119, SET-9).
  FusionCache's stampede lock covers factories, not `SetAsync`, and it stores whatever a factory returns: a load that
  read the database before a write and finished after the write's `Store`, or one cut short by the soft timeout that
  finished later in the background, overwrote the newer entry for up to an hour. `Store` records the version in
  `_newest` before caching it; `ReadCached` expires and reloads an entry older than that, up to `ReadAttempts` reads,
  then returns what it has. The record is per process, which is enough with one instance; more instances would
  each miss the others' writes (as the cache already does).
- A load cut short by the soft timeout has no error: it was slow, and it finishes in the background. The stale
  counter's error type is kept bounded: a typed exception's error type, otherwise the outcome case (`Unavailable`,
  `Defect`).

#### `SettingsSql` (`Grimoire/Functional/Settings/SettingsSql.cs`)

- The settings statements are spec 3.1, section 6. The version-checked insert of `SettingsSql.InsertNextVersion` is
  spec 2.2.
- A unit test checks `SettingsSql._documentTypes` against every `ISettingsDocument` in Grimoire.Settings, so a new kind
  can't be left unregistered with Dapper.

### Telemetry

#### `ExportHealth` (`Grimoire/Functional/Telemetry/ExportHealth.cs`)

- `ExportHealth` is spec 1.6, section 3.10. The OpenTelemetry SDK reports dropped data and failed exports only through
  its own EventSources, which is why it listens to them.
- `ExportHealth.OnEventWritten` checks its primary-constructor parameters for null: the listener can be called before
  those
  parameters are usable.

#### `GrimoireSampler`, `UrlRedaction` (`Grimoire/Functional/Telemetry/Sampling.cs`)

- The sampling rule is spec 1.6, section 3.5.
- `UrlRedaction` exists because Discord puts the interaction or webhook token in the URL path, which .NET doesn't
  redact (it redacts query strings only). A token is valid for 15 minutes, so it never leaves the process (spec 1.6,
  section 3.6).

#### `Observed` (`Grimoire/Functional/Telemetry/Observed.cs`)

- Capability spans around every call are spec 1.6, section 3.7.

#### `SpanResult`, `TelemetryTags` (`Grimoire/Functional/Telemetry/SpanResult.cs`)

- `SpanResult` is spec 1.6, section 3.2; `TelemetryTags` is section 3.3.
- `TelemetryTags` reads typed fields only, never a message: a refusal's message is shown to the user and may name
  someone, and Postgres's can quote a value (defect 9).

#### `TelemetryServiceRegistration`, `TelemetryGauges` (`Grimoire/Functional/Telemetry/TelemetryServiceRegistration.cs`)

- Telemetry registration is spec 1.6, section 3.10. Export goes straight to the home server because App Platform has
  no sidecars. A full exporter queue dropping the newest data is OQ-3.
- The exporters use HTTP with protobuf so the path is the standard `/v1/traces` under the endpoint and a reverse proxy
  can route it.
- The Serilog OTLP sink suppresses instrumentation for its own requests: they are not Grimoire's work, and the sampler
  would drop them anyway.
- The gauges are spec 1.6, section 7. They are registered once the host starts because their sources are singletons
  resolved on first use. The spam-tracker gauge is spec 3.7 (its description string still says "(spec 3.7)").

#### `LiveTelemetryIO`, `GrimoireMetrics` (`Grimoire/Functional/Telemetry/LiveTelemetryIO.cs`)

- The live telemetry capability is spec 1.6, section 3.4; the instruments are section 7; the command metric recorded
  from where DSharpPlus reports a command finished is section 3.7.
- A span runs its body inside one async method because `Activity.Current` is an `AsyncLocal`.
- Before section 1.6 the error id was always 10 random hex characters; it is now the trace id inside a span.

#### `Operation`, `Counter`, `TelemetryNames` (`Grimoire/Functional/Telemetry/Operations.cs`)

- Operations are what a span is about, as data (spec 1.6, section 3.1). Pure: the live capability turns them into
  activities and measurements. Nothing in them may hold content, a person's name, SQL text or a user id (defect 9).
- An item's key goes in a tag, not the span name, so span names stay bounded.
- Settings spans ("settings Modules.Read") are spec 3.1, section 7.
- Ids go on tags as text because an exporter would otherwise send a `ulong` past `long`'s range as a double.
- The counters came with their sections: `SettingsStale` spec 3.1, `ModerationActions` spec 3.2, `BansRecorded`
  spec 3.3, the mute transitions and restores spec 3.4, the lock transitions and thread-lock enforcement spec 3.5,
  `SpamCaught` spec 3.7.
- `TelemetryNames` is spec 1.6, section 7; the duration buckets (5 ms to 30 s) are section 3.10.

### Workers

#### `WorkerState`, `Backoffs`, `RunStats` (`Grimoire/Functional/Workers/WorkerState.cs`)

- A worker's in-memory state is immutable values with pure transitions. `EffectBackgroundService` holds one
  `WorkerState` in an `Atom` (plan C6). The rules are those of the old `GenericBackgroundService` and `RetryBackoff`,
  unchanged.
- `Backoffs` exists so a permanent problem isn't retried every tick. The exponent in `Backoffs.Failed` is capped at 20
  so the shift can't overflow.
- `WorkerState.SeverityFor`: from the third failed tick in a row the task is effectively down, hence urgent. A
  `NotFound` cause (a guild or channel is gone) is expected, so it stays a warning.

#### `EffectBackgroundService`, `Items` (`Grimoire/Functional/Workers/EffectBackgroundService.cs`)

- The worker boundary is spec 1.2, section 2.3; its root and item spans are spec 1.6. A failed item never stopping the
  others is F-9; logging under the worker's own category is F-12.
- The random first delay spreads the workers' first ticks out, so they don't all hit the database at once.
- `EffectBackgroundService.RecordRun` reads the state and then swaps it without a compare-and-swap loop: ticks run one
  at a time, so the read and the swap can't interleave with another tick.
- An outage not counting against the item's backoff is Q38.
- A `Forbidden` item failure sends no alert because a missing permission is expected: the guild hears about it
  through its issue report.

## Part 3: Features: moderation

### Moderation: locks

#### `LockTarget`, `CapturedOverwrite`, `LockPermissions`, `TargetInput`, `ChannelShape`, `BotOverwrite` (`Grimoire/Features/Moderation/Lock/LockTarget.cs`)

- The lock target, captured overwrite and permission rules come from spec 3.5, section 3.2. Text targets (`TargetInput`,
  `ChannelShape`) come from section 2.1.1.
- A thread is locked by deleting what's posted (KI-20).
- A lock changes only the lock set's bits of @everyone's overwrite; every other bit stays as the server has it
  (MOD-153). `LockPermissions.Capture` leaves other bits out because they are not the lock's.
- Voice and stage channels get the voice lock set (KI-56). A category gets both sets because its overwrite reaches the
  text and voice channels synced to it.
- `LockPermissions.IsLocked` and `IsRestored` exist so no request is sent when setting the overwrite would change
  nothing.
- `LockPermissions.ModeratorCan` exists because Discord checks the moderator only in the channel the command is run
  in, so without it a moderator of one channel could lock any other (M-4). It is channel-level on purpose: channel
  moderators may lock their own channels.
- `LockPermissions.BotLacks` follows spec 3.5, section 2.1 and OQ-6. Discord's rule: "Only permissions your bot has in
  the guild or parent channel (if applicable) can be allowed/denied (unless your bot has a MANAGE_ROLES overwrite in
  the channel)", and an administrator bypasses overwrites. A thread needs Manage Messages because its lock deletes
  what's posted.
- `LockPermissions.BotRefusal` reports a guild issue (spec 1.4). `LockPermissions.RemedyFor` asks for a lock bit the
  bot lacks in Server Settings > Roles, or for Manage Permissions in the channel (spec 3.8b, section 0): Fix can't
  give the bot either.
- `LockPermissions.NameOf` spells out names because DSharpPlus's names are the enum's ("ViewChannel").
- `LockPermissions.ToBits` builds the stored bits from the flags rather than by parsing `ToString()` (MOD-14). Every
  lock bit is below 63, so it fits a `bigint`; anything higher can't be a lock bit.
- `ChannelShape` matches only the shape, never a name: DSharpPlus's own channel converter matches names ignoring case,
  which would turn a reason starting with "spam" into a lock of #spam.
- A snowflake has 17 to 20 digits and a length has at most 6 (`ModerationDuration.Parse`), so a channel id and a
  duration can't be confused in text.
- `BotOverwrite` comes from spec 3.5, section 2.7 and OQ-10. Why each permission is allowed:
    - Manage Roles: Discord's exception, so the bot may deny Connect and Speak in a lock (and in the mute role's
      overwrite) without holding them.
    - View Channel: the bot sees what it locks.
    - Send Messages, Embed Links and Add Reactions: a lock's @everyone deny applies to the bot too.
    - Manage Messages: threads take their parent's overwrites, so a thread lock can delete.

### Moderation: mutes

#### `MuteActions<RT>` and its result types (`Grimoire/Features/Moderation/Mute/MuteActions.cs`)

- `MuteApplication`, `MuteWork` and the processor's handling come from spec 3.4, section 3.4; `LiftOutcome` from
  section 2.3; `MuteRecording` and `MuteActions.RecordUnlessMuted` from spec 3.7, section 3.6 and OQ-1.
- A mute for someone not in the server applies if they rejoin before it ends, and an outage doesn't use up a retry
  (TD-4).
- `MuteActions` follows spec 3.4 and KI-55's order: record first, as Pending, then apply. The spam filter has used it
  since spec 3.7 (Q35).
- A Pending mute becomes Active when the role is given (TD-1).
- `MuteRoles.Candidates` tries the recorded role first so a changed mute-role setting doesn't strand a mute's role
  (MOD-116, MOD-138).
- `MuteRoles.Status` is the wording from UX 2. `MuteRoles.Why` words the error from its case because the error carries
  no wording (DD-10).
- `MuteActions.ActivateIfPending` is its own method rather than a conditional in the query so the query's `SelectMany`
  overload is plain to Rider as well as Roslyn.
- `MuteActions.Lift` treats an absent member as nothing to lift (OQ-2): they have no roles to take off, and the mute is
  over anyway. It takes the role off only if the member holds it, since a moderator may already have taken it off by
  hand (MOD-126).
- `MuteActions.Activate` swallows a failed update because the role is on, so the failure doesn't undo the mute.
- `MuteActions.Rethrow` fails at shutdown so a stopping bot doesn't record a false failure.

### Moderation: sins

#### `SinSql`, `FoundSin`, `LatestBan` (`Grimoire/Features/Moderation/SinSql.cs`)

- The sin statements come from spec 3.2, section 6, first used by `/Warn` (3.2), then by 3.3, 3.4 and 3.7 as they
  were ported. The reads (`SinColumns`, `Find`) follow spec 3.6, section 6.1; `ForUser` section 6.2;
  `CountsByModerator` section 6.3 and Q34; `Pardon` section 6.4; `AddReason` section 6.5; `Forget` section 6.6.
- `SinReasonHistory` and `PardonReasonHistory` are both keyed (SinId, SetAt), so "newest" has no tie.
- `SinSql.Insert` returns the database-assigned id (DD-4). `"SinType"` is an `integer` column (Q9's string
  discriminators covered only `XpHistory` and `MessageHistory`), so the type goes as its number, not as `ToString()`.
- `SinSql.LatestBan` serves the unban log (spec 3.3, MOD-42).
- `SinSql.Find` reports whether the sin's mute is in force (spec 3.6, OQ-4). `FoundSin.Published` serves UX 5.
- `SinSql.ForUser` has no time window because a sin's standing is decided in one place, `SinStanding.Of` (DD-1), and
  one user's sins in one guild are few. `SinSql.MutesSince` (spec 3.7, section 6.1) leaves the standing to
  `SinStanding.Of` for the same reason.
- `SinSql.Pardon` adding a reason to an existing pardon is Q8.
- `FoundSin.ShownName` falls back to the mention when the user has no username history (KI-33).

### Moderation: spam filter

#### `SpamMessage`, `SpamCheck`, `NotMutedBecause`, `SpamOutcome`, `CatchSpam<RT>` (`Grimoire/Features/Moderation/SpamFilter/CatchSpam.cs`)

- The spam filter is spec 3.7. The flow is section 2.1, `SpamMessage` section 3.1, `NotMutedBecause` section 3.3. It
  replaced the old `SpamEvents` handler and `SpamTrackerModule`.
- It's a step of the `MessageCreated` pipeline (spec 3.9): `Score` decides, and the pipeline calls `Catch` after the
  message log has saved the message. The step's gate (`MessageGates.SpamFilter`) skips system messages (Q14b,
  defect 15), bots, and webhooks such as PluralKit's proxies (SPAM-31). `SpamMessage.Of` is built from the pipeline's
  `MessageContext`.
- The bot is read through `Discord<RT>.GetBotMember`, and only when a spam verdict finds the mute role (spec 3.9,
  OQ-10): 3.7 copied `DiscordGuild.CurrentMember`, a cache read that's null on a miss.
- `NotMutedBecause.ModerationOff` and `NoMuteRole` come from KI-107 and OQ-3; `MuteRoleMissing` from SPAM-29;
  `CannotGiveRole` from SPAM-27 and SPAM-28.
- A mute in force stands and nothing is recorded (OQ-1).
- The spam mute goes through `/Mute`'s steps (Q35, SIN-12) and follows `/Mute`'s order after the record (spec 3.4):
  the first try at the role, then the DM (Q3b). The escalation follows OQ-2 and DD-1.
- `CatchSpam.Reason` is one value (SIN-10), not a string turned back into a reason.
- `CatchSpam.WithFoundRole` is its own method, not a `Match` in the query, so the query's `SelectMany` is plain to
  Rider.
- The setup checks run before any write so a setup problem records nothing (SPAM-27 to SPAM-29).
- The mod log uses `/Mute`'s embed for a mute (SIN-12, UX 1) and a yellow line otherwise (UX 3, UX 4).
- The delete comes last so a refusal can't cost the DM or the log (M-6), and is announced to the delete log first (Q15).
  A refused delete is the guild's setup problem (UX 5), reported as a guild issue.

#### `LockActions<RT>` and its result types (`Grimoire/Features/Moderation/Lock/LockActions.cs`)

- `LockApplication`, `RestoreOutcome` and `LockWork` come from spec 3.5, section 3.4; `Overwrites` from section 2.1.
- `LockActions` follows spec 3.5 and KI-55's order (record first, then apply), the same pattern as `MuteActions`.
- A queued lock's outage doesn't use up a retry (TD-4). A Pending lock becomes Active when set (TD-1).
- `LockWording` words the error from its case because errors carry no wording (DD-10).
- `Overwrites.BotAllows` exists for Discord's Manage Roles exception: the bot may allow or deny bits it doesn't hold
  when its own overwrite allows Manage Roles.
- Only a channel lock can be Pending; a thread has no overwrite to set (OQ-9). `LockActions.Apply` treats a thread as
  `ChannelGone` for that reason. `LockActions.Restore` skips a thread: such a row is a legacy lock (OQ-9).
- `LockActions.Activate` swallows a failed update because the overwrite is already set, so the failure doesn't undo
  the lock.

#### `MuteSql` (`Grimoire/Features/Moderation/Mute/MuteSql.cs`)

- The mute statements come from spec 3.4, section 6.2. Transitions name the states they move from so a mute only
  moves forward (TD-1).
- `MuteSql.Due` is MOD-6 step 2. `IX_Mutes_EndTime` is partial: its scan covers only mutes in force.
- `MuteSql.InForce` uses `IX_Mutes_InForce`.
- `MuteSql.ActiveInGuilds` serves the startup check (spec 3.4, section 2.5).
- `MuteSql.Record` is spec 3.4, section 2.1; it inserts the sin first to get its database-assigned id (DD-4).
- `MuteSql.RecordUnlessInForce` is spec 3.7, section 6.2 and OQ-1. It reads first so the usual case (a mute in force)
  writes nothing and uses up no sin id; the insert's `ON CONFLICT` closes the race with a `/Mute` that commits in
  between.
- `MuteSql.InsertPendingUnlessInForce`'s `WHERE` must be `IX_Mutes_InForce`'s filter exactly, or Postgres can't infer
  the index for `ON CONFLICT`.
- `MuteSql.Expire`'s give-up failure and `MuteSql.Park` (an absent member uses no try) follow TD-4.

#### `LockSql` (`Grimoire/Features/Moderation/Lock/LockSql.cs`)

- The lock statements come from spec 3.5, section 6.2. Transitions name the states they move from so a lock only
  moves forward (TD-1).
- `LockSql.ChannelDue` is MOD-6 step 2. `IX_ChannelLocks_EndTime` is partial: its scan covers only locks in force.
  `ChannelInForce` and `ThreadInForce` use `IX_ChannelLocks_InForce` and `IX_ThreadLocks_InForce`.
- A thread lock is never Pending and is Active from its commit, with nothing sent to Discord (OQ-1).
- `LockSql.ChannelLatest` lets `/Unlock` finish an expiry that gave up (OQ-7).
- `LockSql.ThreadsInForce` loads the thread-lock index (spec 3.5, section 3.6).
- `LockSql.RecordChannel` is spec 3.5, section 2.1. The new lock keeps the replaced one's captured overwrite (MOD-151).
- `LockSql.ExpireChannel`'s give-up failure follows TD-4. `LockSql.RemoveChannel` stores the reason (UX 4).

#### `LockProcessor`, `LockProcessing<RT>` (`Grimoire/Features/Moderation/Lock/LockProcessor.cs`)

- The lock processor is spec 3.5, section 2.4. It replaced `LockBackgroundTasks`. `LockProcessing` mirrors
  `MuteProcessing`.
- Before the guild download there's nothing the bot can reach, so a tick with no joined guilds keeps everything for
  later.
- An outage uses up no retry; a refused restore is retried at about 1, 5 and 15 minutes, then given up (TD-4).
- A deleted channel can't be locked, and never will be, so its lock ends at once. A deleted channel at the lift has
  nothing to restore and no one to tell (MOD-182).
- `LockProcessing.ReapplyNewer` handles an expiry that lost a race to a newer lock (spec 3.5, section 2.4; spec 3.4's
  OQ-5).
- The expiry announcement in the channel is a message, so it is never retried (Q25).

#### `MuteProcessor`, `MuteProcessing<RT>` (`Grimoire/Features/Moderation/Mute/MuteProcessor.cs`)

- The mute processor is spec 3.4, section 2.3. It replaced `MuteBackgroundTasks`.
- Before the guild download there's nothing the bot can reach, so a tick with no joined guilds keeps everything for
  later.
- An outage uses up no retry; an absent member's mute waits for them and uses up no try; a refused lift is retried at
  about 1, 5 and 15 minutes, then given up (TD-4).
- A refusal or a missing role is the guild's to fix, which is why the guild is told.
- A mute that never applied ends without a DM (UX 5).
- Nothing to lift: the member left (OQ-2) or the role is gone (MOD-136).
- `MuteProcessing.ReapplyNewer` handles an expiry that lost a race to a newer mute (spec 3.4, section 4; OQ-5).
- `MuteProcessing.GuildName` falls back to "the server" because the DM never fails.

#### Lock argument converters (`Grimoire/Features/Moderation/Lock/LockArguments.cs`)

- Text puts the target first, as `/Mute` does (owner, 2026-11-21; spec 3.5, section 2.1.1): `!lock [#channel] 2h
  [reason]` and `!unlock [#channel] [reason]`. Slash keeps duration, channel?, reason? because Discord needs the
  required option first.
- DSharpPlus holds one command per name and consumes each word before its converter runs, and a converter can't hand
  a word back (section 2.1.2). That is why these converters never fail: each carries what it read, and the shell puts
  it together.
- A text `!lock #channel` with no length left yields an empty length, which validation refuses with "Give the
  length…".

#### `/SinLog` (`Grimoire/Features/Moderation/Sins/SinLog.cs`)

- `SinQueryType`'s choices are unchanged from before the port.
- `SinLogRange` (Recent/Full, the `show` option) is spec 3.6's revised OQ-3.
- A member's text `/SinLog` goes to their DMs, never a public reply (C11, spec 1.2).
- `SinLogQuery` is SIN-3. `SinLogQuery.ModeratorCounts` counts all time (Q34).
- `SinLogQuery.Of` keeps the enum guard arm on purpose (T-4).
- `SinLogView.Of` takes each sin's standing from `SinStanding.Of` (DD-1).

#### `/Lock` (`Grimoire/Features/Moderation/Lock/LockChannel.cs`)

- `/Lock` is spec 3.5: the flow is section 2.1, the text form section 2.1.1, `LockInput` section 3.1.
- `LockRequest.Validate` is applicative (Q2a); the duration rules are Q31.
- A lock on a locked channel keeps the first lock's captured bits (MOD-151).
- A thread lock is Active from the commit (OQ-1).
- The `channel` parameter is a nullable `TrailingChannel?` because DSharpPlus passes null for an optional struct's
  default, which a plain struct can't take.

### Moderation: bans

#### `BanEventHandlers`, `BanAdded<RT>`, `BanRemoved<RT>` (`Grimoire/Features/Moderation/Ban/BanEvents.cs`)

- The ban event shells copy the ids and hand the effect to the runner (C5).
- `BanAttribution` is spec 3.3, section 3.5. An unattributed ban may still carry its own reason (KI-08, M-10).
- `GUILD_BAN_ADD` is the only writer of ban sins (KI-03; spec 3.3, section 2.1).
- `GUILD_BAN_REMOVE` logs who banned and who unbanned (KI-09; spec 3.3, section 2.2). An unban with no ban on record
  logs nothing (MOD-35).
- Who made an unban outside the bot is a nicety, so any audit-log failure just leaves it out.

#### `MessageFacts`, `SpamState`, `SpamVerdict`, `SpamScore` (`Grimoire/Features/Moderation/SpamFilter/SpamScore.cs`)

- The score is spec 3.7, section 2.2: the pre-port arithmetic, made pure, with the constants unchanged.
- `MessageFacts` is copied by the shell (C5) and holds no Discord types so the scorer is unit-testable (SIN-10, SET-8).
- `MessageFacts.ContentHash` stores a hash instead of the content (SET-8): a few bytes instead of up to 4,000
  characters. `string.GetHashCode` is randomised per process, which is fine for state that dies with the process.
- `SpamState` is one member's points in one guild (Q20).
- `SpamVerdict` is a value rather than a bool and a constant reason (SIN-10).
- `SpamScore.AttachmentPoints` is flat because Discord groups several images into one gallery, so ten are hardly more
  disruptive than one.
- The points reset after a spam verdict so one burst gets one verdict (KI-53).

#### `MuteNotice`, `MuteEmbeds`, `UnmuteEmbeds` (`Grimoire/Features/Moderation/Mute/MuteEmbeds.cs`)

- The embeds are spec 3.4, section 3.7. `MuteNotice` lets `/Mute` and the spam filter build the same embed (SIN-12;
  spec 3.7, section 3.5).
- The mute embed's layout (User, Sin Id, Moderator; then Length, Notified) is the owner's, 2026-11-21. The Channel
  field for a spam mute is spec 3.7's UX 1; the Status field is UX 2.
- The DMs put the server's name in bold (UX 4). The "now in force", "ended before it could be applied" and rejoin log
  lines are UX 5. `MuteEmbeds.ExpiredLog` keeps the pre-port text. The gave-up line is TD-4. `MuteEmbeds.RestoredLog`
  is the startup check's (spec 3.4, section 2.5).
- The yellow unmute embed with an explanation is MOD-118.

#### `MuteEventHandlers`, `MuteRejoined<RT>`, `MuteRestore<RT>` (`Grimoire/Features/Moderation/Mute/MuteEvents.cs`)

- The shells copy the ids and hand the effect to the runner (C5).
- `MuteRejoined` is spec 3.4, section 2.4, replacing `UserJoinedWhileMuted`. Leaving and rejoining doesn't escape a
  mute (owner, 2026-11-21). A Pending mute becomes Active (TD-4); an Active one stays as it is (MOD-128).
- `MuteRejoined.Handle` checks the module gate first (MOD-10) so a guild with Moderation off pays no query per join.
- A mute past its end is the processor's to close (MOD-129, MOD-130).
- `MuteRestore` is the startup check, spec 3.4, section 2.5.

#### `ISpamTrackerIO`, `LiveSpamTrackerIO`, `SpamKey` (`Grimoire/Features/Moderation/SpamFilter/SpamTracker.cs`)

- The tracker is Q20 and C6; spec 3.7, section 3.2. Points are per guild and member (SPAM-32), in memory only, so a
  restart forgets them (SPAM-33).
- The points are never in a cache: `HybridCache` may hand back a copy, which would silently reset every member (SIN-11).
- `Atom.Swap` retries the function on a race, so two messages from one member handled at once both count, and only
  one gets the verdict (KI-53).
- `LiveSpamTrackerIO.IdleFor` is section 2.3. `PruneEvery` exists because the prune walks the whole map.

#### Thread lock enforcement (`Grimoire/Features/Moderation/Lock/ThreadLockEvents.cs`)

- The reaction shell copies the ids and hands the effect to the runner (C5). Its `ReSharper disable` line is there
  because DSharpPlus hasn't finished its nullable annotations. A message has no shell here: it's a step of the
  `MessageCreated` pipeline (spec 3.9).
- `ThreadLockRules` and `ThreadLockEnforcement` are spec 3.5, section 2.5. Enforcement replaced
  `LockedThreadEvents`. Spec 3.9 split a message's enforcement into `Decide` and `Remove`, so the message log can save
  the message in between, and replaced `ThreadPoster` with the pipeline's `Poster`.
- A bot is a member and is exempt only with Manage Messages (KI-12). A webhook, such as a PluralKit proxy (KI-112), is
  never exempt (OQ-3).
- A message's delete is announced to the delete log first (Q15).
- A refused delete is the guild's setup, not the bot's failure, so the handler succeeds.

### Moderation: warns

#### `/Warn` (`Grimoire/Features/Moderation/Warn/WarnUser.cs`)

- `/Warn` is spec 3.2; `WarnRequest` is section 3.3; the flow is section 2. The call's time is the sin's (spec 3.2,
  OQ-3).
- `/Warn` is channel-level on purpose so channel-only moderators can warn: never add a guild-wide gate.
- Validation is applicative (Q2a). There are no hierarchy or bot checks (MOD-66).
- The DM goes before the reply so the reply says how it went (Q3b).

#### `SpamRules`, `SpamEscalation` (`Grimoire/Features/Moderation/SpamFilter/SpamRules.cs`)

- The rules are spec 3.7. Staff exemption: guild-level Manage Channels, Administrator or ownership (SPAM-12); Manage
  Messages doesn't exempt (SPAM-13), nor does Manage Channels in one channel only (SPAM-14).
- `SpamRules.CanMute` checks the role is below the bot's top role (MOD-107). It works from the bot's snapshot alone
  because an event has no `ActingMembers`.
- `SpamEscalation` is spec 3.7, OQ-2, and KI-63. The cap equals the counting window (OQ-2). Only mutes still Active
  count, so a pardoned mute doesn't (DD-1); manual mutes count as well as the spam filter's (OQ-2).
- `SpamEscalation.Length` caps above 10 counted mutes: 2^10 minutes is 17 hours, 2^11 is past the cap, and shifting
  further would overflow.

#### `/SpamFilter` (`Grimoire/Features/Moderation/SpamFilter/SetSpamFilterOverride.cs`)

- `/SpamFilter` is spec 3.7, section 2.4, and OQ-4. Both subcommands need Manage Channels and the AntiSpam module
  (KI-60).
- `Inherit` stores no entry (spec 2.5).
- `SpamFilterOverrideRequest.Validate` is applicative (Q2a). It checks the channel's own guild because a text command
  can name another guild's channel (SPAM-52), and `guild.Channels` holds no threads.
- `Saved` and `Unchanged` reply the same (SPAM-46); the command words both (DD-10). Only a saved change is posted to
  the mod log (KI-60).
- `SetSpamFilterOverride.Wording` keeps the pre-port replies (SPAM-40 to SPAM-44, KI-37).

#### `/Mute` (`Grimoire/Features/Moderation/Mute/MuteMember.cs`)

- `/Mute` is spec 3.4; `MuteRequest` is section 3.1; the flow is section 2.1.
- `/Mute` takes any user, not only a member, so someone who left can be muted for when they return (TD-4, OQ-4).
- One length for slash and text: "5m", "2h", "7d" or "5 minutes" (owner, 2026-11-21).
- Validation is applicative (Q2a): not self (Q32), the duration (Q31), the reason (Q30).
- `MuteMember.RoleAboveTheBot` is MOD-107; its refusal raises the guild issue (spec 1.4).

#### Ban handoff (`Grimoire/Features/Moderation/Ban/BanHandoff.cs`)

- `BanClaim` and `BanHandoff` are spec 3.3, section 3.5.
- The handoff exists because Discord's ban events name only the guild and the user, and every ban the bot makes looks
  like the bot's own in the audit log. So `/Ban` and `/Unban` leave who asked, and the events take it (KI-03, KI-09).
- It is in memory: one instance holds every event of a guild, because sharding puts a guild on one instance.
- `LiveBanHandoffIO` keeps one table per direction (MOD-12), over `AtomHashMap` (C6).
- A handoff entry older than 2 minutes lost its event, so it must not be pinned on a later one.

#### Thread lock index (`Grimoire/Features/Moderation/Lock/ThreadLockIndex.cs`)

- The index is spec 3.5, section 3.6, and C6. It relies on sharding putting a guild on one instance, as `BanHandoff`
  and the XP cooldown do.

### Moderation: publish

#### `/Publish` (`Grimoire/Features/Moderation/PublishSins/PublishSin.cs`)

- `PublishRequest.SinType` follows from what is published, so (Warn, Unban) can't be asked for (SIN-4).
- `PublishPost.Reposted` and `PublishSin.Edit` handle a deleted stored post (KI-36).
- `PublishSin.NoBanLogMessage` is Q33. The "not found" wording is the pre-port text.
- A deleted public ban log channel gets its own message (UX 7); a channel the bot can't see is left to the boundary.
- The post is never retried because it creates a message (Q25).

#### `/Unmute` (`Grimoire/Features/Moderation/Mute/UnmuteMember.cs`)

- `/Unmute` is spec 3.4: the request is section 3.1, `UnmuteCase` section 3.5, the flow section 2.2. It takes any
  user so a waiting mute can be cancelled (OQ-4).
- There is no rank or self check because unmuting is never harmful (the pre-port rule).
- A member holding the mute role with no mute in force has it taken off (MOD-115). A mute whose role no longer exists
  anywhere is cleared with an explanation (MOD-118).
- The role comes off before the record so a refused role leaves the mute in force and the command can be run again
  (MOD-119).

### Moderation: shared

#### `DirectMessageOutcome`, `ModerationDirectMessages<RT>` (`Grimoire/Features/Moderation/ModerationDirectMessages.cs`)

- Moderation DMs are spec 3.2, section 3.4, shared by the moderation commands as they were ported (3.3 to 3.5).
  Unported commands use `ModerationDirectMessage` until they are ported.
- The outcome carries no wording; each command's embed words it (DD-10).
- No DM is tried for a user not in the server (MOD-59) or a bot, since bots can't receive DMs from bots (M-1).
- The DM is never retried because it creates a message (Q25).

#### `/Ban` (`Grimoire/Features/Moderation/Ban/BanUser.cs`)

- `/Ban` is spec 3.3; `BanRequest` is section 3.1; the flow is section 2.1.
- The message-deletion options were removed (owner, 2026-11-20): a ban deletes none of the user's messages, which was
  the default.
- Validation is applicative (Q2a): not self (Q32), the optional reason (Q30).
- `BanUser.RecordTimeout` is the wait for the gateway event, which records the sin (KI-03).
- A user not in the server can still be banned and no rank protects them. Bots are looked up too, since a bot the bot
  can't outrank is refused (MOD-20).
- A failed ban cancels the claim so it can't be pinned on a later outside ban (MOD-11).

#### `SinEmbeds` (`Grimoire/Features/Moderation/Sins/SinEmbeds.cs`)

- The sin embeds are spec 3.6. /Pardon, /Reason and /Forget use one embed for the reply and the log (UX 1, UX 4).
- `TextPages.PageLength` (2048, `Features/Shared/Commands`; moved out of `SinEmbeds` once `/Rewards`, `/Ignore` and
  the spam filter used it) is the pre-port page size. The moderator counts keep the pre-port order (SIN-5).
- Struck-through lines for sins that no longer count are UX 2, UX 3 and UX 8. The pardon embeds are UX 1. The
  published-post note on /Forget is UX 5.

#### `/Unlock` (`Grimoire/Features/Moderation/Lock/UnlockChannel.cs`)

- `/Unlock` is spec 3.5: `UnlockInput` section 3.1, `UnlockCase` section 3.5, the flow section 2.3.
- The unlock reason is UX 4, stored in the row's `RemoveReason` (TD-2).
- Validation is applicative (Q2a).
- `UnlockCase.GaveUp` lets `/Unlock` finish an expiry that gave up (OQ-7).

#### `LockChecks`, `LockChecks<RT>` (`Grimoire/Features/Moderation/Lock/LockChecks.cs`)

- The shared lock checks are spec 3.5, sections 2.1 and 2.3. An id that isn't this server's channel is `NotFound`
  (section 2.1.1).
- The moderator check exists because Discord checks the moderator only where the command ran (M-4).
- The bot check follows section 2.1 and OQ-6. It runs before anything is recorded (KI-04's intent; KI-102 for
  `/Unlock`).

#### `DurationText`, `DurationArgumentConverter` (`Grimoire/Features/Moderation/DurationArgumentConverter.cs`)

- The converter's design is the owner's (2026-11-21). The length is kept unparsed so a bad length gets Grimoire's own
  red message, not DSharpPlus's parse error.
- `DurationArgumentConverter.ReadLength` is shared with `/Lock`'s converter (spec 3.5, section 2.1.2).

#### `ModerationEmbeds` (`Grimoire/Features/Moderation/ModerationEmbeds.cs`)

- The one moderation action embed and DM is MOD-3 (spec 3.3, section 3.6). Reasons are shown verbatim because an
  embed never pings (MOD-68).
- `ModerationEmbeds.NotRecordedYet` is UX 3. Parts with no value are left out (OQ-3). `Notified` is Q3b (spec 3.2,
  OQ-2).
- DMs name the server in bold because the member may share several servers with the bot.

#### `ModerationChecks` (`Grimoire/Features/Moderation/ModerationChecks.cs`)

- The shared input checks are spec 3.3, section 3.1. The guild is checked by `ModeratorCall.Of` (spec 3.5b).
- Acting on yourself is always refused (Q32), with the pre-port wording. A blank optional reason means none (Q30).
- `/Warn` requires a reason (C10). A blank required reason is refused, not taken as none (M-7).

### Moderation: mute role admin and diagnostics

#### `MuteAdminCommands` (`Grimoire/Features/Moderation/Mute/MuteAdminCommands.cs`)

- Spec 3.18 ported Set and View and flattened `Mute/Commands/` into `Mute/`; the class carries `[ModuleGate]` for all
  three subcommands. `[RequirePermissions(ManageRoles)]` stays on the class: Create makes a role and Set names one the
  bot must be able to give.
- `MuteRoleCheck` (`SetMuteRole.cs`) is KI-13's checks in the request: @everyone, a managed role, and a role at or
  above the bot (`BotRank.CanGive`). A saved role points at `/Diagnostics Fix` rather than running it, since Set no
  longer sets channel overwrites (spec 3.18, UX).
- `ViewMutes` reads `MuteSql.InForceIn` with the member names joined, then `FindMember` per mute for "here or left";
  the list pages through `TextPages` and follow-ups, replacing the Interactivity buttons (spec 3.18, UX). Pending mutes
  are queued or waiting for a rejoin (spec 3.4, UX 7).

#### `CreateMuteRole` (`Grimoire/Features/Moderation/Mute/CreateMuteRole.cs`)

- The role is created with no permissions and Fix runs at once with `layout.WithRole(role)`: Discord's answer is the
  role, so nothing waits for the gateway (spec 3.8b, OQ-4). The old two-second wait is gone.
- A failed save stops before Fix: denies for a role that isn't the mute role would be writes nobody asked for (UX 7).
- The mod log line for the role is posted before Fix's writes, so the log reads in order.

#### `/Diagnostics Fix` (`Grimoire/Features/Shared/Diagnostics/ApplyFix.cs`, `FixSteps.cs`, `FixPlan.cs`; `Moderation/Diagnostics/BotNeeds.cs`)

- The plan merges every change to one overwrite into one edit (spec 3.8c, Part C): a write replaces the overwrite
  whole, so two writes to it in one run would race their own reads, and a bit one change allows and another denies is
  allowed, since a repair only ever asks for what the bot lacks. Changes to a channel synced with its category are
  made at the category and every synced channel, as Moderation's are, so a repair never unsyncs a channel.
- The repairs touch only the bot's own member overwrite (spec 3.8c, section 2.6): any other overwrite in a log
  channel is the moderators' choice. A channel the bot can't see isn't in the layout, so it gets no repair, and the
  plan trims any bit Discord wouldn't let the bot write, as it does Moderation's; the report gives both as hand fixes.
- A recorded issue is shown as automatic when the layout with the plan applied resolves it, the same rule Fix uses to
  clear it, so the label never promises what Fix won't clear.

- What Discord allows (spec 3.8b, section 0, checked on real Discord 2026-12-12): a bot can't allow Manage Roles in an
  overwrite that doesn't already (D-1); once a person grants it (Manage Permissions), it may write any bit there (D-2);
  without that, only bits it holds in the server or through its role's allow on the category (D-3); nothing on
  a voice or stage channel without Connect (D-4); and a write replaces the overwrite whole, so leaving Manage Roles
  out takes a person's grant away (D-5). `BotNeeds.CanWrite` is that rule, and `BotOverwrite.Merge` keeps every bit
  the overwrite allowed.
- Fix asks for server permissions (AQ-1): one change in one place that covers new channels, where Manage Permissions
  is one grant per channel by hand. The reply still names both.
- Fix checks again from what it wrote (`GuildLayout.Apply`), not from a second `GetLayout`: its writes reach the cache
  only with Discord's `CHANNEL_UPDATE`, and each write sets the overwrite exactly (OQ-6).
- A refused category stops its group, since writing its synced channels alone would unsync them; a refused synced
  channel doesn't, and is reported unsynced. An outage stops the run, since every later write would wait out its
  retries (OQ-9).
- Categories are planned before the other channels, against the layout as their edits leave it, because the bot's
  overwrite on a category adds to what it may write in its channels (D-3).
- The fake Discord's refusals (`FakeGuild.OverwriteRefusal`) check only the bits a write changes, as Fix keeps the
  bits it can't write as they were. Real Discord wasn't checked for a write that carries an unchanged bit the bot
  doesn't hold.

#### `SpamEmbeds` (`Grimoire/Features/Moderation/SpamFilter/SpamEmbeds.cs`)

- The spam filter's wording is spec 3.7, section 5. The mod log embed for a spam mute is `/Mute`'s (SIN-12).
- The DM is UX 2. The "nobody muted" line is UX 3 and KI-107; for setup problems the guild issue says more.
- The "already muted" lines are UX 4 and OQ-1: one line per state because Active and Pending mean different things.

#### `DurationSuggestions` (`Grimoire/Features/Moderation/DurationSuggestions.cs`)

- The duration autocomplete is the owner's design (2026-11-21).

#### `/SpamFilter View` (`Grimoire/Features/Moderation/SpamFilter/ViewSpamFilterOverrides.cs`)

- The view is spec 3.7, section 2.4. A deleted channel is left out (SPAM-63); the lines are paged (SPAM-64); a failed
  read is the generic error (spec 2.5, OQ-4). Each line keeps the pre-port text (SPAM-60).

#### `ModerationRank` (`Grimoire/Features/Moderation/ModerationRank.cs`)

- The rank check is MOD-2 (spec 3.3, section 3.3). The bot refuses first because Discord refuses the bot for the owner
  and anyone at or above its top role, and the bot's own message is clearer.
- The mute role doesn't count towards the target's rank because it often sits high and shouldn't protect the muted.
- Acting on yourself is refused in each command's validation (Q32).

#### `/Kick`, `/Unban` (`Grimoire/Features/Moderation/Kick/KickMember.cs`, `Ban/UnbanUser.cs`)

- `/Kick` and `/Unban` are spec 3.3: requests section 3.1, `/Kick`'s flow section 2.3, `/Unban`'s section 2.2.
  Validation is applicative (Q2a): not self (Q32), the optional reason (Q30).
- `/Unban` has no self check because a banned user can't run the command.
- A failed unban cancels the claim (MOD-11, defect 8).

#### `OutboxSteps<RT>` (`Grimoire/Features/Moderation/OutboxSteps.cs`)

- The shared outbox steps come from specs 3.4 and 3.5.

#### `LockEmbeds` (`Grimoire/Features/Moderation/Lock/LockEmbeds.cs`)

- The lock embeds are spec 3.5, section 3.8. The lock and unlock embeds are UX 1 (and UX 4 for `/Unlock`'s reason).
  The "now in force" and "ended before it could be applied" lines are UX 3. The expiry text is the pre-port text. The
  gave-up line is TD-4 and OQ-7.

#### Moderation's diagnostics checks (`Grimoire/Features/Moderation/Diagnostics/`)

- The checks are pure functions over a `GuildLayout`, so they're tested without a Discord connection (spec 3.8, OQ-2).
  `Analyze` is `Scope` (the guild-wide part, once), then `Check` per channel, then `Result`, so the effect can run the
  channels in batches of 100 with a counted progress update between them (OQ-9); a test holds the batched result
  equal to one pass.
- Bot-managed roles are left out because bots need their own permissions in channels, and nobody is muted or locked
  out through such a role (KI-58). Administrator roles are left out because Administrator ignores overwrites.
- When the mute role alone leaves a channel usable, every other role would leak too, so one finding is enough.
- Announcement channels are moderator only and threads inherit from their parent, so neither is checked. Media
  channels get no lock leak checks because `/Lock` refuses them (KI-59).
- The bot's own member overwrite, which `/Diagnostics Fix` sets so locks and mutes work (spec 3.5,
  section 2.7), is meant to keep its permissions, so it's never a member escaping a mute.
- The bot checks are skipped when the bot lacks Manage Roles in the server: every channel would repeat the setup
  problem. They're skipped for an Administrator bot, which no overwrite can stop.
- "Reply once locked" is asked only where the bot can lock the channel: where it can't, the lock finding already says
  so, and the reply question would only repeat it (spec 3.8, OQ-4).
- The lock checks ask `/Lock`'s own question, `LockPermissions.BotLacks`, so the report and `/Lock` can't disagree
  (OQ-3, M-7's note).
- `FixPlan` is computed here, purely, so Check's "Fix can do this" is exactly what 3.8b's Fix will do (OQ-8). A test
  over 400 generated layouts holds the plan and each finding's remedy together.

#### Diagnostics' shared frame (`Grimoire/Features/Shared/Diagnostics/`)

- Shared because the report covers every module that's on (spec 3.8, section 0): each module's check renders a
  `DiagnosticsSection` twice, as markdown for the embed and as plain text with names for the file, which can't render
  mentions; the shared code joins them and adds what Fix can do.
- `Remedies.ForBot` needs only View Channel and Manage Roles in each channel Fix would edit: with those, Fix first
  gives its own overwrite Manage Roles, which lets it allow or deny any other bit there (spec 3.8, section 3.2.1).
  Whether the bot's member overwrite counts for that is checked in 3.8b.
- A channel synced with its category is fixed at the category, with every channel synced with it, because an API
  edit changes only the category; only Discord's client keeps synced channels in step (owner, 2026-12-12).
  `SyncGroups` compares overwrites as hash sets: language-ext's `Set` is ordered and overwrites have no order.
- The ignore list's files sit here, though only Moderation uses them, because DSharpPlus registers `/Diagnostics
  Ignore` only as a class nested in `DiagnosticsCommands`, and a partial class can't span namespaces (OQ-11, owner).
- Add or Remove that changes nothing is a public yellow reply, not a refusal: a write that changed nothing is a
  success under the runner (DD-10, UX 4).
- A role deleted in Discord comes off the ignore list through the settings cleanup (`Shared/SettingsCleanup/`, spec
  3.8c), because a deleted role can't be picked in `/Diagnostics Ignore Remove` (KI-62). View leaves deleted roles out
  either way (UX 6).
- The ignore list view's paging is KI-62. Mentions never contain a line break, so packing them as lines and joining
  with spaces keeps each whole.
- Without View Channel the channel is hidden, and Discord grants nothing else in it (`EffectivePermissions`).

#### Legacy `ModerationDirectMessage` (`Grimoire/Features/Moderation/ModerationDirectMessage.cs`)

- Members can close their DMs, so a failed DM goes to the mod log instead of failing the command.
- Bots can't DM each other, and DSharpPlus throws `ArgumentException` before sending, which would stop the action; so
  a bot is skipped.

#### Other moderation files

- `ItemRecords` (`Grimoire/Features/Moderation/ItemRecords.cs`) is TD-1, specs 3.4 and 3.5. The check constraints
  guarantee each state's fields, so a missing one is an invariant violation, not an input error. A stored reason was
  checked when written, so a failure reading it can't happen; it reads as no reason.
- `OutboxBacklog` (`Grimoire/Features/Moderation/OutboxBacklog.cs`) is spec 3.4, section 7 (and spec 3.5 for locks).
- `/ModSettings View` (`Grimoire/Features/Moderation/ModSettings/ViewModSettings.cs`) has no module gate because it
  reports whether the module is enabled, so it has to run while the module is off. The folder is `ModSettings`, not
  `Settings`: a `Moderation.Settings` namespace hides `Grimoire.Settings` from every file under `Moderation`.
- `AutoPardonChange` (`SetAutoPardon.cs`): 0 resets to the default (spec 3.18, OQ-4); the day count is checked as a
  `long` before it becomes a `TimeSpan`, so a huge amount is "too long", never an overflow. `AutoPardonWindow.Create`
  caps the window at 100 years.
- `MuteRoleLookup` (`Grimoire/Features/Moderation/MuteRoleLookup.cs`) is shared by `/ModSettings View` and
  `/Mutes View`: the layout is read only when a role is set.
- `ModerationTelemetry`, `MuteTelemetry`, `LockTelemetry` and `SpamTelemetry` are section 7 of specs 3.2, 3.4, 3.5 and
  3.7. `ModerationTelemetry.Acted` without a DM (dm tag `none`) is spec 3.3.
- `BanEmbeds` and `KickEmbeds` are spec 3.3, section 3.6. The unban log is KI-09.
- `WarnEmbeds` is spec 3.2, section 3.5: the shared action embed (MOD-3), always with a reason (C10); `Notified` is
  Q3b and OQ-2. The DM names the server because the member may share several with the bot.
- `SinLookup` is spec 3.6 and SIN-1; a miss renders as NotFound, yellow and ephemeral (Q2c, Q3).
- `ForgetSin.Run` refuses a mute still in force (OQ-4); a mute only moves forward and is created with its sin (TD-1).
- `PardonSin`: a later pardon only adds a reason (Q8). `PardonSin` and `UpdateSinReason` validate applicatively (Q2a),
  with a required reason (M-7).
- `PublishEmbeds.Public` shows an unban's pardon date and reason (Q8b). It shows the user by name and id because a
  mention of someone who left shows nothing useful. `PublishSql` is spec 3.6, section 6.7; replacing the stored post's
  id is KI-36.

## Part 4: Features: other modules, helpers and the host

### Shared helpers: extensions and structs

#### `DiscordEmojiExtensions` (`Grimoire/Extensions/DiscordEmojiExtensions.cs`)

- DSharpPlus gives standard Unicode emoji an id of 0; every custom emoji has a real id.

#### `DiscordChannelExtensions` (`Grimoire/Extensions/DiscordChannelExtensions.cs`)

- The bulk delete age margin keeps a message from passing Discord's 14-day bulk delete limit between being read and
  being deleted.
- Bulk delete takes 2 to 100 messages, so a chunk of one message is deleted on its own.

#### `DiscordGuildExtensions` (`Grimoire/Extensions/DiscordGuildExtensions.cs`)

- Listing invites returns null when the bot lacks Manage Server because that is a normal setup: it must not stop the
  caller from handling the guild in other ways.

#### `DiscordEmbedBuilderExtensions` (`Grimoire/Extensions/DiscordEmbedBuilderExtensions.cs`)

- When splitting long content into fields, a regex match keeps the whitespace it split on, so a full chunk is 1025
  characters until that is trimmed. A chunk that is only whitespace, as a long run of spaces gives, would make
  `AddField` throw and lose the log, so such chunks are dropped.

#### `CommandContextExtension` (`Grimoire/Extensions/CommandContextExtension.cs`)

- A text command can't reply privately, so deferring privately on one returns false and it gets no private reply.
- The initial slash response, a new text reply and every follow-up create a message, so they are never retried (Q25).
  Editing an existing response is retried.
- The paged long-answer reply sends later pages as follow-ups because replying again would edit the first reply,
  leaving only the last page (KI-30, KI-113).
- The private reply deletes a deferred response first because a deferred response keeps the visibility it was deferred
  with, and a follow-up sent straight after a defer just edits that response.
- A settings change that sets the value it already has counts as saved, so repeating a command still replies normally.
- `RequiredGuild`: `[RequireGuild]` has already refused a command outside a guild, so a null guild there is a bug in
  the command's attributes.
- `LogUserFacingError` exists because rejected commands finish normally as far as the command handler can tell, so
  this log is where users hitting problems shows up.

#### `PermissionValues` (`Grimoire/Structs/PermissionValues.cs`)

- `VoiceLockPermissions` also denies the text permissions because voice and stage channels have a text chat too (KI-56).
  Send Thread Messages is left out because they have no threads.

### Custom commands

#### `CustomCommandSettings` (`Grimoire/Features/CustomCommands/CustomCommandSettings*.cs`)

- Versions are rows, so saving a command never updates an existing row.
- `/Commands Stats` reports a command with no uses as not found, as `/Commands History` does for a name with no
  versions: zeros would read as a
  command nobody uses. A command the member can't run is reported the same way, so its name isn't given away (KI-86).
- The overall `/Commands Leaderboard` neither ranks nor counts commands the member can't run (KI-86). For a single
  command, one the member can't run is reported as missing so its name isn't given away (KI-86).
- Both leaderboard footers count every command and every use, not only the fifteen shown.
- `/Commands Forget` on an already forgotten command changes nothing, so it posts nothing to the mod log.
- `/Commands Learn` takes the name as a string, not through the name converter, so the user hears what's wrong with
  it: the converter only says it failed.
- `/Commands Learn` refuses a built-in command name because `!name` runs the bot's own command of that name as a text
  command (KI-85).
- Learn and History open a modal or a message with components, and Discord accepts a modal only as an interaction's
  first response, so both are slash-only and run through `CommandRunner.Open`, which never defers. Text has no
  modals.
- `/Commands Revert` and its `version` autocomplete went with Part B: the version picker restores a version, and its
  menu values are parsed by `CustomCommandVersion.Parse`, which reads a value outside `DateTimeOffset`'s range as not
  found rather than crashing (KI-83).

#### The editor and the version picker (`Learn/`, `History/`, `CommandDraft.cs`, `CommandDrafts.cs`, `EditorView.cs`)

- A draft keeps the text and colour as typed, valid or not, and derives its problems from `Validate` each time, so a
  mistake stays on screen to be fixed rather than being lost, and the shown problems can't drift from what Save
  checks.
- Format and colour are kept apart in the draft: switching an embed to plain and back keeps the colour, and a colour
  on a plain message is no problem, only a note (the old Learn refused it, because the option did nothing there).
- `\n` is no longer unescaped: the modal's paragraph input takes real line breaks, so a typed `\n` is kept, as a
  Windows path is.
- One session per moderator per server, editor or picker: a second `/Commands Learn` or `History` replaces the first,
  whose token then finds nothing and closes its message. Sessions live in memory for 30 minutes after their last
  change (`EditorSessions`, pure, over an `Atom`), timed by the interaction's own creation time rather than a clock,
  so the rule is pure and tests fix it; a restart drops every open draft, by design.
- Save and Restore are based on the version that was newest when the editor or picker opened (`SaveBasis.Newest`),
  so a moderator who saves over someone else's newer save is told, and offered "Save anyway" (`SaveBasis.Anything`).
  An unchanged draft closes with "Nothing to save." instead of writing a copy, and restoring the current version
  closes with "That's already the current version." (the old Revert added a copy, CC-58).
- The editor's role menus default to the command's roles, so roles the server deleted are dropped when it opens
  (`ExistingRoles`, one `GetLayout` read, and only for a command that has roles); the picker shows a deleted role as
  its mention, which Discord draws as "@deleted-role".
- The version menu pages by number, not by offset: numbers count from the oldest, so a page's bounds stay put while
  newer versions are saved. 23 versions a page leave room for the "Newer" and "Older" entries in Discord's 25.
- Cancel is one route for both sessions: it only drops the session and closes the message.
- A modal submitted after its draft expired answers with the text typed, in a code block: Discord gives no other way
  back to it.

#### `CommandNameChoices` (`Grimoire/Features/CustomCommands/CommandNameChoices.cs`)

- Ranked in memory over the catalog the triggers already cache: prefix, then contains, then edit distance. This
  replaced the `levenshtein` query, so `fuzzystrmatch` is dropped (Q21).
- A failed catalog read offers nothing: autocomplete has no way to show an error.
- A member sees only the commands whose roles let them use them; Manage Server (or Administrator) sees all, as on
  Stats and Leaderboard (KI-86).

#### `CommandCatalog` (`Grimoire/Features/CustomCommands/CommandCatalog.cs`)

- One cached read per server, in its own FusionCache (`CustomCommands`), so a `!word` that isn't a command costs no
  query (CC-1).
- Each server's writes are counted in the process, and a catalog loaded before the newest count is expired and read
  again, up to three times, for the same reason as the settings cache (3211a412): a load that overlaps a write would
  otherwise cache the old commands for an hour.
- Every write is `CustomCommandSql.Save` (the editor, the picker) or `Forget`, each followed by
  `CommandCatalog<RT>.Forget`.

#### `CommandMessage` (`Grimoire/Features/CustomCommands/CommandMessage.cs`)

- One renderer for both triggers (and Part B's preview), so what a moderator previews is what members get (CC-11).
- `Truncate` steps back one character when the cut splits a surrogate pair.
- Empty is its own case because Discord refuses an empty message.
- Only `%Mention`'s user or role may ping; the `@everyone` role is written "@ everyone" and never pings (Q43).

#### `BuiltInCommandNames` (`Grimoire/Features/CustomCommands/BuiltInCommandNames.cs`)

- The bot's own commands also run as text commands with the same `!` prefix as custom commands, so a custom command
  may not share a name with one (KI-85).
- Text commands match names whatever their case, so `IsBuiltInCommandName` ignores case too.
- Grimoire gives no command a text alias; one added later must be checked in `IsBuiltInCommandName` too.

#### `RunTextCommand` (`Grimoire/Features/CustomCommands/Use/RunTextCommand.cs`)

- The `custom_commands` step of the `MessageCreated` pipeline. Parsing and the access check are pure and the catalog
  is cached, so a message that isn't a command costs nothing but the parse.
- A custom command named like a bot command doesn't answer: the bot's own command runs instead, as a text command.
  Learn refuses these names, but a command saved before that check, or before the bot command existed, must not
  answer as well (KI-85).
- A name needs a letter or digit, so `!!!` isn't a name and gets no ❓; a legacy name starting with `!` still runs as
  `!!name`. Any whitespace ends the name, so a newline after it starts the message.
- Unknown and not allowed both react ❓ (C11, Q44). A refused reaction is a debug line: it's only a hint.
- The first word is `%Mention` only when it's in the message's own resolved mentions (both `<@id>` and `<@!id>`,
  KI-114), so no lookup is made (CC-8). Otherwise the whole rest is `%Message`, as typed (Q43).
- A use counts only once the post is out, so a refused or empty post isn't counted. A failed count fails the step
  after the post.
- Without Embed Links, Discord drops the embed and refuses the then-empty message with 400 (50006), which arrives as
  `Invalid`: for an embed that's the `CannotEmbedInChannel` issue (KI-84); a 403 is `CannotSendInChannel`.

#### `RunSlashCommand` (`Grimoire/Features/CustomCommands/Use/RunSlashCommand.cs`)

- The reply is the command's own message (`Reply.Message`), not the runner's embed.
- Private where a lock is in force against the invoker (spec 3.9 section 2.4): a thread lock spares Manage Messages, a
  channel lock spares whoever can still send. The invoker's permissions in the channel come from
  `Discord<RT>.PermissionsIn`, not the invocation, whose permissions are guild-wide.
- Not found and not allowed are one private refusal (Q44); a failed count is logged and the reply stands.

### Leveling

#### `EarnXp` (`Grimoire/Features/Leveling/Gain/EarnXp.cs`)

- The `xp` step of the `MessageCreated` pipeline (spec 3.14). The pipeline's gate has already checked the module, the
  author and the message kind; `EarnXp.Excludes` checks the XP exclusions, with a thread judged by its parent too.
- If the exclusions can't be read, no XP is awarded: XP given to an excluded member can't be taken back cleanly.
- The in-memory claim comes before the write, so a burst of messages costs one statement; `XpSql.Earn` repeats the
  cooldown against the stored rows, which covers a restart, when the memory is empty.
- The level is worked out from the total the insert returns, not a second read, so two gains at once can't both
  announce the same level.

#### `Cooldown`, `LiveXpCooldownIO` (`Grimoire/Features/Leveling/Gain/XpCooldowns.cs`)

- One `Atom` for every guild, claimed with `Swap`: of two messages from one member handled at once, one claims. Each entry
  holds when that member's cooldown ends; a claim drops the ended ones, at most once per `PruneEvery`, so the map holds
  little more than the members still cooling (Q18, HOT-1).
- Not a cache (SET-4): an entry is a fact, "this member earned at this time", and losing it only means the database's
  check decides.

#### `XpSql` (`Grimoire/Features/Leveling/XpSql.cs`)

- `Earn` puts the cooldown in the insert (`INSERT … SELECT … WHERE NOT EXISTS` an earned row after the cutoff) and
  returns the total before it, with whether it wrote. Two processes or a restart can't earn twice in one cooldown,
  and nothing catches a constraint exception (section 1.3).
- `Fold` deletes a member's old `Earned` and `EarnedCompacted` rows and inserts their sum at the newest deleted row's
  time. Reusing that time keeps the row inside the folded range, so the next fold takes it in; previous compactions
  fold into the latest one. Awards, reclaims and migrated XP are never folded: they carry who and why.

#### `CompactXp`, `XpCompaction` (`Grimoire/Features/Leveling/Compaction/`)

- P-16: three members held over 50,000 rows each (spec 2.1). Thirty days of earned rows stay as they are, for the
  activity they show.
- Each batch reads the totals, folds, and reads them again in one `RepeatableRead` transaction (owner, 2026-12-16): at
  `ReadCommitted` an earn committed between the reads would show as a mismatch. A mismatch rolls the batch back and
  is Urgent, since it means the fold's SQL is wrong.
- The run's state is in memory, like `LogRetention`'s trim time: a restart compacts again, which finds little to do.
- One batch per tick, a tick a minute (owner, 2026-12-17): the first version folded every batch in one tick, whose
  trace could outlast the collector's 30 s tail-sampling wait on a large first run, as the username backfill's did
  ("root span not yet received"). A run keeps the cutoff it started with until a batch folds nobody; its start time is
  then the last run's time, so the next run starts a day after this one began. A failed batch leaves the state as it
  was, and the next tick tries it again; a mismatch alerts each time it recurs.

#### `GrantRewards`, `RewardPlan` (`Grimoire/Features/Leveling/GrantRewards.cs`)

- Every gain grants each reward due and not held, not only at a level-up, so a role removed by hand comes back on the
  next gain (LVL-5).
- Nothing due makes no Discord call. With something due, the layout is read once for the bot and the roles.
- Rewards are granted one role at a time. Replacing the whole role list fails if the member has a managed role, such as
  Server Booster, undoes changes the cache hasn't seen yet, and lets one role the bot can't grant block the rest.
- A refused grant is a guild issue and the other rewards still go (KI-75). Rewards for a deleted role are removed by
  the delete event and the weekly scan (spec 3.8c, 3.8d); this step only skips them.
- In a reward message `\n` stands for a newline, because slash options can't hold one. Nothing else is unescaped: a
  backslash is often meant, as in `\o/`, or escapes Markdown.
- A failed reward DM is logged at Information, not Warning: closed DMs are common and expected.
- Level-ups and rewards post to separate logs (owner, 2026-12-16): level-ups are frequent in a large server, and a
  server may turn them off and keep the rewards.

#### `/Rewards` (`Grimoire/Features/Leveling/Rewards/`)

- `/Rewards Remove` decides "not found" against the version the settings write replaced (spec 2.5), so there's no
  separate check first.
- `/Rewards Add` refuses `@everyone`, a managed role, a role at or above the bot's top role, and any role while the
  bot lacks Manage Roles (KI-74, 75, 76): Discord needs the bot's top role strictly above the role it grants.
- `AddReward.Describe` implements spec 2.5, UX change 1. Rewards are only ever granted, so members who already have a
  moved reward keep it, and the reply says so.
- `/Rewards View` shows each role as a mention: a deleted role still shows its id.

#### `/LevelSettings` (`Grimoire/Features/Leveling/Settings/`)

- `View` has no module gate: it reports whether the module is enabled, so it has to run while the module is off.
- `LevelSettingChange` (`Grimoire.Settings/Domain`) is LVL-11's union: `Set`'s option and value become one validated
  change, so the old `SettingsModule.SetLevelingSettings` bridge and the command share the range checks. A value
  that's already stored is a yellow "already" with no log (spec 3.16, OQ-5); before 3.16 it replied and logged again.
- `ViewLevelSettings` looks each log channel up through `Effect.OrNone(GetChannel)`, so a channel deleted while the
  bot didn't see it shows as "deleted channel (`id`)" (KI-78, OQ-4). The 3.8c delete event normally clears the
  setting first, which is why the integration test stores an unknown id instead of deleting a channel.
- `LogSet` and `RewardLogSet` go through `LogChannelSetting<RT>` (`Features/Shared/Commands`, spec 3.16 OQ-3), the
  setter 3.18 moves the other five log settings onto.

#### `/Ignore` (`Grimoire/Features/Leveling/Ignores/`)

- The channel and mentionable options are separate because Discord's mentionable options only offer users and roles.
- `IgnoreLeadConverter` (`IgnoreArguments.cs`) reads, in text, its own word and every word after it (OQ-2).
  DSharpPlus's text processor stops at the first argument that fails to convert, so with a plain `DiscordChannel?
  channel` first, `!ignore add @user` failed on the channel and never reached `items`; and
  `DiscordSnowflakeObjectConverter` takes roles and members but not channels. Taking the whole rest in the first
  parameter leaves `items` at its default. On slash it reads only the picked channel.
- A bare id is tried as a channel, then a role, then taken as a member without a lookup (a member who left can still
  be ignored). The layout (`GetLayout`) is read only when a word needs it: a bare id or a channel to check for a
  category.
- `@everyone` is refused: ignoring it would turn XP off for everyone, which `/Modules` already does.
- The mod log line names the moderator ("@admin: …"); before 3.16 it didn't (LVL-120).
- `/Ignore View` leaves empty sections out (LVL-129) and pages as follow-ups through `TextPages`, as `/Rewards View`
  does, instead of the button paginator.

#### `UserCommandPrivacy` (`Grimoire/Features/Leveling/UserCommandPrivacy.cs`)

- `/Level` and `/Leaderboard` are the first ported user commands whose privacy depends on data: a moderator's reply
  is public without reading the settings, so an outage never makes it private.

#### `ShowLeaderboard`, `LeaderboardSql` (`Grimoire/Features/Leveling/Leaderboard/`)

- The option defaults to Top so that a bare `!leaderboard` works as a text command (KI-85). Text's word is read by
  `LeaderboardLeadConverter` and never fails: an unreadable word is refused by validation with the forms, as
  `/Lock`'s converters do. Both converters' logic is pure (`LeaderboardText.FromArgument`, `ReclaimLead.FromArgument`),
  so it's unit-tested without a `ConverterContext`. A slash integer reaches a converter as a `long`
  (`DiscordInteractionDataOption.Value`); `ChoiceArgument.Of` reads only `int` and `long`, never `Convert.ToInt32`,
  which throws on other `IConvertible` values, and a converter must never fail.
- `LeaderboardSql.Page` joins the names live from `ServerDisplayNameHistory` and `UsernameHistory` for the fifteen
  rows shown (spec 3.15, OQ-1 (e)): the view holds only ranks and their refresh time, so a name change shows at once rather than at the next
  refresh, and the refresh stays the cost of the ranks alone. Fifteen LATERAL lookups on indexed columns.
- `TotalXp` is `numeric` in the view (a `sum` of `bigint`), so `Page` casts it to `bigint` for Dapper.
- `RefreshedAt` is `now()` evaluated by the refresh, the same in every row, so the time shown always belongs to the
  ranks shown, whoever ran the refresh. The next refresh isn't shown (owner, 2026-12-17): the worker's timer restarts
  with a random offset at every start, and a failed refresh never comes, so it would be a guess.
- A deleted account's username is `deleted_user_…`; `MemberName.Of` shows "Deleted User" rather than that
  placeholder.

#### `ShowLevel`, `NextReward` (`Grimoire/Features/Leveling/MemberLevel/`)

- The folder isn't `Level/`: a `Level` namespace would hide the `Level` type.
- A failed rewards lookup only loses the next reward line ("Unavailable"): the level is what the member asked for.
- The next reward is the lowest one above the level whose role is in the guild layout (KI-79), so `/Level` makes no
  role lookup.

#### `AwardXp`, `ReclaimXp` (`Grimoire/Features/Leveling/Awards/`)

- `/Award` announces a level it reaches and grants the rewards due itself (KI-109, spec 3.14 OQ-2), through
  `GrantRewards.Give`, which reports each reward and never fails on one: once the XP is written nothing fails the
  command, and a reward that couldn't be given is named in the reply.
- `XpSql.Award`'s insert is `ON CONFLICT DO NOTHING` on the ledger's key (member, guild, time): a collision with an
  earn at the same microsecond is refused with "run it again", never a constraint exception.
- `XpSql.Reclaim` runs under `ReclaimLock`, a transaction advisory lock keyed by class 3150 and a hash of the guild and
  member. That's the two-key form of `pg_advisory_xact_lock`, a separate key space from `UserLogSql.Lock`'s one-key
  form. Earns don't take it: a reclaim can at worst miss an earn that commits during it, which the member keeps.
- Text `/Reclaim` takes `all` or a number in the option's place (owner, 2026-12-17), read by `ReclaimLeadConverter`;
  slash registration is unchanged.

### Logging

#### `RecordReaction`, `RemoveReaction`, `ClearReactions` (`Grimoire/Features/Logging/MessageLogging/`)

- Reactions are only kept for messages the message log saved; the add's upsert finds the message `FOR KEY SHARE`, so
  a purge running at the same moment makes it write nothing instead of failing on the foreign key (spec 3.12).
- The add's conflict update applies only to a removed row. A gateway resume can replay an old add; if it moved
  `ReactedAt`, that reaction's later removal would look quick and be posted.
- Bots' reactions aren't recorded (OQ-1): many bots add a "working" reaction to members' messages and remove it when
  done, which would post to the removal log on every use. Only the add says whether the reactor is a bot; the remove
  event carries no member.
- The window is measured on the bot's clock at both events, not Discord's (the events carry no time), so the
  handling delay is on both sides.
- Discord's remove event names whose reaction went, not who removed it, and the audit log doesn't record reaction
  removals, so the removal log's wording never says the member removed it.
- The bot's own removals (the thread lock's) are announced through `BotDeletions<RT>.ExpectReaction` and skipped. The
  announcement is taken before the write, so it never lingers when the write finds nothing.
- The clear event's guild is the payload's `guild_id` (`args.Guild`), not the cached channel's (KI-72).
- An add and its removal handled out of order (milliseconds apart; DSharpPlus runs handlers concurrently) leave a
  present row for a reaction that's gone. Accepted (OQ-5): no person can do it by hand, and bots aren't recorded.
- A super reaction and a normal one with the same emoji are one row: DSharpPlus doesn't expose `burst` (DSP-16).

#### Reactions in the delete logs (`LogDelete.cs`, `LogBulkDelete.cs`, `MessageLogEmbeds.cs`)

- The reactions are read inside the post's build, so nothing is read when the delete log is off. They're still there:
  the delete only adds a history row, and Discord sends no reaction events for a deleted message.
- Discord's 6,000-character limit covers every embed in a message, so the field takes only the room left after the
  content and the attachment lists (`AttachmentEmbeds.ListedLength`, an upper bound). Each line keeps room for the
  shortest form of the lines after it, so every emoji's count is shown even when its members are cut.

#### `SaveMessage` (`Grimoire/Features/Logging/MessageLogging/SaveMessage.cs`)

- The `message_log` step of the `MessageCreated` pipeline (spec 3.9). It runs before the thread lock's or the spam
  filter's delete, so the delete log finds the row (spec 3.9, OQ-1).
- Only members who aren't bots, and webhooks, are saved (`MessageGates.MessageLog`, OQ-13). The bot's own posts are
  mostly logs: saving them would log their purge as a delete, and that log would be purged and logged in turn,
  forever. Other bots' posts are mostly embeds the log doesn't keep. Webhooks are kept because a PluralKit proxy is
  one, and at creation it can't be told from another integration's.
- The message, its `Created` row and its attachments are one statement (a CTE), so there's no transaction to hold and
  a replay after a resume conflicts on the message and writes nothing (`replayed` on the span). A row's foreign keys
  hold inside one statement because Postgres checks them at its end.
- An attachment's stored URL is the full signed URL: the delete log downloads the file from it and re-uploads it.
- Text over 4,000 characters (the column's limit) fails only this step, as `Invalid`.

#### `MessageLogSql` (`Grimoire/Features/Logging/MessageLogging/MessageLogSql.cs`)

- The three reads return one row per message with everything the logs show: the proxy link and its original's
  author, the shown author's newest avatar in the guild and newest username, the attachments, and the history. The
  history is four parallel arrays in time order, not `jsonb`, so the typed ids and content need no JSON converters;
  `StoredRow` zips them back. Npgsql reports an array column as `System.Array`, which Dapper's constructor match
  requires, so the row declares them as `Array`.
- The avatar is the stored one (Q39, OQ-1): the logs need no member lookup, so a member who left is still shown. It
  is only as fresh as the User Log keeps it, until 3.11's TD-8.
- Every write that needs the message selects it `FOR KEY SHARE` in a CTE, so a purge running at the same time either
  waits or has already removed it, and the write reports 0 rows instead of failing on the foreign key. Nothing
  catches a constraint exception.
- An edit's row is keyed by Discord's `edited_timestamp`, not the bot's clock, so a replayed edit hits the key and
  writes nothing, and nothing is posted twice.

#### `LogEdit` (`Grimoire/Features/Logging/MessageLogging/LogEdit.cs`)

- The shell drops an update without `edited_timestamp`: Discord sends one for a link preview, a pin or a flag, and the
  field is null until the message is first edited (HOT-7, OQ-7). A cached "before" with the same text is dropped there
  too, before any span or query.
- An edit to no text is logged (KI-69), and "After" says *(no text)* in italics outside a code block, so it can't be
  read as a message that says that.
- The compare is ordinal, so a case-only edit is logged (Q17b, OQ-10).
- Discord caps a message's embeds at 6,000 characters together, so a long edit is two posts, Before and After. The
  embed copy is taken before either field is added, so each carries only one of them.
- The edit is recorded before the post, so a failed post never loses it. The build happens only when the edit log is
  on (LOG-2).

#### `LogDelete` (`Grimoire/Features/Logging/MessageLogging/LogDelete.cs`)

- Everything needs the stored row, so it is read before any outside call. A message never saved, or purged, costs
  nothing more, except an audit read to use up its unit (KI-64, see `DeleteAttribution`).
- A replayed delete finds the message `Deleted` already (DD-3) and does nothing.
- The stored author is checked as well as the cached one: rows saved before the bot stopped saving its own posts are
  too old to be cached.
- The bot's own deletes, announced through `BotDeletions` (Q15), skip PluralKit and the audit log.
- PluralKit is asked only about a message that could be an original: not a stored proxy (it has a link) and not one
  the cache knew as a bot's or a webhook's (HOT-8, OQ-8). PluralKit's own deletes of originals are linked, not
  logged (spec 1.5).
- The delete is recorded before the post. Building the post downloads every image, so it's built only when the
  delete log is on (LOG-2).
- The reply link uses `discord.com`, Discord's current domain; the old log used `discordapp.com`, which redirects.

#### `DeleteAttribution` (`Grimoire/Features/Logging/MessageLogging/DeleteAttribution.cs`)

- Discord merges a moderator's deletes of one author's messages in one channel into one audit entry and raises its
  count, so an entry is a pool of units. Each delete claims one unit, atomically, so two deletes handled at the same
  time never both take the last one (defect 13), and an author's own delete after a moderator's isn't credited to
  them.
- The claims are in memory (an `Atom`), like `BotDeletions`. A restart forgets them; an entry is only used for ten
  minutes, so at worst a delete just after a restart is credited to a moderator who deleted another of that author's
  messages a moment before.
- A delete of a message the log never saved still uses up its unit (KI-64): by its author when the cache knew them,
  otherwise only from the channel's one entry with a unit left (`OnlyOneLeft`, OQ-4). With two, it can't know which,
  so it takes none.
- A bulk delete is one act: the newest bulk entry for the channel from the last minute with the same count is claimed
  whole. Members can't bulk delete in Discord's app, so that entry names a bot, and the log shows its reason (OQ-6).
  `/Purge` announces its batches instead (spec 3.18b, OQ-1), so `LogBulkDelete` takes the announcement first
  (`BotDeletions<RT>.TakeAny`) and reads no audit log for it. Its audit entry is then left unclaimed; another bulk
  delete of the same count in that channel within the minute could claim it, which needs a second bot bulk deleting
  there at once.
- It never fails the log, only at shutdown. A refused read (no View Audit Log) is the guild issue; any other failure
  is an Information line and a counter, not an alert: during a Discord outage every delete would alert (OQ-3).
- `LiveDiscordIO.RecentDeletes` drops repeated entry ids: DSharpPlus pages until it has the limit (DSP-14).

#### `LogBulkDelete` (`Grimoire/Features/Logging/MessageLogging/LogBulkDelete.cs`)

- "Messages deleted" counts every id Discord sent, and "Saved in the log" says how many the dump holds (KI-70).
  Nothing is posted when none were saved (OQ-5); `/Purge` already posts its own line.
- The file name is UTC without commas or colons, which some systems refuse in file names.

#### `MessageLogEmbeds`, `BulkDump` (`Grimoire/Features/Logging/MessageLogging/MessageLogEmbeds.cs`)

- The author fields work from the stored ids, because the message is usually no longer cached and a mention needs no
  lookup. `ProxyAuthor` comes from the stored link (LOG-3); its ids are required there, so there's no "Private" case
  (Q37).
- The dump names authors from username history, so it needs no lookups, and a proxy by the member behind it (KI-104).
- An edited message's earlier versions go in a `<details>` section (owner, 2026-12-15), each in a code block, so a
  version holding `</details>` or a fence can't close the section. The blank lines around the summary are what lets
  the code blocks render inside it.
- Over Discord's 10 MiB upload limit the whole post would be refused, so earlier versions are left out, longest
  histories first, and the heading says so (OQ-12). Every message's last text stays.

#### `LogSettingsCommands` (`Grimoire/Features/Logging/Settings/LogSettingsCommands.Message.*.cs`)

- `ViewOverrides` gives a failure the error reply, not an empty list, which would look like no overrides (spec 2.5,
  OQ-4).
- `Override` keeps mentions out of the embed title because the title is the embed's author line, where Discord
  doesn't render mentions.

#### User logging (`Grimoire/Features/Logging/UserLogging/`)

- A profile is compared against what Grimoire recorded, never DSharpPlus's before values, which equal the new ones on
  the pinned nightly (DSP-1).
- `KnownProfiles` holds each member's values as last recorded, so a member update that changes nothing (roles, most
  updates) costs no query (Q17d). An entry is moved only after its write commits, by a compare-and-set `Claim`: of two
  events carrying the same change, only the one whose claim succeeds posts, so a change is logged once per guild
  (KI-68). A failed write leaves the old entry, so the next update logs the change.
- `Fill` adds only missing entries: the sync's members are a snapshot taken before it runs, and an update that arrived
  meanwhile is newer. `GuildDeleted` forgets a guild's entries, so a guild the bot comes back to is filled afresh.
- The startup sync reads each guild's members from DSharpPlus's cache (OQ-6): the guild download the event announces
  has just filled it, and a REST listing costs a request per thousand members per guild at every start.
- `UserLogSql.Record` writes a row only when it differs from the newest one (`IS DISTINCT FROM`), under a per-user
  `pg_advisory_xact_lock` keyed by the user id as a `bigint`, so two guilds' events for one username change write one
  row. Nothing else takes advisory locks keyed by a user id. The sync's `RecordMany` takes no lock: an update in the
  seconds of a startup sync can, rarely, write the same value twice, which only repeats a history row.
- `UsernameBackfill` (spec 3.15, OQ-1) asks Discord once for each ranked user with no username row: 3,601 of 10,177
  ranked members had none when measured (2026-12-17), most of them people who left before `main` recorded names. It's
  a worker, not a script, so the bot's token stays in the bot, and it fills a later gap by itself. Each start it pages
  by user id after a cursor, so an id Discord doesn't know (404) is skipped rather than read again in a loop; such ids
  are asked again at the next start. Lookups run one at a time and DSharpPlus's rate limiter holds the pace.
  One page of 50 per tick, a tick a minute, with the cursor kept between ticks: a tick's root span has to end well
  within the collector's 30 s tail-sampling wait, or Tempo shows the trace as "root span not yet received" (seen
  2026-12-17 when the whole run was one tick). Ticks after the last page attempt no item, so the sampler drops them. A write
  goes through `RecordUsername` under the same per-user lock as `Record`, writing only when the name differs from the
  newest row, so it can run beside the startup sync.
- Avatars compare by `AvatarKey`, the image's hash (a user's or a server's) or the default avatar's number, never by
  URL: `main` stored `?size=128` URLs and this code stores DSharpPlus's `?size=1024` ones, for the same image (KI-118).
  A URL with no key (not Discord's CDN) is replaced quietly. The stored URLs aren't rewritten (OQ-5).
- `DisplayName` replaces `Nickname`: the row holds what the member shows in the server (nickname, else global name,
  else username, TD-9), so a global name change of a member without a nickname is a display name change. A `null` row
  was written by `main` for "no nickname"; it's brought up to date quietly, or, with a nickname now, logged from
  `None`.
- Names compare ordinally, so a change of case is a change (Q17b).
- History is recorded whatever the User Log settings (TD-8); only the posts are gated, and the avatar log downloads the
  new avatar only when it will be posted (LOG-2).
- About 45 role mentions pass a field's 1,024 characters, so a leave's roles are split across fields.
- `InviteUsed.CannotSee` says the bot needs Manage Server, rather than showing an unknown invite, even with a vanity
  URL (KI-67). `Invites<RT>.Used` answers any other failure with `Unknown`, so the join is still logged.

#### Invite tracking (`InviteTracker.cs`, `TrackInvites.cs`, `JoinInvite.cs`, spec 3.19)

- Each listing replaces the guild's state (LOG-8), so drift from a missed event or a join logged while the join log
  was off heals at the next logged join, instead of only for the invite picked.
- A guild the bot can't list is untracked, not tracked empty (KI-90): its first listing has nothing to compare with and
  blames no invite. An invite the state doesn't hold counts only with a use, for the same reason.
- Exactly one candidate is the match; two or more are `Several` (OQ-2). Before, the first in dictionary order was shown,
  which the tests worked around with decoys.
- A listing can show more uses than its own join: joins at the same moment. The extra are kept as `LeftoverJoins` for
  the window, so the next listing that finds nothing moved reports them instead of "Unknown Invite" or a wrong
  "Vanity Invite" (spec 3.19 amendment). Each listing still replaces the invites, so the state is in sync after it
  whatever the leftovers say.
- A used-up limited invite vanishes from the listing, so its count is the stored one plus this join (KI-50). That needs
  the stored count to be one short of the limit; a stale count (the join log off, or a join before tracking) makes it
  no candidate, and the join is "Unknown Invite" or, with a vanity URL, "Vanity Invite".
- Deletes never read the audit log (OQ-1): Discord sends the same `INVITE_DELETE` for a revoke, an expiry and a used-up
  invite, and the audit log could only tell the first apart, with View Audit Log, at a request per delete. A deleted
  invite is `Gone(at)` for `InviteTracking.Window` (30 s): long enough for its join, which arrives before or after
  the delete within a second or two, too short for a revoke to be blamed later (KI-98). Expiry comes from the listing
  (`created_at` + `max_age`), so an expired invite is pruned without a request (KI-108).
- A listing never moves a count back: the state keeps the larger of the listed and stored uses, as two joins at once
  can swap in their listings out of order.
- Tracking starts on `GuildAvailable` and `GuildCreated`, per guild (OQ-3), not after `GuildDownloadCompleted`: each
  guild is tracked as it arrives, and a guild back from an outage is listed again. Each listing is its own root span,
  so one guild's failure leaves only that guild untracked (KI-89). The shells copy the guild id only (KI-116).
- The join reads invites only when the join log is on (OQ-4, LOG-2's note): with each listing replacing the state, a
  stale state can cause `Several`, not a wrong pick.
- The live `GetInvites` checks Manage Server in the bot's server permissions before any request (GLD-46), and its
  `Forbidden` carries a refusal for the span; the handlers handle it, so no guild issue is reported for a server that
  never granted Manage Server.

#### `LogRetention` (`Grimoire/Features/Logging/Retention/`)

- The bot doesn't delete its old log posts (owner, 2026-12-16, spec 3.13): users didn't notice them going, so the
  tracking table `OldLogMessages` was dropped (migration `DropOldLogMessages`).
- The history trim runs on the first tick and then once a day (`IntervalSchedule.IsDue`) rather than every minute because it scans every member's
  avatars, nicknames and usernames, and little changes between ticks (L-10). The last trim's time is in memory, so a
  restart trims again; it's set only when the trim succeeded.
- The purge runs before the trim, each its own item: a failed purge doesn't stop the trim, but a database outage fails
  the tick at the purge.
- The purge deletes at most 5,000 messages a tick, oldest first (LOG-7): about 6,600 come due a day (spec 2.1), so a
  backlog after downtime is cleared over a few ticks instead of in one long statement.
- 31 days was one more than the log posts' 30 for L-2; since spec 3.10 doesn't save the bot's messages, nothing ties
  the two any more, and the period was kept as it was (spec 3.13, OQ-1).
- The trim never deletes a member's newest row, which is what `UserLogSql.Record` compares against, so it doesn't race
  the user log.

### Shared: user info, attributes, alerts, gateway

#### `ShowUserInfo` and friends (`Grimoire/Features/Shared/UserInfo/`)

- `UserInfoSql` holds /UserInfo's own statements (spec 3.6, section 6.8).
- `UserInfoCommand` has no module gate because each section checks its own module, so the profile shows with every
  module off.
- `Profile` is SIN-15: a member's header comes from the guild; anyone else's from their account.
- `LevelSection.CanGainXp` is None when the exclusions couldn't be read: "Unknown", not a guess (I-5). The level uses
  today's formula until spec 3.15 brings DD-7's `LevelCurve` (OQ-2).
- `ShowUserInfo.Level` returns None when the rewards can't be read because the rest of the profile is still worth
  showing (I-5).
- `ShowUserInfo.Sins` leaves out pardoned and lapsed sins (Q34, DD-1).
- `UserInfoEmbeds.Info` keeps the unported command's section order and wording.

#### `RequireUserGuildPermissionsAttribute` (`Grimoire/Features/Shared/Attributes/RequireUserGuildPermissionsAttribute.cs`)

- The check needs no special case for the owner or Administrator: DSharpPlus's `Permissions` already counts them as
  having every permission.

#### `GuildStatus` (`Grimoire/Features/Shared/GuildStatus.cs`)

- The count is DSharpPlus's cache (`JoinedGuilds`): DSharpPlus removes a guild before raising `GuildDeleted`, so the
  leave is already counted (KI-100). A guild that goes unavailable in an outage stays counted.

#### `DurationType` (`Grimoire/Features/Shared/SharedDtos/DurationType.cs`)

- It is the lock commands' end time, until spec 3.5 moves them onto `ModerationDuration`.

#### Alerts (`Grimoire/Features/Shared/Alerts/`)

- Spec 3.20. `Alert.TraceId` is the trace id when the alert was raised inside a span (spec 1.6). A random error id,
  raised outside any span, isn't a trace, so it gets no link (spec 1.6, OQ-9).
- `AlertKey`'s hash input is the one the old `AlertService` used (`Type|Discriminator|Exception|frame`), so open rows
  keep merging across the upgrade; `AlertKeyTests` pins three known keys.
- `AlertSettings` keeps `channelId` as the urgent channel so existing deployments keep working, and is read once at
  startup (OQ-6): a bad value logs a warning then, not on every alert.
- Warnings never queue: `LiveAlertIO.Send` merges them into the in-memory `WarningBatch` at once, so a stuck urgent post
  can't hold them up. Only urgent alerts queue, and a full queue drops (and logs) rather than wait, because callers
  must never wait on alerting.
- `PendingWarning.Guilds` is an ordered `Seq`, not a set: the SQL merge keeps the stored guilds first, and the batch
  merge keeps the same order so `MergeCases` checks both.
- `UrgentAlertPoster` owns its cooldown and never raises an alert or a guild issue about its own channel: that alert
  would queue behind itself. A failed post leaves the cooldown untaken (OQ-5), so the next repeat tries.
- `WarningReports` runs the flush and the report as two items of one worker, flush first, so nothing writes the rows
  between the report's read and its mark. A failed flush puts the batch back for the next tick, ahead of what arrived
  meanwhile (it may pass 200 kinds for a tick). `StopAsync` flushes once more after the last tick.
- Whether today's report went out is read from the rows (`ReportedSince`, OQ-2), so a restart doesn't post twice.
  A day without a warning channel, or with nothing open, is still done, so pruning runs once a day either way.
- `AlertMessages.Urgent` cuts the exception text before the message, and closes the fence through `MarkdownText.Fence`,
  so a cut post never leaves a code block open. The report embed stops at 15 entries; the full report is attached
  so nothing is cut.

#### Gateway (`Grimoire/Features/Shared/Gateway/`)

- Spec 3.20, OQ-1. DSharpPlus (nightly-02614, still in 02624) never raises the disconnect, zombie or resume events (DSP-2), so the
  gateway's health comes from the transport: `TimedTransport` decorates DSharpPlus's `ITransportService` and stamps
  every frame read. Heartbeat acks arrive at least every ~41 s, so a minute without a frame is a gap and two minutes
  is down.
- `AddTimedTransport` re-registers whatever `ITransportService` is registered last, so it must run after anything that
  replaces the transport (the test harness's fake gateway calls it again).
- `GatewayState.Seen` is false until the first frame, so connecting at startup is never reported as a gap.
- A gap is reported ten seconds after it ends, so a `SessionCreated` that follows its first frames decides between
  "resumed" and "new session".

### Shared: guild log

#### `GuildLog` (`Grimoire/Features/Shared/Channels/GuildLog/GuildLog.cs`)

- The publisher receives the same singleton instance through injection, so there is only ever one queue.
- The log gate (Q26b, LOG-2) lives in `GuildLog`, so no log skips it. Ported code reaches it through
  `GuildLogs<RT>.Post`.
- The queue waits when full: backpressure instead of unbounded memory growth.
- `QueuedCount` feeds the `grimoire.guildlog.queue.depth` gauge (spec 1.6).
- `PendingCount` (queued, or taken by the publisher and not yet `Finished`) is read only by the integration tests'
  `GrimoireTestBot.SettleAsync`, which needs to know when no post is left (integration test performance, 2026-12-13).
- `EnqueueAsync` keeps the span context beside the message so the publisher's span can link back to it (spec 1.6,
  section 3.7); the `GuildLogMessage` record itself stays free of tracing types.
- `SendLogMessageAsync(GuildLogMessageBase)` is the bridge for code not yet ported. The time it's queued is when its
  event was handled (defect 27).
- The gated overload runs `build` on the caller because the publisher's single reader would otherwise wait on every
  avatar and image download (LOG-2).
- `IsLoggedAsync` treats a failed settings lookup as "no" because the publisher would make the same lookup and drop the
  log too. That is the gate's own rule (spec 1.4, section 3.9), not a default hiding a failure.
- Messages still queued at shutdown are not posted because stopping also cancels the publisher's read loop.

#### `GuildLogMessage` (`Grimoire/Features/Shared/Channels/GuildLog/GuildLogMessage.cs`)

- `GuildLogMessage` is Q26, SH-10 (spec 1.4, section 3.8). `At` is when the event happened so a backed-up queue
  doesn't make the log late (defect 27).
- The record can't prevent its builder being mutable.
- `GuildLogMessageBase` and its subtypes are the bridge for code not yet ported (spec 1.4, OQ-1). Each Phase 3 section
  moves its sites to `GuildLogMessage`'s factories; Phase 5 deletes them.
- `GuildLogTextMessage` was called `GuildLogMessage` before the record took the name.

#### `GuildLogPublisher` (`Grimoire/Features/Shared/Channels/GuildLog/GuildLogPublisher.cs`)

- The post goes through the Discord edge (spec 1.4) and isn't retried (Q25): a 502 may come after Discord already
  posted it, and a retry would post it twice. The single reader moves straight on instead of holding every guild's logs
  for the length of a retry (defect 11).
- Only shutdown may end the read loop.
- Every post taken from the queue is marked `Finished` in a `finally`, whatever its outcome, so `GuildLog.PendingCount`
  drops back to zero.
- The span per post is spec 1.6, section 3.7.
- The module and channel are checked again before posting: the setting can change while the message waits in the
  queue.
- The send takes no cancellation token: DSharpPlus's send can't be cancelled anyway, and registering on the service's
  stopping token races the host disposing it at shutdown (`ObjectDisposedException`). Shutdown is still seen from the
  token afterwards.
- A missing channel or refused post is reported as a guild issue so the guild hears why its logs are lost. The daily
  throttle stops this looping when the channel the bot can't post in is the mod log itself.
- `Report` doesn't wait: the report is posted through this same queue, and if the queue were full, waiting for room
  would wait on this loop, the only reader.

### Shared: command handler, bot deletions, guild issues, settings commands, PluralKit

#### `CommandHandler` (`Grimoire/Features/Shared/CommandHandler.cs`)

- Open TODO from the code: convert the handler's members to static methods if DI is not possible.
- `IAlertIO` and `IGuildIssueIO` are resolved from the service provider at each use, not injected: the handler is
  built while `DiscordClient` is, before the rest of the graph.
- Known noisy exception types (`NullReferenceException`, `UniqueConstraintException`, `NotFoundException`) are still
  recorded, but only as warnings in the daily report. `NotFound` usually means a guild, channel or message was deleted.
- On `UnauthorizedException` the guild issue is recorded for the guild and for us before the moderator is told what
  went wrong: the reply throws if the interaction was already answered or deleted. For the same reason the alert for an
  unexpected exception is sent before the error reply.
- A command run through `CommandRunner` never throws, so its outcome (a refusal, an outage) is recorded there; the
  executed event only logs the outcome `CommandOutcomes.Of` gives.
- `RecordDuration` implements spec 1.6, section 3.7, for ported and unported commands alike. It times from Discord's
  timestamp, gateway delay included, because that is what the user waits for.
- `SlowCommandThresholdMs` times the whole command, deferred or not, so it flags slow work, not missed
  acknowledgements. Discord's 3-second limit applies only until the first response, which most commands send at once
  by deferring.

#### `BotDeletions` (`Grimoire/Features/Shared/BotDeletions.cs`)

- `BotDeletion` is Q15. `ThreadLocked` comes from spec 3.5, `Spam` from spec 3.7, `Purged(By)` from spec 3.18b (OQ-1):
  it was an enum until `/Purge` needed to say who ran it, so the logs read "@Grimoire (purged by @mod)".
- `Expect` takes a batch and `TakeAny` takes any of a batch for `/Purge`'s bulk deletes (spec 3.18b): one `Swap` per
  batch, and the bulk delete log removes every id of its event at once. `Take` is `TakeAny` of one.
- `IBotDeletionIO` is Q15, HOT-4 part 2 (spec 3.5, section 2.6). It works as `BanHandoff` hands a ban to its event.
  The deleting code announces the message before the delete, so the gateway event can't arrive first.
- `LiveBotDeletionIO` is an `AtomHashMap` (C6).
- `LiveBotDeletionIO.MaxAge` is a minute because a delete's gateway event comes within seconds; an entry older than
  that belongs to a delete that failed.

#### `/Purge` (`Grimoire/Features/Shared/Purge/`)

- Spec 3.18b. It sits in `Features/Shared/` because it belongs to no module and posts to General's moderation log; it
  has no module gate, and `[RequirePermissions(ManageMessages)]` decides who may run it.
- Every page is read before the first delete (lookups before writes), so an outage while reading deletes nothing. A
  failure in the first batch fails the command; a later one stops the purge, and the reply and the mod log give what
  went (spec 3.18b, section 2.2). A later batch's `Forbidden` is still reported as a guild issue.
- `PurgeWindow.Margin` (5 minutes inside Discord's 14 days) keeps a message from ageing past the limit between the read
  and the delete: Discord refuses a whole bulk delete for one old message. Older messages are left, and the reply says
  so (OQ-4); deleting them one at a time would take minutes at the single delete's rate limit.
- `/Purge User` reads at most 1000 messages (KI-24); `/Purge All` reads only as many as asked.
- A batch of one goes through the single delete: Discord's bulk delete takes 2 to 100.
- Text `!purge` scans from before its own message and deletes that message with the first batch, uncounted, and
  replies by DM (OQ-2): a public reply to a message the purge removes would fail, and the channel is left clean.
- `LiveDiscordIO.BulkDelete` goes by id through the bot's `DiscordRestApiClient` (OQ-3): `DiscordChannel.DeleteMessagesAsync`
  takes entities, which snapshots can't give back. The factory's client is the one `DiscordClient` uses, so rate limits
  are shared.
- The audit reason is plain text ("/Purge by mod"): Discord shows mentions there as raw ids (UX 4).

#### The `MessageCreated` pipeline (`Grimoire/Features/Shared/Messages/HandleMessage.cs`, `MessageTelemetry.cs`)

- One handler instead of five is Q14 (HOT-3, HOT-4 part 1), confirmed by the owner again on 2026-12-14 over separate
  handlers with a handoff (spec 3.9, OQ-7): it gives one order, one copy of the message, one read of `Modules`, and
  failures by step name.
- The lock and the spam filter decide before the message log saves, and delete after it (OQ-1): a delete that reached
  `DeleteMessageEvent` before the row was saved wasn't logged at all.
- A message the lock or the spam filter removes runs no custom command and earns no XP (Q15, OQ-2). The fate follows
  the decision, not the delete (OQ-4), and a decision that failed keeps the message (OQ-3).
- The lock's gate takes every kind of message, as before the pipeline; the others take regular messages and replies
  (OQ-5). The custom command runs before XP so its reply doesn't wait for XP (OQ-6).
- A failed `Modules` read fails the whole handler (OQ-9): running with every module off would ignore the guild's
  choice just the same.
- No span per step (OQ-8): the calls' own spans show the detail, and a failed step is a span event.
- `MessageContext.From`'s `ReSharper disable` is there because DSharpPlus hasn't finished its nullable annotations.
  The guild's name and the owner flag come from the event's guild, as 3.7's copy did.

#### `GuildIssueCatalog` (`Grimoire/Features/Shared/GuildIssues/GuildIssueCatalog.cs`)

- Lock and Unlock need Manage Roles because changing a channel's permission overwrites takes it (KI-102).
- `BotMissingPermission` covers refusals from ported code (spec 1.4, section 3.7). It names the channel for a
  channel-specific refusal so a moderator fixes the overwrite and not the role. Some operations already name their
  channel ("send a message in <#1>"); the rest get it added.
- `RewardsForDeletedRolesRemoved` can't repeat: each reward is only removed once.
- The lock issues come from spec 3.5; the spam filter's delete issue from spec 3.7, UX 5.
- Every entry gives an `IssueCheck` and an `IssueFix` (spec 3.8c, Part B, section 3.5). The check is stored with
  the issue rather than parsed back out of the code (OQ-21), so the code stays only a key. `IssueFix` is a guess by
  kind: only `/Diagnostics Fix` knows what it can do on a given server (OQ-23), so the post says "likely" and keeps
  the hand fix.
- `BotMissingPermission`'s check comes from the refusal's permission name, parsed back through
  `LockPermissions.NameOf` (`PermissionNamed`); a name that doesn't parse is `IssueCheck.None`, by hand.
- `LogChannelCannotPost` lists everything the log needs, not what was missing: Discord's 403 doesn't say which bit,
  and the publisher doesn't have the channel's type, so it words it for a text channel. Check names the exact bit.
- `RewardRolesNotGrantable` takes each role's `RewardRefusal`, worked out in `GrantRewards` from the bot and the role at
  the moment of the refusal; `Unknown` means none of the reasons holds by then. The fix lines are distinct, so
  "Give my role **Manage Roles**." is said once for any number of roles.
- `CannotEnforceThreadLock`'s `CanLock` names a thread, which the layout doesn't hold, so its recheck is `Unknown` and
  it ages out.

#### Settings cleanup (`Grimoire/Features/Shared/SettingsCleanup/`)

- Spec 3.8c, Part A. A channel, thread or role Discord deletes comes off every setting of a module that's on, written
  as the bot (a settings version needs a who, spec 2.5).
- **A module that's off isn't cleaned** (owner, 2026-12-13, OQ-1): spec 3.1's rule that an event never reads a disabled
  module's documents holds. Once the module is on again, `/Diagnostics Check` shows what's left (Part C), and 3.8d's
  scan removes it.
- Each document is read first (a cache hit as a rule) and written only when it names the deleted id, so a channel no
  setting names costs no database round trip; `Settings<RT>.Update` always reads the latest version from the database.
  The cache is write-through, so the read can't miss a setting the bot saved.
- The pure class is `Cleanup`, not the spec's `SettingsCleanup`: a type named like its own namespace's last segment
  makes `SettingsCleanup.X` resolve to the namespace from the rest of `Grimoire.Features.Shared`.
- The cleanup's messages describe the deleted channel or role by what it was set up as ("The delete log channel",
  "The reward role for level 20"), with its name in parentheses when the event carried one (owner, 2026-12-13): the
  thing is gone, so a mention shows nothing useful and an id means nothing to a moderator. So `SettingsRemoved` is
  the one issue that holds a name, which also reaches the operator alert, whose message is the issue's summary.
- `Cleanup<RT>.Many` is the one list of documents the delete handlers and the weekly scan clean, in the order the
  moderators are told about them (the spec's `CleanupDocuments`). Each entry says whether the document can name a
  channel, a role or both, so a document that can't name what was deleted isn't read. `Cleanup.Without` folds several
  ids through the single-id cleanups, so the scan writes each document once.
- The weekly scan (spec 3.8d, `SettingsScan.cs`) catches what the delete events miss: a channel or role deleted while
  the bot was offline, or while its module was off. It looks up only what the layout doesn't hold (a missing channel
  may be a thread or one the bot can't see), removes only what Discord answers is deleted, and writes only after
  `ConfirmJoined` (owner, 2026-12-14: "only make changes to guilds that we can confirm we currently are in"). A
  server that can't be read, a lookup answering Unknown Guild, or an unconfirmed membership change nothing and aren't
  recorded, so the server is tried again on the next tick. The mute role is looked up too, though it isn't a
  `SettingReference`. The scan's message is one issue (`settings.removed:scan`, replaced by the next scan's) or one
  line, never one per id, since the names are gone.
- `SettingsScans` holds one row per server, the time of its last finished scan; a server is due after seven days,
  never-scanned servers first, 25 a tick, each an item of its own.
- `SettingReferences.LogOrder` lists the logs as the settings commands do, not in `GuildLogType`'s order.
- `SettingReferencesTests` compares the documents' members that name a channel or role, found by reflection, with a
  table of samples, so a new setting fails the test until `SettingReferences.Of` and `Cleanup` cover it. The mute role
  is the one setting that isn't a reference: Moderation's own diagnostics check it.

#### Stranded items (`Grimoire/Features/Moderation/StrandedItems.cs`)

- Spec 3.8d, Part B. The plan first said to purge the rows of a server the bot left; the owner chose instead
  (2026-12-14)
  that they "act like the mute or lock expired": a row past its end in a server the bot isn't in becomes `Expired` at
  its end time, the time it ended rather than when the worker noticed, with `LastFailure = 'BotRemoved'` for a mute or
  a channel lock, since its role or overwrite was never taken off. A thread lock expires with no failure: nothing on
  Discord needs undoing.
- It waits for `GuildsDownloaded` and then asks Discord for each server (`GetGuild`, which isn't cached for a server
  the bot left): only `NotFound` expires anything, so an outage or a stale cache never does. A server still in the
  stale cache (DSP-12) keeps its items in force until a restart, which is the safe direction. With no server joined
  at all the tick does nothing, as the mute and lock workers do.
- At the end time, not the end plus the retry window: the window exists for refusals, which can't happen where the
  bot can't act.
- `ItemFailure.BotRemoved` is never an outbox try (`ItemFailures.Of` never returns it); only this worker writes it.
  Migration `AddBotRemovedFailure` widens the `LastFailure` checks on `Mutes` and `ChannelLocks`.
- `/Unlock` treats a `BotRemoved` expiry like a lift that gave up (`UnlockCase.GaveUp`). `/Unmute`, with no mute in
  force, uses the role of the member's latest mute when it expired with `BotRemoved` (`MuteSql.LatestUnlifted`), but
  only when the member still holds that role (`UnmuteCase.HeldStrandedRole`); otherwise the configured role, as
  before. The spec passed it ahead of the configured role unconditionally, which would have said "is not muted" to a
  member holding only the configured role while the old one still exists.
- The rejoin notice (`StrandedItemsRejoin`) runs on `GuildCreated`, which DSharpPlus raises only for a server it didn't
  have cached, so a restart's guild download (`GuildAvailable`) doesn't repeat it. It lists the `BotRemoved` items of
  the past 30 days as one guild issue, `moderation.ended-while-away`, with mentions (ids, never names) and at most ten
  of each kind.

#### `ReportIssue` (`Grimoire/Features/Shared/GuildIssues/ReportIssue.cs`)

- The Moderation log gets each problem only once a day so a repeating failure does not spam it. The issue is posted
  by the report itself, not through the guild log queue, so the throttle is taken only when the post went out (spec
  3.20, OQ-4): an unset or failing mod log releases it, and the first report after the log is fixed posts.
- Each report is recorded first (spec 3.8c, Part B) in `GuildIssues`, one row per guild and code, kept seven days.
  The issues have their own table, not `AlertOccurrences` (OQ-8): an alert row merges one alert across up to 20
  guilds and keeps one sample message, which may be another guild's.
- A deleted or refused mod log is recorded as its own issue (`log.channel-missing`, `log.cannot-post`) without a post,
  and never again when the issue reported was that one, so the report can't loop.
- `LiveGuildIssueIO` resolves `GrimoireEnv` lazily: `GrimoireEnv` holds `IGuildIssueIO`, so taking it at construction
  would be a dependency cycle. The report runs detached, linked to the span that raised it.
- `GuildIssueSql.Record` isn't retried: it counts, so a retry after a lost answer would count twice. A failed record
  is logged and counted (`grimoire.guild_issues.recorded`, `outcome` `failed`) and never stops the post or the alert.
- `GuildIssueSql.Resolve` is a write, so `Db<RT>` doesn't retry it either (the spec called it retried). A failed
  delete is harmless: the next Check clears it.
- The footer names `/Diagnostics Check` and `/Diagnostics Fix` without backticks: an embed footer shows no markdown.

#### `IssueChecks` (`Grimoire/Features/Shared/GuildIssues/IssueChecks.cs`)

- `StillHolds` answers from the layout only. A channel the layout doesn't hold (a thread, or one deleted or hidden)
  is `Unknown`, so it ages out; Part C's lookups can sharpen that.
- It works the bot's permissions out with `EffectivePermissions` rather than Moderation's `BotIn`, so Shared doesn't
  depend on Moderation's diagnostics; `CanLock` does use `LockPermissions.BotLacks`, `/Lock`'s own rule.
- `IssueCheckJson` sets `AllowOutOfOrderMetadataProperties`: Postgres's `jsonb` reorders an object's keys, so `kind`
  isn't first when the check is read back, and System.Text.Json otherwise refuses that. The integration test that
  reads a recorded check found it.
- Its polymorphism is configured in the options' resolver, not with attributes, so the domain records stay plain.
  Stryker reports the resolver's mutants as surviving: the options are a static, resolved once per test process, so
  a mutant switched on later never reaches them. The round-trip tests cover that code.

#### Settings commands (`Grimoire/Features/Shared/Commands/`)

- `/GeneralSettings UserCommands` (`Features/Shared/GeneralSettings/SetUserCommandChannel.cs`) needs no bot
  permissions in the channel: replies there are interaction responses, so the bot needn't be able to send in it. It
  still refuses a category, forum or media channel (spec 3.18).
- Turning the moderation log off isn't logged: `GuildLogs.Post` reads the setting after the write, so the entry has
  nowhere to go. A channel the bot can't post in is refused up front; a wrong choice would otherwise only show up as a
  setup problem once the first log fails.
- `ChannelPick` (`ChannelPick.cs`) is spec 3.18, OQ-2: one parameter that slash fills from the three choices and text
  fills from `off`, `here`, an option name, or a channel mention, link or id. The slash registration is unchanged
  (an integer with the same names and values). A setting name in text is the enum member's name (`deletelog`), not a
  shorter word: DSharpPlus registers its own `EnumConverter<T>` for every enum parameter, so a converter of ours
  can't take over an enum's text form.
- `ChannelLine` (`ChannelLine.cs`) is what every settings view shows for a channel: the mention, "deleted channel"
  with the id when Discord no longer has it, or Off. A lookup failure fails the view rather than guessing.
- `/Modules` (`Features/Shared/Modules/`) toggles a `ToggleableModule`, which has no General: the old runtime refusal
  is now a type (spec 3.18).
- `SettingsHistoryView` is spec 3.1, section 3.8. It holds the wording, so it lives in the feature, not the settings
  domain (DD-10). Its describers are one per document; field names follow the commands that set them (spec 3.1, UX 2).
- When describing a version, the next row is the one before it; past the oldest stored version, the guild had the
  defaults.
- Channel, role and user mentions render as the name, or as "unknown" for one that was deleted, without a lookup.
- `/settings` is spec 3.1. It is not gated on a module because a disabled module's history is still worth seeing.
- `SettingsHistoryRequest.Validate` is Q2a; the call is spec 3.5b's `ModeratorCall`.
- `LogChannelSetting<RT>` (`LogChannelSetting.cs`) is spec 3.16, OQ-3: the ported channel setter, used by
  `/LevelSettings LogSet` and `RewardLogSet` and, from 3.18, by `/Log`, `/GeneralSettings ModLogChannel` and
  `/ModSettings PublicBanLog`. `LogChannelKind.For` derives Attach Files from `LogChannelRules.SendsFiles`. It checks the channel through `PermissionsIn`, never the cache. A thread needs Send
  Messages in Threads, not Send Messages; a category, forum or media channel can't hold posts. A value that's already
  set is a yellow "already" with no log.
- `TextPages` packs lines into 2048-character pages, never splitting a line; it moved here from `SinEmbeds` once
  other modules used it.

#### `MentionText` (`Grimoire/Features/Shared/MentionText.cs`)

- The mention strings for the typed ids, moved out of `ModerationEmbeds.Mention` once Leveling used them. Not
  `Mentions`: DSharpPlus has a `DSharpPlus.Entities.Mentions`, and the two would be ambiguous wherever both
  namespaces are imported.

#### PluralKit (`Grimoire/Features/Shared/PluralKit/`)

- `ProxyLookup` is spec 1.5, section 3.2. `ReplacedByProxyOfDeletedMember` is Q37: no link is saved because
  `ProxiedMessageLink` keeps both ids required.
- `PluralKitWindow` is spec 1.5, section 3.3. PluralKit deletes an original within a second or two of posting the
  proxy, so a delete of an older message isn't PluralKit's. 60 s is well inside the 30 minutes PluralKit answers for
  originals.
- `PluralKitOptions` is spec 1.5, section 3.8, KI-101. The endpoint gets a trailing `/` so `messages/{id}` resolves
  under `/v2/` and not beside it.
- `DeletedMessageLookup` is spec 1.5, section 2.2. The lookup is optional: whatever goes wrong, the delete is still
  logged (I-3). A refusal or a bug won't fix itself, so someone is told; the daily warning report collects repeats.
- `LogDelete` calls `DeletedMessageLookup` (spec 3.10). Only cancellation gets through it, at shutdown.
- `PluralKitMessage` holds only the fields the bot reads, on purpose: each extra required or typed field is one more
  way for a change to PluralKit's API to make the lookup fail. `Classify` is LOG-4, Q37: ids are parsed once, at the
  edge, and an unreadable or mismatched answer is `Unavailable` so the delete is logged as usual rather than linked
  wrongly. PluralKit sends no system or member when the member was deleted (Q37).

### Host and utilities

#### `Program` (`Grimoire/Program.cs`)

- `Host.CreateDefaultBuilder` loads `appsettings.json`, then `appsettings.{Environment}.json`, then (in Development)
  user secrets, then environment variables, then the command line. Later sources win, so an environment variable such
  as `TOKEN` or `CONNECTIONSTRINGS__GRIMOIRE` overrides the shipped file. Don't add the file again after them (SH-1).

#### `GlobalSuppressions` (`Grimoire/GlobalSuppressions.cs`)

- The `DSP0007` suppression is a DSharpPlus analyzer false positive. Open TODO: remove it once the DSharpPlus analyzer
  is fixed.

#### `GrimoireServiceRegistration` (`Grimoire/GrimoireServiceRegistration.cs`)

- Integration tests call `AddGrimoire` too, then swap the Discord gateway transport and REST handler for fakes.
- EF and Dapper share one `NpgsqlDataSource`, one pool (spec 1.3, OQ-1). The connection string has no
  `Include Error Detail`: Postgres's `Detail` holds row values; the error log has the rest (spec 1.3, section 3.6.1).
  The data source is named `grimoire` so Npgsql's pool metrics are tagged with that rather than with the connection
  string (spec 1.6).
- `CommandHandler` replaces DSharpPlus's log-only `IClientErrorHandler` default so event handler and gateway errors
  raise alerts.
- `GatewayClientOptions.ZombiedThreshold` is 1 (spec 4.3, OQ-2), Discord's documented rule: resume once a heartbeat
  goes unacknowledged until the next is due. DSharpPlus's default of 5 is about 3.5 minutes at Discord's 41.25 s
  interval, past the watchdog's two-minute `DownAfter`; with 1, a zombied connection resumes within about 83 s and
  shows as a gap warning, not an urgent alert. The other gateway options keep their defaults.
- The gateway decompressor is DSharpPlus's default, zstd over .NET 11's `ZstandardDecoder`, since 02621 (spec 4.3,
  OQ-1). Before, DSharpPlus fell back to zlib when it couldn't load a native `libzstd`, which the runtime image
  doesn't expose under that name. The harness's frames are plain JSON, so only a run against Discord checks it.

#### `RetryBackoff` (`Grimoire/Utilities/RetryBackoff.cs`)

- The backoff exists so a permanent problem (for example missing permissions) is not retried every few seconds.
- The delays run 30 s, 1 m, 2 m, 4 m and so on up to the maximum; the exponent is capped at 20 so it cannot overflow.

#### `DiscordStartService` (`Grimoire/Utilities/DiscordStartService.cs`)

- Migrations are applied as one chain for both schemas (spec 2.0).
- `StopAsync` doesn't disconnect (spec 4.3, OQ-3). On DSharpPlus 02624 a second `DisconnectAsync` throws (DSP-18), and
  the container's `DiscordClient.Dispose` always disconnects, so a disconnect here made every shutdown end in an
  unhandled exception. The cost: the gateway now closes after `UrgentAlertPoster` and `GuildLogPublisher` have
  drained, so a log for an event in those few seconds is dropped. Put the disconnect back on a nightly that fixes
  DSP-18.

#### `Attachments`, `AttachmentEmbeds` (`Grimoire/Features/Shared/Attachments/Attachments.cs`)

- Discord caps a message at 10 embeds and 6,000 characters across them, so only the first embed carries the log's
  text, fields and lists. Embeds that share a URL show as one gallery, up to four images each.
- A file over the unboosted upload limit is refused by Discord, losing the whole log, so such files are not attached.
- Files are added with `AddFileOptions.ResetStream` so the stream is reset after sending and a retry of the post
  uploads the image again.
- Images are downloaded whole into memory at once, while the signed URL is fresh, so they can be uploaded again on a
  retry. The download stops one buffer past the limit, so a body sent without a length can't fill memory.
- Rows saved before full URLs were stored hold only the file name, which can't be downloaded.
- `AttachmentRef.Parse` takes the name from the URL's path so the signed query string Discord adds to attachment URLs
  is left out. A failed download is logged by host and file name, never the URL, whose query is a signature.
- Images aren't stored in the database (owner, 2026-12-15): most deletes come well within the URLs' day, and only 2 of
  39 recent deletes with attachments came later.

#### `DiscordRetryPolicy` (`Grimoire/Utilities/DiscordRetryPolicy.cs`)

- It is the retry for unported code (SH-15). A call that creates something is never retried because a 502 may come
  after Discord already did it (Q25). Ported code uses `Discord<RT>`, whose retry is shorter (spec 1.4, section 3.6).

## Part 5: Migrations, build, deployment and scripts

### Migrations

#### `GrimoireMigrationsDbContext` (`Grimoire.Migrations/GrimoireMigrationsDbContext.cs`)

- It is the single migrations context (spec 2.0, C12). Both schemas share one ordered chain so a data copy always runs
  before the schema change that depends on it.
- It is never queried: the runtime contexts serve queries until their features are ported, and they have no
  migrations of their own.

#### `MigrationRunner` (`Grimoire.Migrations/MigrationRunner.cs`)

- The runner applies the chain at startup (spec 2.0).
- `MigrationRunner.CommandTimeout` is 30 minutes because a migration can rewrite a large table in one statement, which
  Npgsql's default of 30 seconds cannot fit, and a timeout rolls the migration back (P-3). Section 2.1 measured the
  longest statement at about 2 minutes on production.
- `MigrationRunner.AddMigrations` registers no retrying execution strategy: a failed migration is rolled back and the
  host stops, so a retry would change nothing.

#### `RemoveUnneccessaryKeys` (`Grimoire.Migrations/Migrations/20240914022701_RemoveUnneccessaryKeys.cs`)

- Its three raw `DELETE … USING` statements have no trailing semicolon. EF runs each statement on its own, so startup
  and `database update` apply it, but a migration script that includes it (from the first migration, or
  `--idempotent`) fails in psql or pgAdmin, where the statement runs into the next one. The migration is in production
  and stays as it ran (spec 4.2, OQ-3); the measurement runbooks script only from `SpamFilterOverrides` on.

#### `ModelRedesign` (`Grimoire.Migrations/Migrations/20260524033203_ModelRedesign.cs`)

- `Up` runs in phases, and `Down` reverses them in reverse order (7, 6, 5, 4, 3, 1).
- Phase 1, `SinReasonHistory`: the table is created before the reasons are copied, so the `INSERT` can reference it.
  Every non-empty `Sins.Reason` is copied into it before the column is dropped.
- Phase 2 was removed by spec 2.3: pardons keep main's key, `SinId` (Q8). `GrimoireSchema` adds their reason history.
- Phase 3 drops the `Mutes` to `Sins` foreign key and the `Trackers` table. Its reversal needs nothing extra: `Down`
  recreates `Trackers` earlier.
- Phase 4, custom commands: the new columns are added with safe defaults before the data is backfilled.
  `CustomCommands.CommandType` comes from the old `IsEmbedded` flag. `CustomCommandsRole.RoleType` comes from the
  command's `RestrictedUse`: a restricted command's roles were the only ones allowed to use it (`Allow`), and an
  unrestricted command's roles were the ones denied it (`Deny`), matching main's `GetCustomCommand.IsUserAuthorized`.
  The keys are swapped in this order: drop the foreign key, drop the primary keys, drop the stale columns, add the
  new primary keys, add the new foreign key.
- Phase 5, `MessageHistory`: `Action` stays an integer. `GrimoireSchema` turns it into the discriminator strings in
  the same rewrite as the bigint ids (Q9, spec 2.3), so the table is written once and never updated as a whole.
- Phase 6, `ProxiedMessages`: rows with a null `SystemId` or `MemberId` are deleted before the `NOT NULL` constraint
  is enforced.
- Phase 7, `XpHistory`: drops the foreign keys and indexes that were never removed from the database but were gone
  from the model. `Type` is still an integer here, with the old enum 0 Earned, 1 Awarded, 2 Reclaimed, 3 Migrated,
  4 Created. The migration fails fast if any Awarded row has no `AwarderId`. It nulls `AwarderId` on rows that have
  no moderator; Reclaimed rows keep theirs, since main's `ReclaimUserXp` stored who took the XP there and
  `ReclaimedXp.ModeratorId` reads it back. Created rows (zero-XP user-join records, unused) are deleted.
- `Type` stays an integer and its index is built after the rewrite: `GrimoireSchema` converts `Type` in the same
  `ALTER TABLE` as the bigint ids, so the table is rewritten once (Q9, spec 2.3).

#### `DropOrphanedCustomCommandGuildFKs` (`Grimoire.Migrations/Migrations/20260524202942_DropOrphanedCustomCommandGuildFKs.cs`)

- The three foreign keys it drops were created by the original `CustomCommands` migration but not dropped by
  `ModelRedesign`. The model snapshot no longer references them, so they were database-only artifacts; `Guild` and
  `Role` are scheduled for removal.
- The single-column indexes it drops on `CustomCommands` and on the role table were superseded by the composite
  `IX_CustomCommands_GuildId_Name` added in `ModelRedesign`.

#### `DropOrphanedLegacyForeignKeys` (`Grimoire.Migrations/Migrations/20261025042202_DropOrphanedLegacyForeignKeys.cs`)

- `DomainRemodel` dropped these foreign keys, but `ModelRedesign` replaced it without those drops, so they survived in
  the database while the model snapshot forgot them (see also `DropOrphanedCustomCommandGuildFKs`).
- They point at the obsolete `Guilds`, `Members`, `Users`, `Channels`, `Roles` and `Messages` tables, which nothing
  writes to any more, so every insert for a guild or member that joined after the redesign failed. The tables and
  indexes stay.

#### `SyncIndexesWithModel` (`Grimoire.Migrations/Migrations/20261025042846_SyncIndexesWithModel.cs`)

- It drops the indexes and the `Members` alternate key left behind by the foreign keys that
  `DropOrphanedLegacyForeignKeys` removed; the model snapshot no longer lists any of them.
- `idx_leaderboard_view_guild_user` is kept: `REFRESH MATERIALIZED VIEW CONCURRENTLY` needs it.
- The `Sins` indexes it creates had been declared by the model since `ModelRedesign`, but no migration had created
  them. They replace `IX_Sins_GuildId`, `IX_Sins_ModeratorId_GuildId` and `IX_Sins_UserId_GuildId`.
  `IX_Sin_Id_GuildId` is no longer created: the primary key on `Id` serves it (Q6, spec 2.3).

#### `AddReactionModel` (`Grimoire.Migrations/Migrations/20261025043315_AddReactionModel.cs`)

- The legacy `Reaction` table already exists, so it is converted in place instead of created.
- Its old key `(MessageId, EmojiId)` let only one member react with each emoji, and `EmojiId` 0 stood for every
  standard emoji. The new key is `(MessageId, UserId, Emoji)`, where `Emoji` is Discord's markup for a custom emoji
  and the emoji itself for a standard one. Old rows are unique under the old key, so they stay unique under the new
  one.
- Legacy rows never recorded when the reaction happened; the message's creation time is used as the closest known
  value.
- `Down` is lossy: the old key allows one row per `(MessageId, EmojiId)` and every standard emoji has `EmojiId` 0, so
  only one reaction per message and emoji id survives. The old table could only hold reactions that are present, so
  soft-deleted ones are dropped.

#### `RequirePardonModerator` (`Grimoire.Migrations/Migrations/20261025044354_RequirePardonModerator.cs`)

- The model has required a moderator on every pardon since `ModelRedesign`, but the column had been nullable since
    2023. Only `/Pardon` creates pardons, so a pardon always has a moderator.
- Older rows without a moderator cannot be repaired automatically, so the migration stops with a clear message
  instead of deleting pardons (which would un-pardon sins) or inventing a moderator.

#### `GrimoireSchema` (`Grimoire.Migrations/Migrations/20261119220145_GrimoireSchema.cs`)

- It is the public schema's final shape before the first deploy (spec 2.3): pardons as one row plus reason history (Q8),
  the unread `GuildId` copies dropped (Q11), `NicknameHistory` renamed (TD-9), bigint ids (P-9) with the string
  discriminators in the same rewrite (Q9), and the leaderboard view (Q12, Q12b, defect 23).
- It is hand-written because EF emits one `ALTER TABLE` per column, and Postgres rewrites a table once per statement.
- It runs after `DropOrphanedLegacyForeignKeys` because Postgres refuses a foreign key from bigint to numeric.
- The legacy tables are left alone: only the snapshot forgets them (D-20). P-7 drops them in a later release.
- `GrimoireSchema.BigintColumns` is checked against the model by a unit test, so a new id column on one of these tables
  can't be missed. `GrimoireSchema.CreateLeaderboardView` follows spec 2.3 and `docs/architecture.md` section 6.3.
- `Up` runs in eight steps:
    1. Guards. The `Type` and `Action` conversions have no `ELSE`, so an unknown value stops the deploy here with a
       message instead of quietly becoming Earned or Deleted. `ModelRedesign` has already deleted `Type` 4.
    2. The definitions of the foreign keys on or into the converted tables are saved as the database has them, then the
       keys are dropped: Postgres refuses a key between bigint and numeric, even for a moment.
    3. Pardons (Q8): main's key (`SinId`) stays and the reason moves to `PardonReasonHistory`. An empty legacy reason
       gets
       no row (spec 2.3, OQ-1), as `ModelRedesign` does for sins.
    4. One `ALTER TABLE` per table converts its ids and, on `XpHistory` and `MessageHistory`, the discriminator, so each
       table is rewritten once (Q9). `MessageHistory` drops `GuildId` in the same statement, so it isn't copied.
    5. The `NicknameHistory` rename (TD-9) is metadata only and runs after the table's rewrite.
    6. `IX_XpHistory_UserId_GuildId_Xp` is built once, on the rewritten table.
    7. The foreign keys are restored as they were. One that pointed at a legacy table would fail here, loudly.
    8. The leaderboard view is created once, in its final shape: ties broken by `UserId` (defect 23), members at 0 XP or
       less left out (Q12b), and the latest names (TD-9). The rank index makes the tie-break a guarantee (OQ-5).
- `Down` returns to the shape after `RenameAttachmentFileNameToAttachmentUrl`. Production's rollback is the backup (spec
  2.4), not `Down`. Pardons' `GuildId` comes back from the sin, and a pardon's reason from its latest wording.

#### Settings `Initial` (`Grimoire.Migrations/Migrations/Settings/20260524035623_Initial.cs`)

- `Mutes.ModeratorId` is null for the system, as for a spam mute (spec 3.7, OQ-5), the same as on `public."Sins"`.
- The data migration (spec 2.2, section 2.5) copies main's settings out of the legacy public tables into the
  documents and state rows. The source tables stay; a later release drops them (P-7), and the one chain (C12) keeps
  that drop after this copy.
- Documents: one version-1 document per guild and kind, holding only the values that differ from today's defaults, so
  a default stays a default. A document with nothing in it isn't written: a missing document means all defaults. Ids
  are strings and durations whole seconds (`SettingsJson`). A module flag is written only when it is on.
- Sentinels where the source has no equivalent: `SetAt = '0001-01-01T00:00:00Z'`, `SetBy`/`ModeratorId = 0`.
- Each block checks that its source tables exist. They always do once main's migrations have run; the guards stay as
  cheap insurance.
- Modules: every guild's module flags go into one document (C13).
- General: the moderation log and the user command channel.
- Leveling: the defaults are 3 minutes, base 15, modifier 50 and 5 XP.
- MessageLog: the three log channels. UserLog: the five log channels.
- Moderation: the public log, auto-pardon (default 10,950 days) and the mute role.
- Settings collections as documents (spec 2.5, C14): main's tables are state tables (one row per key; a removal deletes
  the row), so every row is in force. Each guild gets one version-1 document per collection it has anything in, with
  the sentinels above. Arrays are sorted by id and jsonb sorts object keys, so a copied document equals the one C#
  writes.
- Rewards: one object per guild, keyed by role. Level 0 becomes 1 (OQ-3, Q41b): every member is at least level 1, so
  the same members get the role. A null message is left out.
- XP exclusions: three sorted arrays per guild, each left out when empty. main created the three tables in one
  migration, so one guard covers them.
- Message log overrides: only what is in force (0 AlwaysLog, 1 NeverLog; anything else meant "inherit", which is no
  entry). Spam filter overrides work the same way, with 0 AlwaysFilter and 1 NeverFilter.
- Channel locks (from `public.Locks`): each one `Active`. The legacy table has no lock time, so the sentinel stands in.
  Its `ModeratorId` is nullable (`COALESCE` to the sentinel), and its `Reason` is an empty string when not set (`NULLIF`
  maps it to `NULL`).
- Mutes (from `public.Mutes`): every one `Active`, in force or overdue (OQ-2). On main a finished mute is deleted, so
  each row is one or the other. An overdue one expires on the first poll, which takes the role off if the member still
  has it. The moderator and time come from the mute's sin, and the role from the guild's settings, so the expiry
  removes the role that was given. main's `IX_Mutes_UserId_GuildId` (unique since `Init`) allows one mute per member,
  so none collides on `IX_Mutes_InForce`.

### Measurement and verification scripts

#### `seed_migration_test_data.sql`

- Inserts test rows into every public-schema table that the Settings `Initial` migration copies from. Run it before
  applying `ModelRedesign`, `DropOrphanedCustomCommandGuildFKs` and Settings `Initial`, to check that every data path
  migrates.
- It is safe to run on a production backup: every insert uses `ON CONFLICT DO NOTHING`, and the sentinel guild id
  `111000111000111001` is far from any real Discord snowflake. To clean up afterwards, run
  `DELETE FROM public."Guilds" WHERE "Id" = 111000111000111001;`, which cascades to all child rows through the existing
  foreign keys.
- Sentinel ids: channels `222000222000222001` to `...004` need real rows in `public."Channels"` (for
  `IgnoredChannels`, `Locks`, `MessagesLogChannelOverrides` and `SpamFilterOverrides`, in that order); the log channel
  ids `2009...`, `2008...` and so on are stored only as values. `333000333000333001` is the member, moderator and mute
  target; `444000444000444001` is the mute role and `444000444000444002` the level-10 reward role.
- Section 1 creates the base rows the foreign keys need. `Users` has no foreign keys. `Guilds.ModChannelLog` and
  `UserCommandChannelId` reference `Channels`, which reference `Guilds`, so the guild is inserted with nulls, then the
  channels, then the guild's channel references are back-filled (skipped if an earlier run set them).
  `IsXpIgnored` was dropped from `Channels`, `Roles` and `Members` by the `Message-Log-Overrides` migration.
- Section 2 enables every module so every conditional insert in the migration runs. The optional log-channel columns
  (`LevelChannelLogId`, the delete, bulk delete and edit logs, `PublicBanLog`, `JoinChannelLogId` and so on) all
  reference `public."Channels"`; they are left null to keep the seed self-contained, so the migration's
  `IS NOT NULL` guards skip those paths while module flags, interval conversions and scalar values are still
  exercised. Leveling uses non-default values (base 20, modifier 60, amount 8, 5 minutes) so the migration's
  "differs from the default" guards copy them. Auto-pardon is 365 days, expected to migrate as `365.00:00:00`.
- Section 3: `IgnoredMembers`' key is `UserId` alone, so there is one row per user across all guilds.
- Section 4: a lock's `ChannelId` references `Channels`, and `(ModeratorId, GuildId)` references `Members`.
- Section 5: `Sins.Id` is `GENERATED ALWAYS AS IDENTITY`, so the mute's sin is inserted first and its id captured;
  a guard prevents a second mute for the same user. `SinType` 1 is Mute.
- Section 6: a reward's `RoleId` references `Roles` and its `GuildId` references `Guilds`.
- Section 7: `ChannelOption` is stored as an int, 0 for AlwaysLog/AlwaysFilter and 1 for NeverLog/NeverFilter. The
  seed expects 0 on the message log override to migrate as `AlwaysLog` and 1 on the spam filter override as
  `NeverFilter`.

#### `verify_settings_migration.sql`

- Confirms that the Settings `Initial` migration copied every row of the seed from the public tables into the
  `Settings` schema. Run it after the migration. It uses the same sentinel guild id as
  `seed_migration_test_data.sql`, and each section prints the expected value next to the migrated one.
- It queries the earlier Settings shape (`GuildSettings`, `XpTrackedItems`, event-typed `ChannelLocks`, `Mutes` and
  `Rewards`), not the current documents and state rows.
- Expected `GuildSettings` rows (14; the optional log channels are null in the seed, so the `IS NOT NULL` guards skip
  them): `AntiSpamModuleEnabled`, `CustomCommandsModuleEnabled`, `LevelingModuleEnabled`, `MessageLogModuleEnabled`,
  `ModerationModuleEnabled` and `UserLogModuleEnabled` all `'True'`; `LevelScalingBase` `'20'` (default 15);
  `LevelScalingModifier` `'60'` (default 50); `ModerationLogChannel` `'200900200900200901'` and `UserCommandChannel`
  `'200800200800200801'` (both from `Guilds`); `MuteRole` `'444000444000444001'`; `SinAutoPardonDuration`
  `'365.00:00:00'` (default 10,950 days); `XpGainAmount` `'8'` (default 5); `XpTimeoutPeriod` `'00:05:00'` (default
  3 minutes).
- A spot check compares the interval to `TimeSpan` string conversions.
- Expected `XpTrackedItems`: 3 rows, `IgnoredChannel 222000222000222001`, `IgnoredMember 333000333000333001`,
  `IgnoredRole 444000444000444001`.
- Expected `ChannelLocks`: 1 row, channel `222000222000222002`, `EventType` `'Locked'`, the seed's reason,
  `PreviouslyDenied` 1024.
- Expected `Mutes`: 1 row, user `333000333000333001`, `EventType` `'Added'`, with a sin id.
- Expected `Rewards`: 1 row, role `444000444000444002`, `RewardType` `'Added'`, level 10, the seed's message.
- Expected overrides: `MessageLogChannelOverrides` `'AlwaysLog'` (source 0) and `SpamFilterOverrides`
  `'NeverFilter'` (source 1).
- The last query summarises the row counts for the test guild across all Settings tables.

#### `2.1-copy.sql` (`docs/langext-migration/measurements/2.1-copy.sql`)

- Migration spec 2.1: the copy run's C-2 and C-3. It writes; never run it against production. Its first statement
  stops it on any database not named `grimoire_21`.
- Superseded for rehearsals by `2.4-rehearse.sh` (spec 2.4), which runs the final chain; this file is 2.1's record.
- It is a psql script, not for pgAdmin (it uses `\timing` and `\gexec`), and was run by Claude against a throwaway
  clone. The pgAdmin script is `2.1-production.sql`.
- Runbook (spec 2.1, section 2, step 4), against a throwaway clone of a production backup:
    1. Clone: `CREATE DATABASE grimoire_21;`, then `pg_dump -Fc <restore> | pg_restore -d grimoire_21 --no-owner;`,
       then `VACUUM ANALYZE`.
    2. C-1: `dotnet ef migrations script 20250705185227_SpamFilterOverrides --context GrimoireMigrationsDbContext
     --project Grimoire.Migrations --startup-project Grimoire -o c1.sql` (one chain since spec 2.0; 2.1 itself ran the
       two old chains, Grimoire first). The design-time host needs `ConnectionStrings__Grimoire` set; strip the file's
       byte-order mark. Run it with `psql -v ON_ERROR_STOP=1 -e` and `\timing on`, sampling `pg_database_size` every
       0.5 s for the peak.
    3. C-2 and C-3: `psql -X -v ON_ERROR_STOP=1 -e -d grimoire_21 -f 2.1-copy.sql`, with the same size sampling.
    4. Drop the clone.
- C-2 is the bigint prototype (P-9). It runs in one transaction, as one EF migration would, so the disk peak is
  realistic: every rewritten table's old files are held until `COMMIT`. It covers both schemas, so it is an upper
  bound (2.2 creates Settings with bigint from the start).
- A foreign key can't join bigint to numeric, so the keys over id columns are dropped and rebuilt around the rewrite.
- One `ALTER TABLE` per table covers all of its id columns, so each table is rewritten once, largest first.
- The view and its unique index are recreated as `LeaderboardView` created them then.
- C-3 times the view. The refresh runs first as the worker ran it (the current shape, bigint ids), then a second time
  warm, the steady state. Then 2.3's shape is explained for its cost only: tie-break (defect 23), 0 XP excluded (Q12b),
  names from the database (TD-9).
- The last `EXPLAIN` is the reference for the hardware ratio after the rewrite (P-4a's query on bigint ids).

#### `2.1-production.sql` (`docs/langext-migration/measurements/2.1-production.sql`)

- Migration spec 2.1: production measurements. Read-only.
- How to run: open it in pgAdmin's Query Tool, connected to the database, and run the whole file (F5). The results
  are in the Messages tab, one line per row, each tagged with its measurement (P-0 to P-7, see
  `docs/langext-migration/specs/2.1-production-measurements.md`, section 6.1). Copy the whole Messages tab into
  `2.1-production-baseline.out`.
- Safety: everything runs in one `READ ONLY` transaction that ends in `ROLLBACK`, so any write is refused. Each
  measurement is limited to 5 minutes and waits at most 2 s for a lock. A measurement that times out or fails prints so
  and the rest still run. Any 17-to-20-digit number (a Discord id) is printed as `<id>`.
- Each measurement block was preceded by a comment repeating the title its `RAISE NOTICE` prints.

#### `2.4-preflight.sql` and `gen-2.4-preflight.py` (`docs/langext-migration/measurements/`)

- `2.4-preflight.sql` is generated by `gen-2.4-preflight.py` (spec 2.4, section 6.1):
  `python3 -I gen-2.4-preflight.py > 2.4-preflight.sql`. Edit the generator, then regenerate. The generator writes it
  in `2.1-production.sql`'s shape.
- Migration spec 2.4: the pre-flight check. Read-only. Run it before the rehearsal's backup, and again on deploy day
  before the bot is stopped (runbook, `docs/operations/first-deploy.md`, step 3).
- How to run: open it in pgAdmin's Query Tool, connected to production's database, and run the whole file (F5). The
  results are in the Messages tab, one line per row, each tagged with its check (F-0 to F-9, see
  `docs/langext-migration/specs/2.4-rebuild-and-rehearse.md`, section 6.1). Copy the whole Messages tab into
  `2.4-preflight-<date>.out`.
- Read the VERDICT lines first. "VERDICT STOP" ends the deploy (spec 2.4, section 4); "VERDICT DECIDE" needs the
  owner's decision before it; "VERDICT OK" is a pass.
- Safety: as for `2.1-production.sql` (one `READ ONLY` transaction ending in `ROLLBACK`, 5 minutes per check, 2 s lock
  wait, ids printed as `<id>`).
- F-4's verdict allows `Type` 4 because it is the join record `ModelRedesign` deletes before `GrimoireSchema`'s guard
  reads the rest.

#### `2.4-post-deploy-vacuum.sql` (`docs/langext-migration/measurements/2.4-post-deploy-vacuum.sql`)

- Migration spec 2.4, section 6.3: deploy-day maintenance, part 1 of 2. Run it once the bot has logged "Applied
  pending migrations" (runbook, `docs/operations/first-deploy.md`, step 8), then run `2.4-post-deploy.sql`.
- How to run: open it in pgAdmin's Query Tool and run it (F5). It must stay one statement: pgAdmin sends a whole file
  as one string, which PostgreSQL runs as one transaction, and `VACUUM` refuses to run inside a transaction block. It
  takes no lock that stops the bot reading or writing.
- Why: the migration rewrites most tables, which clears their bloat but leaves them without planner statistics, and
  production's statistics had been reset (2.1). `Messages` and `MessageHistory` aren't rewritten, so they get a
  `VACUUM` as well as statistics (2.1, "Statistics and bloat").

#### `2.4-post-deploy.sql` (`docs/langext-migration/measurements/2.4-post-deploy.sql`)

- Migration spec 2.4, section 6.3: deploy-day maintenance, part 2 of 2, after `2.4-post-deploy-vacuum.sql`.
- How to run: open it in pgAdmin's Query Tool, connected to production's database, and run the whole file (F5). The
  results are in the Messages tab, tagged M-1 to M-4. Copy the whole Messages tab into `2.4-post-deploy-<date>.out`.
  Read the VERDICT lines first: any STOP is a failed deploy (runbook step 10).
- `ANALYZE` gives every table fresh planner statistics and takes no lock that stops the bot. Then the checks run in
  one `READ ONLY` transaction that ends in `ROLLBACK`. Any 17-to-20-digit number is printed as `<id>`.
- Only if the pre-flight's F-8 found a table with autovacuum turned off, add before `ANALYZE`, for each such table:
  `ALTER TABLE "<table>" RESET (autovacuum_enabled);`.
- Keep it up to date: M-1 expects the chain's last migration. `2.4-rehearse.sh` checks this id against
  `Grimoire.Migrations` before every rehearsal, so a later migration can't make it stale unnoticed.
- M-2 prints the pre-flight's F-5 counts in their new shapes; compare them with the pre-flight's output by hand.
- M-3 shows the maintenance state of the large tables after `ANALYZE` and the `VACUUM`, and its verdict checks that
  every live table has statistics and the two message tables were vacuumed. M-4 checks autovacuum is on, as the
  pre-flight's F-8 does.

#### `2.4-equivalence.sql` (`docs/langext-migration/measurements/2.4-equivalence.sql`)

- Migration spec 2.4, section 6.2: the equivalence checks. Writes nothing lasting: one transaction, rolled back; only
  its temporary views and table are written.
- Not for production or pgAdmin: it prints ids, and `2.4-rehearse.sh` runs it against the rehearsal clones only:
  `psql -X -At -v side=base -d grimoire_24_base -f 2.4-equivalence.sql | sort > base.out` and the same with
  `side=new -d grimoire_24_new`.
- `base` is a clone migrated by the chain as 2.0 committed it (94d2809): the state before 2.2, 2.3 and 2.5. `new` is a
  clone migrated by the current chain, through the bot. Every line is `<label>|<fields>`.
- E-n lines are printed by both sides in the same shape, and the runner compares them per label: both sides must print
  the same set of lines. N-n lines are printed by the new side only; each ends in a count of violations, which must be
  0, except lines marked `info`, which are counts for the results document.
- E-1 (2.2): guild settings as (guild, key, value), durations in seconds. The base side parses a .NET `TimeSpan`
  (`[d.]hh:mm:ss[.fffffff]`) into whole seconds.
- E-2 (2.2): mutes and locks in force, who or what and until when; locks with their captured permissions.
- N-2 (2.2, OQ-2): every copied mute is `Active`, with its sin's moderator and time and the guild's mute role.
- E-4 (2.3): XP, as every member's total, the rows of each type, and the message history's discriminators.
- E-5 (2.3): every public table both sides have, as a row count and an order-independent hash of its rows. Every
  column is compared as text, so numeric(20,0) and bigint ids compare equal. Left out: the migrations history table,
  which differs by design; the columns 2.3 dropped (`MessageHistory.GuildId`, `Pardons.GuildId`; `Pardons.Reason` is
  E-6); `PardonReasonHistory`, which only `new` has (E-6); and `CustomCommands.CreatedAt` with
  `CustomCommandsRole.CreatedAt`, which keys on it: main has no creation time, so `ModelRedesign` stamps every command
  with `now()`, and the two clones ran it at different moments (2.0 found the same 507 rows). `NicknameHistory` is
  compared with `ServerDisplayNameHistory` (TD-9).
- E-6 (2.3): each pardon's moderator and date, and its reason when it had one (OQ-1: an empty reason gets no row).
- N-7 (2.3): the leaderboard has no member at 0 or below, one rank per place, and exactly the members with XP.
- N-8 (2.5): the collection documents against main's tables, which the clone still holds (P-7 drops them later).
- N-9 (2.0, 2.3): no numeric id in a live table, no key between a live table and a legacy one, the legacy tables
  still there, and the whole chain applied. The live public tables are `GrimoireSchema.BigintColumns`' 15 (with
  `NicknameHistory` under its new name) and the three 2.3 creates, as `GrimoireSchemaCopyTests` counts them; every
  other public table is legacy and untouched until P-7.

#### `2.4-rehearse.sh` (`docs/langext-migration/measurements/2.4-rehearse.sh`)

- Migration spec 2.4, section 2.3: the rehearsal on clones of a restored production backup. It writes, but only to
  databases named `grimoire_24_*`, which it creates from `SOURCE` and drops at the end (unless `KEEP=1`). It never
  writes to `SOURCE`. Never point it at production.
- Prerequisites: `SOURCE` is a database at main's schema, restored from the backup being rehearsed (spec 2.1.4); run
  `2.4-preflight.sql` against it first. The Postgres server runs in the Docker container `DB_CONTAINER` (the server log
  gives each statement's time) and is reachable on `PGHOST:PGPORT` as `PGUSER`, a superuser, with the password in
  `PGPASSFILE`, never on the command line. Docker, the .NET SDK and git are needed. Run it from anywhere inside the
  repository.
- Usage: `SOURCE=grimoire_24_restore DB_CONTAINER=grimoire-db PGPASSFILE=~/.pgpass
  docs/langext-migration/measurements/2.4-rehearse.sh`.
- Optional: `BACKUP_FILE` (a `pg_dump -Fc` file; the rollback step restores it and times it), `OUT` (where the raw
  outputs go; they hold ids, so never inside the repository), `KEEP=1` (keep the clones), `SKIP_FALLBACK=1`,
  `SKIP_INTERRUPT=1`.
- The last lines it prints are the summary for `measurements/2.4-results.md`: counts and times only, no ids.
- Under `pipefail`, never end a pipeline with a reader that stops early (`head`, `grep -q`): the writer's SIGPIPE
  fails it.
- `BASELINE_COMMIT` 94d2809 is the chain as 2.0 committed it (spec 2.4, section 2.3.1).
- `run_bot` starts the image against a clone with an invalid token: it migrates, then Discord refuses the token and the
  host stops, before any worker can change data (spec 2.4, section 4, "the bot's token"). Never give it a real token.
- Steps: 0 checks that `2.4-post-deploy.sql`'s M-1 expects the chain's last migration and stops if a later one was
  added without it. 1 is the baseline (section 2.3.1): the chain as 2.0 committed it, from a worktree, run with psql;
  only its data matters. 2 is the deploy path (section 2.3.2): the image, through `MigrationRunner`, with every
  statement's time in the log. 3 is the runbook's maintenance (section 2.3.3), each file sent whole, as pgAdmin sends
  it. 4 is equivalence (section 2.3.5); `compare <label> <file a> <file b>` prints how many lines are only in each.
  5 is the fallback (section 2.3.6): `dotnet ef database update` with `Command Timeout=1800`, as from the owner's
  machine. 6 is the interrupted run (section 2.3.7): kill the image during `GrimoireSchema`, start it again, and
  compare with the deploy path. 7 is the rollback (section 2.3.8): restore the backup into a fresh database and time
  it.
- The interrupted run kills the bot while the last migration's longest statement (the `XpHistory` rewrite) is
  running, so the cut is really inside a migration. There is no early-closing reader in that pipeline: under
  `pipefail` its SIGPIPE would fail the test for good.

### Build and project files

#### `Directory.Build.props`

- It turns on runtime async for every project (spec 4.1, Part A2): the compiler marks async methods for the runtime to
  suspend and resume instead of generating state machines. It is off by default in .NET 11, so it is set here for
  every project to match.

#### Test projects (`Grimoire.UnitTests/Grimoire.UnitTests.csproj`, `Grimoire.IntegrationTests/Grimoire.IntegrationTests.csproj`)

- Unit tests run with no Docker and no network. Testcontainers and Respawn are deliberately not referenced, so a
  database test placed in the unit project doesn't compile. Database and fake-Discord tests go in the integration
  project.
- Integration tests use Postgres through Testcontainers, Respawn between tests, and the fake-Discord harness. Pure
  logic tests go in the unit project. Stryker never runs the integration project.
- `FinShouldExtensions.cs` and `AlertTestHelpers.cs` are shared with the integration project as linked files rather
  than through a third project (spec 0.4, decision 2).

#### `Grimoire.Migrations/Grimoire.Migrations.csproj` and `Grimoire.Settings/Grimoire.Settings.csproj`

- `Grimoire.Migrations` holds migrations only (spec 2.0): one chain for the `public` and `Settings` schemas. Nothing in
  it is queried.
- `StronglyTypedIdConventions.cs` is linked into `Grimoire.Migrations` and `Grimoire.Settings` from `Grimoire.Data`
  because the id conventions are internal to each assembly, and `Grimoire.Settings` doesn't reference `Grimoire.Data`
  (it links `EntitySetConventions.cs` for the same reason).

#### `Dockerfile`

- The header comment pointed to Visual Studio's container customisation guide (https://aka.ms/customizecontainer);
  Visual Studio uses the Dockerfile for faster debug builds.

### Editor and analyzer settings

#### `.gitattributes`

- Every text file is stored and checked out with LF line endings, matching `.editorconfig`.

#### `qodana.yaml`

- Qodana's options are documented at https://www.jetbrains.com/help/qodana/qodana-yaml.html. `ide: QDNET` runs the
  analysis without a container (CI/CD); `profile.name` is the inspection profile.
- The template's unused options were: `include` (enable inspections by id), `exclude` (disable inspections by id and
  path), `bootstrap` (a shell command before analysis, such as `sh ./prepare-qodana.sh`) and `plugins` (IDE plugins by
  id, listed at https://plugins.jetbrains.com).

### Deployment and telemetry config

#### `deploy/otel-lgtm/tail-sampling.yaml`

- Tail sampling for Grimoire's traces (spec 1.6, OQ-2), for the OpenTelemetry Collector inside `grafana/otel-lgtm`.
- It is not a whole collector config. Merge it into the image's own config (see `docs/operations/telemetry.md`):
    1. Copy the image's config out: `docker cp otel-lgtm:/otel-lgtm/otelcol-config.yaml ./otelcol-config.yaml` (check
       the path for your image version: `docker exec otel-lgtm ls /otel-lgtm`).
    2. Add the two processors under `processors:`.
    3. In `service.pipelines.traces.processors`, put `memory_limiter` first and `tail_sampling` before `batch`.
    4. Mount the edited file back over the original, read-only, and restart the container.
- Policy: keep every trace, except a worker tick that succeeded and attempted no item, and (spec 3.7, OQ-6) a spam
  filter event that succeeded with no verdict or a clean one. The Mute and Lock workers tick every 5 s and the spam
  filter runs for every message, so those are most of the traces and say nothing. A tick that failed or did any work,
  a spam verdict, and every command, other event and guild log post are kept. Metrics aren't sampled: they're counted
  in the bot. Section 3.9's MessageCreated pipeline will make the second rule one span per message for every feature.
- Check the keys against the collector version in the image: `ottl_condition` and the `drop` policy need a recent
  contrib collector.
- `decision_wait` (30 s) is the longest a trace can take to finish arriving. A command finishes well inside it; a slow
  worker tick may be split, which only means its late spans are decided on their own.

## Part 6: Unit tests

### Unit tests: test case catalogue references

The test case ids (MOD-, SPAM-, DIAG-, ALRT-, LVL-, LOG-) and issue ids that were on the tests, by test.

#### Moderation: bans (`Grimoire.UnitTests/Features/Moderation/Ban/*.cs`)

- `BanAddedTests` covers KI-03 and spec 3.3 section 2.1. `AClientBan_IsRecordedFromTheAuditLog_AtTheHandlersTime`:
  MOD-27, MOD-28. `AnUnattributedBan_KeepsTheBansReason`: KI-08, M-10. `NoViewAuditLog_ReportsTheIssue_AndStillRecords`:
  MOD-29. `WithModerationOff_NothingHappens`: MOD-31.
- `BanRemovedTests` covers KI-09 and spec 3.3 section 2.2. `NoBanSin_LogsNothing_ButTakesTheClaim`: MOD-35.
- `LiveBanHandoffIOTests` covers spec 3.3 section 3.5 and MOD-12. It is a unit test because the handoff tables are in
  process. In `AStaleClaim_IsNotTaken`, an entry older than 2 minutes is one whose event was lost.
- `BanRequestTests` covers spec 3.3 section 3.1. `BanningYourself_IsRefused`: Q32, MOD-17. `ABlankReason_IsNone`: Q30,
  MOD-02. `TheReason_IsTrimmed`: defect 21. `KickingYourself_IsRefused`: Q32, MOD-50.
- `BanUserTests` covers spec 3.3 sections 2.1 and 4. `AUserNotInTheServer_IsBanned_WithoutARankCheckOrADm`: MOD-09.
  `ABot_IsRanked_ButNotDmed`: MOD-20. `AFailedBan_CancelsItsClaim_AndFailsWithTheError`: MOD-11, defect 8.
  `ABanTheEventHasntRecorded_SaysItWillAppearInTheModLog`: KI-03. `ARankRefusal_IsPrivate_AndRaisesNoGuildIssue`: Q3.
- `UnbanUserTests` covers spec 3.3 section 2.2. `SomeoneNotBanned_IsNotFound_AndTheClaimCancelled`: MOD-36, and the
  wording is KI-10's. `AFailedUnban_CancelsItsClaim_AndKeepsItsError`: MOD-11, defect 8.
- `KickMemberTests` covers spec 3.3 sections 2.3 and 4. `AnInsertFailure_AfterTheKick_Fails_WithoutARetry`: never
  retried per Q25.

#### Moderation: shared (`Grimoire.UnitTests/Features/Moderation/*.cs`)

- `ModerationDirectMessagesTests` covers spec 3.2 section 3.4. The log-line tests (from
  `Refused_LogsADebugLine_NamingTheActionAndGuild` on) pin the line each DM failure writes: it is what a moderator's
  report is traced back with.
- `ModerationEmbedsTests` covers MOD-3 and spec 3.3 section 3.6. `MissingParts_AreLeftOut`: OQ-3.
  `AMissingSin_ShowsWhatItIsGiven`: UX 3. `AReason_IsShownVerbatim`: MOD-68.
- `ModerationFixture` holds the values of the moderation actions ported in spec 3.3.
- `ModerationRankTests` covers MOD-2 and spec 3.3 section 3.3, and replaces the integration rank theories.
  `ATargetTheBotCantOutrank_IsRefused_WithTheBotsMessage`: MOD-18 to MOD-20, MOD-51, MOD-52.
  `TheOwner_MayActOnAnyoneBelowTheBot`: KI-01's exemption. `AModerator_MayActOnlyBelowThemselves`: MOD-21, MOD-53.
  `TheMuteRole_DoesNotCountTowardsTheTargetsRank`: KI-01. `MemberSnapshotRankTests`: spec 3.3 section 3.3.
- `DurationSuggestionsTests`: the suggestions were set by the owner on 2026-11-21.
- `SinIdArgumentConverterTests` comes from backlog A-53. `SinAdminTests.Pardon_WithAnInvalidId_IsRejected` pins 0 and -1
  through a slash command; the converter tests cover the text forms.

#### Moderation: diagnostics (`Grimoire.UnitTests/Features/Moderation/Diagnostics/*.cs`, `Features/Shared/Diagnostics/*.cs`)

- Rebuilt on `GuildLayout` by spec 3.8 (section 8.3 maps the old tests). `DiagnosticsTestData` is the layout builder:
  the bot is an Administrator unless a test says otherwise, so the bot checks stay out of the way of the leak cases.
- `ModerationDiagnosticsTests`: DIAG-20 to DIAG-39 and DIAG-42 to DIAG-45, KI-56 to KI-59; the bot checks are spec
  3.8, section 2.2, step 8; `Batched_checks_equal_one_pass` is OQ-9.
- `FixPlanTests`: section 3.2.2; `The_plan_and_the_remedies_agree` is the invariant over 400 seeded layouts (the unit
  project has no property-testing library).
- `ModerationDiagnosticsEmbedsTests` and `DiagnosticsEmbedsTests`: UX 1 to 10; `A_long_summary_is_cut` is DIAG-40;
  the View tests are KI-62 and DIAG-68.
- `EffectivePermissionsTests`: KI-57, and the member overwrite (section 3.3). `RemediesTests`: section 3.2.1.
- `DiagnosticsCommandsTests`: the pipelines against the fake runtime (section 8.1), the milestones and counted updates
  (OQ-9), Moderation off (OQ-12), the deleted-role handler (OQ-7).

#### Moderation: locks (`Grimoire.UnitTests/Features/Moderation/Lock/*.cs`)

- `LockDetailTests` holds what the first mutation run left untested (spec 3.5 section 11).
- `LockPermissionsTests` covers spec 3.5 section 3.2 and absorbs the round-trip cases of the old
  `PermissionsExtensions`. `Restoring_FromEveryStoredBit_IsTheSame` is for a lock copied from an older version, which
  stored every bit, not only the lock bits. `BitsChangedWhileLocked_AreKept`: MOD-153.
  `ADeletedOverwrite_GetsTheCapturedBitsBack`: MOD-186. `EachChannelType_LocksWithItsSet`: KI-56.
  `ToBits_IsTheFlagsAsALong`: MOD-14.
- `BotLacksTests`: spec 3.5 section 2.1, OQ-6. `ChannelShapeTests`: spec 3.5 section 2.1.1. `LockArgumentsTests`: spec
  3.5 section 2.1.2. `BotOverwriteTests`: spec 3.5 section 2.7; `ABot_IsNotSparedByBeingABot` KI-12.
  `GuildThreadLocksTests`: spec 3.5 section 3.6. `BotDeletionsTests`: Q15, spec 3.5 section 2.6.
- `LockChannelTests` covers spec 3.5 section 2.1. `AnAlreadyLockedChannel_SendsNoOverwrite`: MOD-151.
  `ABotThatCantDenyTheSet_IsRefused_BeforeAnythingIsRecorded`: OQ-6.
- `UnlockChannelTests` covers spec 3.5 section 2.3. `ARefusedRestore_LeavesTheRecord` is MOD-119's counterpart.
  `AGaveUpExpiry_IsRestored_WithoutARowChange`: OQ-7. `ABotWithoutManageRolesThere_IsRefusedBeforeTheRestore`: KI-102.
- `LockProcessorTests` covers spec 3.5 section 2.4. `AnEndedLock_IsRestored_Expired_AndAnnounced`: MOD-178.
  `ACategorysEnd_IsAnnouncedInTheModLogOnly`: M-9. `AnEndedLockOnADeletedChannel_IsClosedQuietly`: MOD-182.
  `ARefusedRestore_IsRetried`: MOD-184.
- `ThreadLockEnforcementTests` covers spec 3.5 section 2.5. `AWebhooksPost_IsDeleted`: KI-112.
  `WithModerationOff_NothingHappens`: KI-12.
- `LockFixture` is the guild of spec 3.5's tests.

#### Moderation: mutes (`Grimoire.UnitTests/Features/Moderation/Mute/*.cs`)

- `ModerationDurationTests`: Q31, MOD-5, spec 3.4 section 3.2. `TheText_NamesTheUnit`: UX 3. The duration lengths a
  moderator types were set by the owner on 2026-11-21.
- `NewMuteTests`: Q31. `ASystemOrder_IsAccepted`: spec 3.7, OQ-5. `OutboxScheduleTests`: TD-4's retry times, spec 3.4
  section 3.4. `MuteRolesTests` replaces `MuteRoleResolverTests`.
- `MuteRejoinedTests` covers spec 3.4 section 2.4. `AnActiveMute_GivesTheRoleBack`: MOD-128.
  `APendingMute_IsAppliedAndActivated`: TD-4. `AMutePastItsEnd_GivesNothing`: MOD-129, MOD-130.
  `ModerationOff_DoesntEvenLook`: MOD-133, MOD-10. `ADeletedRecordedRole_GivesTheConfiguredOne`: MOD-132.
- `MuteRestoreTests` covers spec 3.4 section 2.5. `MuteFixture` is the guild of spec 3.4's tests.
- `MuteRequestTests`: spec 3.4 section 3.1. `MuteMemberTests`: spec 3.4 sections 2.1 and 4.
  `AnAbsentUser_IsRecorded_NotRanked_NotDmed_AndWaits`: TD-4. `AMuteRoleAboveTheBot_RefusesWithItsRefusal`: MOD-107.
  `TheMuteRole_DoesntCountTowardsTheTargetsRank`: KI-01.
- `MuteMemberDetailTests` holds what Stryker found the first tests didn't pin (spec 3.4 section 11).
  `LengthAndNotified_ShareARow_AboveTheReason` follows the owner's layout of 2026-11-21.
- `MuteProcessorTests` covers spec 3.4 sections 2.3 and 4. `AnAbsentMembersMute_IsParked`,
  `AnOutage_FailsTheItem_WithoutUsingATry` and `AFourthRefusal_GivesUp`: TD-4. `ARoleTakenOffByHand_IsNotRevokedAgain`:
  MOD-126. `AnAbsentMember_IsExpiredAtOnce_WithTargetGone`: OQ-2.
  `ADeletedRole_IsExpiredAtOnce_AndReportedOnlyWhenOneIsConfigured`: MOD-136, MOD-137.
  `APendingMuteAtItsEnd_EndsWithoutADm`: UX 5. `ALostRace_WithANewerMute_ReappliesIt`: OQ-5.
- `MuteProcessorEdgeTests` holds the branches Stryker found untested in the first run (spec 3.4 section 11).
  `MuteProcessorTickTests`: spec 3.4 section 2.3.
- `MutesViewTests`: spec 3.4, UX 7, OQ-6.
- `UnmuteCaseTests` is spec 3.4 section 3.5's table, row by row. `NoMute_AMemberHoldingTheRole_TakesItOff`: MOD-115.
  `AMute_AMember_NoRoleLeft_IsExplained`: MOD-118.
- `UnmuteMemberTests` covers spec 3.4 section 2.2. `ARefusedRevoke_EndsNothing`: MOD-119.
  `TheRecordedRole_IsTheOneTakenOff`: MOD-116. `ADeletedRecordedRole_FallsBackToTheConfiguredOne`: MOD-117.
  `NoRoleLeft_ClearsTheMute_AndExplains`: MOD-118.

#### Moderation: sins (`Grimoire.UnitTests/Features/Moderation/Sins/*.cs`)

- `PublishSinTests` covers spec 3.6 section 2.5. `ADeletedPost_IsReposted_AndTheNewIdRemembered`: KI-36.
  `AnUnban_ShowsThePardonsDateAndReason`: Q8b, and UX 3 for a legacy pardon with no reason.
  `ADeletedBanLogChannel_SaysSo`: UX 7.
- `SinAdminTests` covers spec 3.6 sections 2.2 to 2.4. `ARePardon_SaysTheReasonWasUpdated_AndLogsTheChange`: UX 1.
  `ForgettingAPublishedSin_SaysThePostStays`: UX 5. `AMuteStillInForce_IsRefused_AndNothingIsDeleted`: OQ-4; a mute in
  force would otherwise be lifted later under a sin that no longer exists.
  `ThePardonsRootSpan_SaysWhetherItWasTheFirst`:
  spec 3.6 section 7.
- `SinEmbedsTests`: `APardonedSin_IsStruckThrough_WithWhoAndWhen_AndThePardonReason` UX 2;
  `NoReason_AndNoModerator_AreSaid`
  UX 3 and KI-31's System actor.
- `SinLogTests`: the "what is listed" group is OQ-3. `AModeratorsReply_IsPublic_AndAMembers_PrivateByDm` and
  `AMembersTextSinLog_IsDelivered_ByDm`: C11.
- `SinSqlTests` covers spec 3.2 section 6. `TheReads_AreReads_AndTheWrites_Writes`: Q25.

#### Moderation: spam filter (`Grimoire.UnitTests/Features/Moderation/SpamFilter/*.cs`)

- `CatchSpamTests` covers spec 3.7 sections 2.1 and 4. `Spam_IsMutedLoggedAndDeleted_InThatOrder`: SPAM-01, Q35.
  `TheLength_DoublesForEachActiveMute_ButNotForAPardonedOne`: OQ-2, DD-1. The "already muted" group is OQ-1.
  `WithModerationOff_TheSpamIsDeleted_AndTheLogSaysWhy`: KI-107, OQ-3. `AMissingMuteRole_IsAGuildIssue`: SPAM-29.
  `ABotThatCantGiveTheRole_IsAGuildIssue`: SPAM-27, SPAM-28. `ARefusedDelete_IsAGuildIssue_AndTheHandlerSucceeds`: UX 5.
  `TheDelete_IsExpectedAsSpam`: Q15. `ALogThatCantBeQueued_StillDeletes`: spec 3.7 section 2.1.
- `SetSpamFilterOverrideTests` covers spec 3.7 section 2.4, OQ-4, SPAM-40 to SPAM-52.
  `AnotherServersChannel_IsRefused`: SPAM-52. `AnUnchangedWrite_RepliesTheSame_WithNoLog`: SPAM-46, SPAM-47, DD-10.
- `ViewSpamFilterOverridesTests` covers spec 3.7 section 2.4, SPAM-60 to SPAM-64. `ManyOverrides_ArePaged`: SPAM-64.
- `SpamRulesTests` covers spec 3.7. In `OnlyGuildLevelManageChannels_OrAdministrator_Exempts`, the `ManageMessages`
  row is SPAM-13. In `TheBot_CanMute_OnlyBelowItsTopRole`, 50 is at the bot's top role and 60 is SPAM-28.
  `TheBot_WithoutManageRoles_CantMute`: SPAM-27.
- `SpamEscalationTests` covers spec 3.7, OQ-2, KI-63, DD-1. `OnlyActiveMutes_Count`: DD-1, KI-63.
- `SpamFilterOverridesTests` covers spec 3.7 section 3.4, SPAM-18 to SPAM-23. `ANeverOnTheCategory_StopsIt`: SPAM-20.
  `TheNearestOverride_Wins`: SPAM-21, SPAM-23. `ANeverOnTheParent_CoversItsThreads`: SPAM-19.
- `SpamScoreTests` covers spec 3.7 section 2.2. Its scoring cases moved from the harness: SPAM-07 to SPAM-11 and
  KI-53. `OrdinaryMessages_AreClean`: SPAM-07. `Attachments_CountOnce`: SPAM-08.
  `MessagesFullOfMentions_AreSpamOnTheThird`: SPAM-09. `SevenQuickEmptyMessages_AreSpamOnTheSeventh`: SPAM-10.
  `ALongMessageRepeated_IsSpamOnTheSecondCopy`: SPAM-11. `AVerdict_ResetsThePoints`: KI-53.
- `SpamTelemetryTests`: spec 3.7 section 7. `SpamEmbedsTests`: spec 3.7, UX 2 to 4.
- `LiveSpamTrackerIOTests` covers spec 3.7 sections 2.2 and 2.3, Q20, C6. `Points_AreKeptPerGuildAndMember`: SPAM-32.
  `ANewTracker_StartsFromNothing`: SPAM-33. `AConcurrentBurst_GetsOneVerdict`: KI-53.
- `FakeSpamTracker` came with spec 3.7.

#### Moderation: warn (`Grimoire.UnitTests/Features/Moderation/Warn/*.cs`)

- `WarnEmbedsTests`: spec 3.2 section 3.5; `TheReason_KeepsItsMarkup` MOD-68. `WarnFixture`: spec 3.2.
- `WarnRequestTests`: spec 3.2 section 3.3; `AnyoneButYourself_CanBeWarned` MOD-65, MOD-66.
- `WarnUserTests` covers spec 3.2 sections 2 and 4; `RunCommand` is spec 3.2 section 8.
  `AUserNotInTheServer_IsWarned_WithoutADm`: MOD-59. `ABot_IsWarned_WithNoLookup_AndNoDm`: M-1.
  `ClosedDms_StillWarn_AndSaySo`: MOD-58. `ADmDefect_StillWarns_WithAnErrorLog_AndAWarningAlert`: OQ-4.
  `ABlankReason_IsRefusedBeforeTheDefer`: M-7. `WithModerationOff_OnlyTheGatesRefusalIsShown`: MOD-67.

#### Other features (`Grimoire.UnitTests/Features/...`)

- `GuildIssueTests.Guilds_and_codes_are_throttled_independently`: ALRT-44.
- `ReclaimUserXpTests.AmountOption_ZeroAmount_Fails`: LVL-151.
  `ReclaimUserXpTests.AllOption_NonZeroAmount_StillSucceeds_AmountIsIgnored`:
  LVL-150.
- `RewardAddReplyTests`: spec 2.5, UX change 1.
- `PluralKitMessageTests`: spec 1.5 section 3.2, LOG-4, Q37. `PluralKitOptionsTests`: spec 1.5 section 3.8, KI-101.
- `SettingsHistoryCommandTests.AnUnknownChoice_OutsideAGuild_GetsBothMessages`: Q2a, spec 3.5b.
- `SettingsHistoryViewTests`: spec 3.1 section 3.8.
- `UserInfoTests` covers spec 3.6 section 2.6. `FailedRewards_LeaveOutOnlyTheLevelFields`: I-5.
  `TheSinCounts_AreActiveSinsOnly`: Q34.
- `ChannelOverrideRulesTests.Inherit_ParentNeverLog_ReturnsFalse` and `DeepHierarchy_Inherit_Inherit_AlwaysLog`: LOG-24.

### Unit tests: domain

#### `GrimoireSchemaMigrationTests` (`Grimoire.UnitTests/Database/GrimoireSchemaMigrationTests.cs`)

- Spec 2.3 section 6.2: `GrimoireSchema` converts main's id columns by hand. The test reads its expected list from the
  model, so an id column added to one of main's tables can't be left numeric.
- `_createdAfterMain`: these tables were created after main (by ModelRedesign or GrimoireSchema itself) with bigint ids.
- `NoColumnInEitherSchema_IsNumeric`: public ids are bigint since spec 2.3, Settings ids since spec 2.2 (P-9).
- `ByMainsName`: the migration converts before it renames (TD-9), so it names a table as main did.

#### `IdConverterTests` (`Grimoire.UnitTests/Database/IdConverterTests.cs`)

- P-9, spec 2.3. Converters are read from the model, so the test sees the converter EF uses, not a copy.
- `Converter` turns off service provider caching: EF caches a built model per context type for the whole process, and
  only a fresh model proves the convention, since mutation testing changes it under a running process.

#### `MigrationModelTests` (`Grimoire.UnitTests/Database/MigrationModelTests.cs`)

- Spec 2.0. The runtime contexts query the schemas until Phase 5. If the three models mapped different tables, a query
  would run against a schema the migrations never built.
- In the settings-model test, the allowed differences are the public schema's tables and its `fuzzystrmatch`
  extension, which lives on the database (an `AlterDatabaseOperation`).

#### Error and language-ext tests (`Grimoire.UnitTests/Domain/*.cs`)

- `ErrorTests` covers spec 1.1. In the wrapped-exception test, a timeout is the case that matters:
  `Error.New(exception)` alone would drop it.
- `ErrorTests.A_null_success_is_accepted`: language-ext v4 threw on a `null` success. Grimoire uses `Option` for absent
  values, so a stray `null` is a bug, but it fails in a known way.
- `FinTaskExtensionsTests` covers the temporary bridge of spec 1.1 and 3.4. `CS0618` is disabled because the bridge is
  obsolete on purpose; the tests pin its behaviour until it goes.
- `FinTaskExtensionsTests.Match_with_Task_handlers_awaits_the_handler`: without the `Task` overload, `await` would
  finish
  before the handler does.
- `LinkedEnvIOTests` covers spec 3.1 section 11. `DisposingWhileTheParentCancels_NeverThrows` is the race
  `EnvIO.New(token: …)` loses.
- `NewSinTests`: DD-4, spec 3.2 section 3.1. `PardonTests.AReasonRow_IsTruncatedToTheMicrosecond`: a reason's time is
  part of its key (spec 2.3 section 3.1).
- `SinStandingTests.PardonedAndOutOfTheWindow_IsPardoned`: DD-1, a pardon is someone's decision, a lapse only time.
- `SinTests`: the `[Obsolete]` `Sin.For…` bridge these tests used to cover went with its last caller, the spam filter
  (spec 3.7).

#### Custom command values (`Grimoire.UnitTests/Domain/CustomCommand*.cs`, `ModerationReasonTests.cs`)

- `CustomCommandContentTests.Create_ValidContent_NoEscapes_ValuePreservedAsIs`: content without escape sequences is
  stored exactly as given, not trimmed or otherwise changed.
- `CustomCommandContentTests.Create_BackslashT_IsKeptAsTyped`: C-5, only `\n` is unescaped. A backslash elsewhere is
  usually meant, as in `C:\temp`.
- `CustomCommandContentTests.Create_LengthCheckedAfterUnescaping`: 1999 `a`s and `\n` are 2001 characters raw but 2000
  after unescaping, so they pass.
- `CustomCommandNameTests.Create_LeadingAndTrailingSpacesAroundSpacedName_IsInvalidAfterTrim`: `"  a b  "` trims to
  `"a b"`, which still has an internal space.

### Unit tests: features

#### Alerts (`Grimoire.UnitTests/Features/Alerts/*.cs`)

- `AlertMessageFormatterTests` comes from backlog A-53. The header (type, discriminator, guild, repeat count) and a body
  without an exception are pinned end to end in the integration `AlertTests`.
- `AlertMessageFormatterTests.A_cut_post_with_an_exception_still_closes_its_code_block`: ALRT-11. Today the cut takes
  the closing code fence with it, and Discord shows the rest of the post as unterminated code; the test is skipped
  under KI-93.
- `WarningReportFormatterTests.Report_with_long_types_stays_within_the_limit_and_says_how_many_were_left_out`: I-12.
  DSharpPlus throws above 4,096 characters, and the report then failed every minute.

#### Custom commands (`Grimoire.UnitTests/Features/CustomCommands/*.cs`)

- `CommandNameArgumentConverterTests` comes from backlog A-53. The name rules themselves are tested in
  `CustomCommandNameTests`.
- `GetCustomCommandTests.IsUserAuthorized_FollowsTheRolePolicy` has every row of the table in
  `spec-custom-command-role-policy.md`.
- `GetCustomCommandTests.TruncateForDiscord_SurrogatePairAtCutPoint_RollsBackToAvoidSplit` puts a surrogate-pair emoji
  (2 UTF-16 code units) so its high surrogate lands exactly at the cut index (`maxLength - ellipsis.Length`). With
  `maxLength` 100 and the one-unit `…`, the cut is at index 99: 98 `a`s, then the emoji at 98 and 99. The cut rolls back
  past the orphaned high surrogate.

#### Gateway (`Grimoire.UnitTests/Features/Gateway/GatewayHealthTests.cs`)

- The gap cases count from a first frame at `_t` (`Connected()`), since the first frame never ends a gap.

#### Embeds and logging (`Grimoire.UnitTests/Extensions/*.cs`, `Features/Logging/*.cs`)

- `DiscordEmbedBuilderExtensionsTests.ALongRunOfSpaces_DoesNotMakeAnEmptyField`: I-17. A run of more than 1024 spaces
  used to become an empty field once trimmed, and `AddField` throws on that, losing the log.
- `MessageLogEmbedExtensionsTests` comes from backlog A-53. The integration `PluralKitTests` pin a proxied message end
  to
  end. A proxy always having its system and member is LOG-3, Q37.

#### Leveling (`Grimoire.UnitTests/Features/Leveling/**`)

- Spec 3.14, section 8: `EarnXpTests`, `CooldownTests`, `RewardPlanTests`, `GrantRewardsTests`, `CompactXpTests`
  (with `CompactionCheckTests`) and `AddRewardRequestTests` (with `RemoveAndViewRewardsTests`) run against `TestEnv`.
  `LevelingFixture` holds the guild, the roles and the bot they share.
- `TestEnv` uses the live `LiveXpCooldownIO`: it is a pure `Atom` with nothing to fake.
- The tag tests (`ThePost_NamesTheMember_AndTheSpan_CountsOnlyTheGrants`, `ACommittedBatch_TagsTheCheckMatched` and
  the rest) run the effect inside a probe span: a tag outside a span goes nowhere.
- `CompactionCheckTests.AZeroTotalOnOneSideOnly_Mismatches`: a member present on one side only is a mismatch even when
  their total is 0, since a fold must never add or drop a member.

#### Locks and mutes, details (`Grimoire.UnitTests/Features/Moderation/...`)

- `LockDetailTests.AnOldEntry_IsPrunedByTheNextExpect` keeps the bot-deletions map from growing with failed deletes.

### Unit tests: functional runtime

#### Fakes (`Grimoire.UnitTests/Functional/Fakes/*.cs`)

- `Fakes.cs` holds recording fakes for every capability. Tests build the production runtime records (`GrimoireRuntime`,
  `CommandRuntime`) from them, so the code under test is the code production runs.
- `CallFixture`: spec 3.5b. `FakeBanHandoff`: spec 3.3 section 3.5. `FakeThreadLocks`: spec 3.5.
- `FakeDatabase`: spec 1.3 section 3.11. A statement with no answer fails with its name so that no pipeline runs against
  an accidental empty result.
- `FakeDiscord`: spec 1.4 section 3.12. Because a lookup of something it doesn't hold is `NotFound`, "deleted while the
  handler ran" needs no setup.
- `FakePluralKitIO`: spec 1.5 section 3.11.
- `FakeSettings`: spec 3.1 section 8. Feature tests seed settings as records, not SQL rows. What the cache does is
  `LiveSettingsIO`'s, tested in `LiveSettingsIOTests`.

#### Boundaries and gates (`Grimoire.UnitTests/Functional/*.cs`)

- `CommandBoundaryTests` and `EventBoundaryTests` have one test per row of spec 1.2 section 4's command and event
  tables.
- `CommandBoundaryGateTests`: spec 3.1 section 2.4. `ModuleGateRulesTests`: spec 3.1 section 3.9.
- `ModuleGateRulesTests.Has` uses `IsDefined`, not `GetCustomAttribute`: DSharpPlus's `RequirePermissions` derives from
  `RequireGuild`, so `/Warn` carries two `RequireGuild` attributes, which `GetCustomAttribute` refuses as ambiguous.
- `EffectGuardTests`: `Effect.When` and `Effect.Unless` are what a query step uses instead of a conditional.
- `ModeratorCallTests`: spec 3.5b; `TheTime_IsRoundedDownToTheMicrosecond` is spec 3.5b section 2.
- `WorkerTests`: in the backoff pruning test, "edge" is due exactly `MaxDelay` ago, the oldest entry that is kept, and
  "recent" is due 30 seconds ago. In the tick-trace test, the item's alert is raised inside the tick's trace, so it
  carries the trace id.

#### Data (`Grimoire.UnitTests/Functional/Data/*.cs`)

- `DapperTypeHandlerTests`: the settings values (`XpGainAmount` and the rest) live in Grimoire.Settings and go away with
  TD-6 (spec 2.2).
- `DatabaseErrorsTests` SQLSTATE names. Outages: `08006` connection_failure, `08001`
  sqlclient_unable_to_establish_sqlconnection, `53300` too_many_connections, `57P01` admin_shutdown, `57P02`
  crash_shutdown, `57P03` cannot_connect_now, `57014` query_canceled (not by our token: a statement timeout). Not
  retried: `40001` serialization_failure, `40P01` deadlock_detected. Defects: `23505` unique_violation, `23503`
  foreign_key_violation, `23502` not_null_violation, `23514` check_violation, `42703` undefined_column, `42601`
  syntax_error, `22001` string_data_right_truncation, `22P02` invalid_text_representation.
- `DatabaseExceptionTests`: spec 1.3 section 3.6.1.
- `DbEffectTests`: the `WriteReturning` tests are spec 3.2 section 3.7. The retry delays are jittered so retries from
  many runs don't arrive together; exact powers of two would mean no jitter.

#### Discord (`Grimoire.UnitTests/Functional/Discord/*.cs`)

- `BotRefusalTests`: spec 1.4 section 3.7. `DiscordEffectTests`: spec 1.4 section 3.6. `DiscordErrorsTests`: one test
  per row of spec 1.4 section 3.5's error table.
- `DiscordErrorsTests`: the `DiscordFailure.Read` tests use DSharpPlus's real exceptions. Their constructors are
  internal, so they are built by reflection: if a DSharpPlus upgrade changes them, these tests fail first.
- `FindMemberTests`: spec 3.3; `AnOutage_StillFails` TD-12.
- `GuildLogMessageTests`: spec 1.4 section 3.8, Q26, defect 27. `GuildLogPostTests`: spec 1.4 section 3.9, Q26b, LOG-2.

#### PluralKit (`Grimoire.UnitTests/Functional/PluralKit/*.cs`)

- `PluralKitEffectTests`: spec 1.5 sections 2 and 3.6; the fallback tests cover `DeletedMessageLookup`.
- `PluralKitErrorsTests`: spec 1.5 section 3.4, row by row.

#### Settings (`Grimoire.UnitTests/Functional/Settings/*.cs`)

- `LiveSettingsIOTests`: spec 3.1 section 8. `AWriteThatChangesNothing_StoresNothing_AndCachesWhatItRead` is KI-103's
  rule: an unchanged write still refreshes the cache entry, so a direct SQL edit is picked up.
- `SettingsEffectsTests`: spec 3.1 section 3.2; `AnUpdate_WithACall_IsAVersionByTheCallsModerator` spec 3.5b.

#### Telemetry (`Grimoire.UnitTests/Functional/Telemetry/*.cs`)

- `LiveTelemetryIOTests`: spec 1.6 section 3.4. Each test names its own source and meter so tests running in parallel
  never see each other's spans. The nesting tests guard the design's main risk: that `Activity.Current` flows from a
  span
  into everything its body awaits.
- `LiveTelemetryIOTests`: the listener's `Sample` is the production rule, dropping a parentless span unless it is one of
  Grimoire's roots. `ACallsDuration_IsRecorded_EvenWhenItsSpanIsNotSampled` runs with no parent, so the sampler drops
  the span, as for a bridge's call.
- `LiveTelemetryIOTests.NewEnv` satisfies xUnit1051 through `LinkedEnvIO`, never `EnvIO.New(token:)` (spec 3.1).
- `SpanResultTests`: spec 1.6 sections 3.2 and 3.3. `NoValueQuotes`: defect 9.
- `RedactingProcessorTests`: the test host's fake REST handler replaces the socket handler that makes HttpClient spans,
  so this is where the redaction of a real one is checked.
- `TelemetrySpanTests`: spec 1.6 section 3.7.

### Unit tests: settings layer

#### Settings documents (`Grimoire.UnitTests/SettingsLayer/Domain/*.cs`)

- `CollectionChangeTests`: spec 2.5 section 8. They were the database tests of the newest-row rule, which the documents
  no longer need. In the XP exclusion test, the same number as another kind is a different target. In
  `AnOverride_OnTheChannelOrAnyParent_Decides`, 1 is on the category (two levels up), 2 on the parent channel, 3 on the
  thread itself.
- `CollectionDocumentTests`: spec 2.5 section 8. `TheJson_HasTheShapeTheCopyWrites` pins the shapes the legacy copy
  writes (spec 2.5 section 6.3). `TheSameContent_InAnotherOrder_IsEqualAndWritesTheSameJson`: the "unchanged" check and
  the copy's equivalence rely on it (spec 2.5 section 3.7).
- `DocumentWriteTests`: spec 3.1 section 3.3. `AnEqualButDifferentInstance_IsStillKept` is spec 2.2's bug: on a generic
  `T`, `==` compares references, so every write counted as a change.
- `DomainInvariantTests`: `NewChannelLock` and `NewThreadLock` lost their "end before start" rule with Q31 (spec 3.5):
  `LockOrder` computes the end from a `ModerationDuration`, so it can't come first. `NewMute`'s cases moved to
  `NewMuteTests` (spec 3.4). `ARewardAtLevelOne_IsValid`: Q41b, spec 2.5 OQ-3; every member is at least level 1.
- `ItemStateTests`: TD-1, spec 2.2 section 6.1. `Stored_TruncatesToTheMicrosecond`: a lock's set time is part of its
  key.
- `ModuleDocumentTests`: spec 3.1 sections 3.2 and 8. `EveryKind_RoundTripsThroughJson_PopulatedAndEmpty`: write-through
  (OQ-1) is right only if what is cached equals what a re-read would return.
- `SettingsDocumentTests`: spec 2.2 section 8. `ASnowflake_IsAStringAndExact`: OQ-3, a JavaScript reader rounds numbers
  above 2^53. `ADocumentThatDoesNotParse_Throws`: reading a corrupt document as defaults would quietly turn a guild's
  modules and logs off. `ASnowflakeWrittenAsANumber_StillReads`: written by hand or by an older tool.
  `LevelingConfig_Resolve_KeepsAStoredValueOutsideTodaysLimits`: S-1. `EachLogType_HasItsOwnField`: setting every log of
  a document to a distinct channel must keep them all distinct.
- `ValueObjectTests`: the `FromDatabase` group is S-1. `FromDatabase_KeepsALegacyValueOutsideTodaysLimits`: main allowed
  any positive value, and rejecting one stopped all leveling in that guild.
  `XpTimeoutPeriod_FromDatabase_ReadsADayOrMore`:
  whole seconds per spec 2.2.
- `WriteTests`: spec 1.1 and 3.3.

#### Settings bridge rules (`Grimoire.UnitTests/SettingsLayer/Services/*.cs`)

- `ChannelOverrideRulesTests`, `DiagnosticsIgnoresRulesTests`, `LevelingSettingsRulesTests`, `LogChannelRulesTests`,
  `ModuleStateRulesTests`, `SpamFilterOverrideRulesTests` and `XpIgnoresRulesTests` moved from the integration project
  in spec 3.1 (plan rule 3): they pin rules, not storage.
- `LevelingSettingsRulesTests.LevelAt_IsExact_ForSmallBaseAndModifier`: X-9. A shortcut used to start past the
  answer for small Base and Modifier, by 24 levels at Base 1 and Modifier 1.
- `LevelingSettingsRulesTests.LevelAt_ForAnAbsurdAmount_ReturnsAtOnce`: a huge award once froze the old Python
  bot
  on every level check.
- `SettingsModuleBridgeTests`: spec 3.1 section 2.5; `SettingsModule` is the bridge for unported callers.
  `ADefect_BecomesUnavailable_WithTheBridgesMessage`: the old reply helpers show an error's message, and a defect's
  message is an exception's.
- `FinShouldExtensions` (`Grimoire.UnitTests/FinShouldExtensions.cs`): spec 1.1; `ShouldBeUnchanged` carries no wording
  per DD-10.

### Unit tests: utilities

#### `DiscordRegexTests` (`Grimoire.UnitTests/Utilities/DiscordRegexTests.cs`)

- Comes from backlog A-53. The integration tests only send the plain `<@id>` mention form.
- `Non_ascii_digits_are_not_an_id`: ECMAScript mode keeps `\d` from matching other scripts' digits, which `ulong.Parse`
  would reject.
- `A_nickname_mention_gives_its_id` covers KI-114. `FakeUser.MemberMention` renders a member in the `<@!id>` form. When
  the regex only knew `<@id>`, `!hug <@!id>` left `%Mention` empty and kept the raw mention in `%Message`
  (`TextCustomCommandProcessor.ResolveSnowflake`, since replaced by `TextTrigger.Arguments`).

#### `DiscordRetryPolicyTests` (`Grimoire.UnitTests/Utilities/DiscordRetryPolicyTests.cs`)

- Comes from backlog A-53. The policy's clock can't be replaced, so a retry is shown by cancelling during its first wait
  instead of sitting through it.

## Part 7: Integration tests: moderation and database

Test case ids (MOD-, XC-, M-, UX) refer to the test catalogue in `docs/testing/` (for example
`docs/testing/02-moderation-actions.md`).

### Moderation: locks

#### `LockCommandTests` (`Grimoire.IntegrationTests/Moderation/LockCommandTests.cs`)

- The class covers `/Lock` and `/Unlock` through the real host for spec 3.5; its smoke tests are the C7 smoke tests.
- Case map: the channel smoke test is MOD-144; unlock restoring the lock bits exactly is MOD-148, MOD-149 and
  MOD-153; locking again keeping the pre-lock state is MOD-151 and MOD-152; categories and forums are MOD-154 and
  MOD-155; the voice set is MOD-156; the thread-lock Manage Messages refusal is M-8; checking the target channel is
  M-4; a channel the bot can't see is MOD-173 and MOD-174; a permission removed after the checks is MOD-173; the
  registration is MOD-157, MOD-158 and MOD-169; owner and Administrator is MOD-171; the Manage Channels gate is
  MOD-172; the Manage Roles gate is MOD-177 and KI-102; the thread smoke test is MOD-159, MOD-163 and MOD-164.
- The lock's set time is the invocation's (its snowflake's), so the end is exactly two minutes after it (Q31).
- A category's overwrite reaches the voice channels synced to it, which is why a category lock also denies the voice
  set.
- A thread lock deletes what's posted, so the bot needs Manage Messages in the thread (M-8).
- Discord checks the moderator's permissions only in the channel where the command is run, so the core checks the
  target channel too (M-4).
- A channel the bot can't see is refused before anything is recorded or sent (OQ-6).
- The bot can only deny what it holds, so a voice lock without Connect is refused (OQ-6). Only a person can fix it:
  Connect in the server, or Manage Permissions in the channel (spec 3.8b, section 0).
- A refused overwrite after the checks leaves the lock Pending for the processor to retry (spec 3.5, section 2.1).
- The lock length used to be checked by Discord (MOD-169); it is now checked by validation.
- Locks edit overwrites, which need Manage Roles, so both commands are stopped by that gate (KI-102).
- The text forms are spec 3.5's section 2.1.1: the target only as the first word, and only by its shape. The text
  command layout comes from C11 and KI-117, with the target first as the owner decided on 2026-11-21.
- A text command's reply is public (C11).

#### `ThreadLockTests` (`Grimoire.IntegrationTests/Moderation/ThreadLockTests.cs`)

- Covers cases MOD-159 to MOD-168 in `docs/testing/02-moderation-actions.md`. Public, private and forum threads are
  MOD-159, MOD-165 and MOD-166; a member's reaction being removed is MOD-160; members with ManageMessages are MOD-161;
  the bot's own messages are MOD-162; unlock and relock are MOD-163, MOD-167 and XC-99; moderation disabled is
  MOD-168 and XC-81.
- Threads inherit their parent channel's permissions, so a thread lock can't use permission overwrites; the bot
  deletes new posts instead.
- The `/Lock` and `/Unlock` replies were backlog item A-10, and lifting at expiry A-11.
- The bot announces its delete to the delete log first (Q15, spec 3.5, section 2.6).
- The reaction test posts a message the fake knows: the live reaction removal looks the message up first, as
  DSharpPlus removes a reaction only through the message (spec 3.5, section 11). The message is a moderator's, since
  a moderator's post stays in a locked thread.
- The unlock and relock go through the in-memory thread-lock index every writer updates (spec 3.5, section 3.6).
- Absence of a delete is checked over a window because the event handlers run in the background.

#### `LockExpiryTests` (`Grimoire.IntegrationTests/Moderation/LockExpiryTests.cs`)

- Lock expiry is spec 3.5, section 2.4, cases MOD-178 to MOD-189 in `docs/testing/02-moderation-actions.md`. Seeding
  an expired lock stands in for MOD-187 (the bot starting after a lock's end).
- The smoke test is the C7 smoke test, MOD-178 and MOD-189, and also covers XC-114 (a lock made before a restart).
- The thread announcement is MOD-179; a deleted channel or thread is MOD-182 and MOD-183; the refused restore is
  MOD-184; a guild the bot isn't in is MOD-188.
- The retry is recorded on the row, so a second tick before the next try sends nothing (TD-4).
- Under spec 2.2 an expired lock is a row in state Expired; it used to be an unlock event.

### Moderation: mutes

#### `MuteTests` (`Grimoire.IntegrationTests/Moderation/MuteTests.cs`)

- The class covers `/Mute` and `/Unmute` against the real host for spec 3.4, section 8; its smoke tests are the C7
  smoke tests.
- Case map: the `/Mute` smoke test is MOD-90; muting again is MOD-96; the reason limit is MOD-97; the Manage
  Messages gate is MOD-100 to MOD-102; the bot's Manage Roles check is MOD-105 and MOD-121; a mute role at or above
  the bot's is MOD-107; the `/Unmute` smoke test is MOD-112; a refused revoke is MOD-119; `/Unmute` without Manage
  Messages is MOD-120.
- The DM goes out before the reply (Q3b).
- Muting a user who isn't in the server, so the mute applies when they return, is TD-4 and OQ-4.
- The text form `!mute @user 5 minutes reason` comes from C11, KI-117 and the owner's decision of 2026-11-21. The
  slash duration box's suggestions and the length being one option before the reason are also the owner's decisions
  of 2026-11-21.
- The mute's set time is truncated to the microsecond, so its end can be a fraction before `before + 2 min`; the test
  allows a millisecond of slack.
- The permission test grants the role through the gateway, so DSharpPlus's cached member, which the rank check reads,
  sees it.
- The live GrantRole 403 case is spec 3.4, section 8.

#### `MuteAdminTests` (`Grimoire.IntegrationTests/Moderation/MuteAdminTests.cs`)

- Covers `/Mutes`, cases MOD-69 to MOD-89 in `docs/testing/02-moderation-actions.md`. The diagnostics follow-up's
  contents were backlog item A-20, and MOD-89 (two guilds) A-35.
- Case map: View with nothing configured is MOD-69; the Manage Guild gate is MOD-70, MOD-71 and MOD-76; moderation
  disabled is MOD-72; View showing the configured role is MOD-74; a deleted role showing as None is MOD-78; an active
  mute being listed is in the KI-14 area; a mute past its end is MOD-141; someone who left is MOD-142; paging is
  MOD-143; Set is MOD-73; a role the bot can't give is MOD-75; the bot's Manage Roles is MOD-77 and MOD-88; Create is
  MOD-79 and MOD-80; a channel the bot can't see is MOD-81; a second Create is MOD-83. Refresh's cases (MOD-82, 84 to
    87) moved to `DiagnosticsFixTests` and the unit tests with spec 3.8b.
- A long mute list used to be cut off with "too many to list"; it is now paged (MOD-143).
- A mute role the bot can't give to anyone is refused because it would break every later mute (MOD-75).

#### `MuteExpiryTests` (`Grimoire.IntegrationTests/Moderation/MuteExpiryTests.cs`)

- Covers the mute processor, the rejoin handler and the startup check for spec 3.4, section 8; the smoke tests are C7
  smoke tests.
- The expiry smoke test is MOD-124; its seeded mute stands in for one made before a restart (XC-112).
- The retry counted on the row is MOD-134 and TD-4.
- A mute in a guild the bot isn't in is MOD-139 and MOD-6 step 2.
- The timed-out revoke is I-1; it is retried because revoking a role is idempotent (Q25).
- The rejoin smoke test is MOD-128: leaving and rejoining doesn't escape a mute (owner, 2026-11-21).
- The startup check is spec 3.4, section 2.5. Its test uses a role the fake guild always has (`KickerRoleId`), so
  the role exists the moment the restarted bot downloads the guild.

### Moderation: bans, kicks and warnings

#### `BanTests` (`Grimoire.IntegrationTests/Moderation/BanTests.cs`)

- Covers cases MOD-01 to MOD-42 in `docs/testing/02-moderation-actions.md`. Since spec 3.3 the class keeps the C7
  smoke tests, the registration, the DSharpPlus checks and the live Discord operations; the rules moved to unit
  tests. MOD-25 (two guilds) was backlog item A-35.
- Case map: the `/Ban` smoke test is MOD-01 and MOD-32; the reason length is MOD-08; someone already banned is MOD-10;
  the Manage Messages gate is MOD-12 and MOD-13; Manage Messages, the owner and Administrator are MOD-14 to MOD-16;
  the live rank snapshot is MOD-18; the bot lacking Ban Members is MOD-22 and MOD-39; the client ban smoke test is
  MOD-27; no audit log entry is M-10 and KI-08; no View Audit Log is MOD-29; a quick second ban is MOD-30; the
  `/Unban` smoke test is MOD-33; the client unban smoke test is MOD-34 and MOD-42; the unban 404 is MOD-36; `/Unban`
  needing Manage Messages is MOD-37 and MOD-38.
- `/Ban`'s message-deletion options were removed by the owner on 2026-11-20 (spec 3.3).
- The text ban is C11 and KI-117. Before spec 3.3, DSharpPlus gave the reason one word and then failed to parse the
  next word as `delete_messages`, so nobody was banned.
- The reply for someone already banned says the sin isn't recorded yet (UX 3).
- Refusals are private (Q3). The unban 404 uses KI-10's wording.

#### `KickTests` (`Grimoire.IntegrationTests/Moderation/KickTests.cs`)

- Covers cases MOD-43 to MOD-56 in `docs/testing/02-moderation-actions.md`. Since spec 3.3 the class keeps the C7 smoke
  test, the registration and the DSharpPlus checks; the rules are unit tests.
- Case map: the smoke test is MOD-43; the reason length is MOD-45; the Kick Members gate is MOD-46 and MOD-47; Kick
  Members being enough is MOD-48 and MOD-49; the live rank snapshot is MOD-51; the bot lacking Kick Members is MOD-54.
- Kick takes a `DiscordMember` that DSharpPlus resolves from the interaction, so KI-19 doesn't apply.
- MOD-56 (rejoining after a kick) is Discord's behaviour and isn't tested.
- The refusal is private (Q3). The text kick is C11 and KI-117.

#### `WarnTests` (`Grimoire.IntegrationTests/Moderation/WarnTests.cs`)

- Covers `/Warn` for spec 3.2, section 8; the smoke test is C7's.
- Case map: end to end is MOD-57; the reason's length and presence are MOD-61 and MOD-62; the owner and administrator
  are MOD-65; the other pairs are MOD-66.
- The DM goes out before the reply (Q3b).
- A moderator warning an admin or a bot is a unit theory, since only warning yourself is refused.
- The text warn is C11 and UX 3: a public reply, and the reason is the whole rest of the message.

### Moderation: spam filter

#### `SpamEventsTests` (`Grimoire.IntegrationTests/Moderation/SpamEventsTests.cs`)

- Covers cases SPAM-03 to SPAM-34 in `docs/testing/04-spamfilter-diagnostics.md` section A, and XC-83. SPAM-14 needs
  channel-resolved permissions (H-13), and SPAM-31 is PluralKit's, so neither is here.
- Case map: escalation is SPAM-03 and SPAM-04; a manual mute counting is SPAM-05 (KI-63, spec 3.7 OQ-2); a pardoned
  spam mute not counting is SPAM-06 (DD-1, KI-63, spec 3.7); the leaky channel is SPAM-34 (spec 3.7 OQ-1); mentions
  are SPAM-09; one-word messages are SPAM-10; a 40-line message is SPAM-11; who is exempt is SPAM-13 and SPAM-30; a
  voice channel's text chat is SPAM-24; the override walk is SPAM-20 to SPAM-23; closed DMs are SPAM-26 (KI-16; spec
  3.7, UX 6); the refused mute is SPAM-27 to SPAM-29 (KI-55); points per guild are SPAM-32; points forgotten on
  restart are SPAM-33; AntiSpam on with Moderation off is XC-83 and KI-107 (spec 3.7, OQ-3).
- A pardoned spam mute used to count toward the escalation; since spec 3.7 it doesn't (DD-1, KI-63).
- A muted member posting in a leaky channel gets no second mute because a second mute would have ended the first (spec
  3.7 OQ-1).
- Members with Manage Messages and members ranked above the bot are muted like anyone, because Discord only checks
  that the mute role is below the bot.
- The DM outcome goes in the mod log embed's Notified field, as for `/Mute` (spec 3.7, UX 6).

#### `SpamFilterTests` (`Grimoire.IntegrationTests/Moderation/SpamFilterTests.cs`)

- Case map: the spammer smoke test is SPAM-01 and SPAM-02; one burst being one mute is KI-53; the failed delete is
  M-6 and SPAM-25; attachments are SPAM-08; AntiSpam off is GEN-90, SPAM-15 and XC-84; ordinary messages are SPAM-07;
  Manage Channels and the owner are SPAM-12; a Never override is SPAM-18 (channel), SPAM-19 (parent) and XC-96;
  nothing to mute with is SPAM-16 (moderation off) and SPAM-17 (no mute role), KI-107 and spec 3.7 OQ-3; system
  messages are Q14b (defect 15); the delete handoff is Q15 (spec 3.5); Always and Never are SPAM-40, SPAM-41 and
  SPAM-60; Inherit is SPAM-42; a thread override is M-10 and SPAM-44; the Manage Channels gate is SPAM-48 (override),
  SPAM-65 (view) and XC-63.
- Before spec 3.7 the filter's System actor couldn't be saved (KI-31), so the "is muted" tests were skipped, and the
  "not filtered" tests asserted no errors because a flagged message logged one. The no-error assertion stays; its
  Shouldly message still mentions KI-31.
- Deleting the spam is the step most likely to fail (no Manage Messages, or PluralKit got there first), so a failed
  delete must not cost the member their DM or the mods their log (M-6).
- Attachments cost the same however many there are because Discord shows several images as one gallery. Two quick
  messages of ten images each used to add up to spam.

#### `SpamFilterOverrideTests` (`Grimoire.IntegrationTests/Moderation/SpamFilterOverrideTests.cs`)

- Covers the cases of area 04, sections B and C, that `SpamFilterTests` leaves out, and XC-89.
- Case map: no channel given is SPAM-43; a category is SPAM-45 (its channels following it is SPAM-20); an unchanged
  value is SPAM-46; Inherit with no override is SPAM-47; Manage Channels is SPAM-49; AntiSpam off is SPAM-50 and
  XC-89; the mod log is SPAM-40 and KI-60; a channel the bot can't see is SPAM-53; View with no overrides is SPAM-61;
  Inherit leaving View is SPAM-62; a deleted channel is SPAM-63; View with AntiSpam off is SPAM-66; another guild is
  SPAM-54.
- Override used to have no module check, so with AntiSpam off the override was saved, and View with no overrides
  showed an empty embed instead of "None". Both now behave like the other module commands and views.
- KI-60 put the module check on the whole `/SpamFilter` group, and made Override post to the mod log.
- The rows helper reads the overrides document, where each version records who wrote it (spec 2.5).

### Moderation: sins

#### `SinAdminTests` (`Grimoire.IntegrationTests/Moderation/SinAdminTests.cs`)

- Covers `/Pardon`, `/Forget` and `/Reason`, cases SIN-20 to SIN-43 in `docs/testing/03-sins.md`. SIN-23's other
  guild is stood in for by a sin with another guild id.
- Case map: the pardon smoke test is SIN-20; the required reason is SIN-21; an unknown or other guild's id is SIN-22
  and SIN-23; no username history is SIN-24; a second pardon is SIN-25 (Q8); a non-positive id is SIN-26; Manage
  Messages and the module are SIN-27 and SIN-28; the reason length is SIN-43; integer sin ids are M-2; `/Forget` is
  SIN-30 and SIN-32; `/Forget` with no username is M-3; `/Forget` of an unknown sin is SIN-31; `/Reason` is SIN-40;
  `/Reason` of an unknown sin is SIN-41; `/Reason` with no username is SIN-42; the text reason is KI-117; a blank
  `/Reason` is M-7.
- A pardon always says why, which is why Discord requires the reason option (SIN-21).
- The pardon reply and its mod log are one embed (UX 4).
- The second-pardon test marks the first pardon as the admin's, an hour ago, so the second (by the moderator, now)
  can't hide a change in moderator or date.
- Sin ids register as integer options because Discord documents `min_value` for numbers only; on a string option it
  could refuse the whole registration (M-2).
- `/Forget` for a user with no stored username used to fail to post the mod log because of the empty name, though
  that log is the only trace the sin ever existed (M-3).
- A blank `/Reason` used to reach an `UnreachableException` (M-7).

#### `SinLogTests` (`Grimoire.IntegrationTests/Moderation/SinLogTests.cs`)

- Covers `/SinLog`, cases SIN-01 to SIN-15 in `docs/testing/03-sins.md`. SIN-15 (two guilds) was backlog item A-35.
- Case map: every sin listed is SIN-01 and SIN-09; a type filter is SIN-02; no user given is SIN-03; members without
  Manage Messages are SIN-04 and SIN-05; no sins is SIN-06; the auto-pardon window is SIN-07; struck-through pardons
  are SIN-08; a re-pardon is defect 7 and Q8b; no reason and no moderator are SIN-10; the invoker's counts are SIN-11;
  another moderator's counts are SIN-12; paging is SIN-13; moderation disabled is SIN-14.
- The Recent and Full views come from spec 3.6 OQ-3 (revised): older sins aren't hidden without a trace, and
  `show: Full` lists them, also as text (`!sinlog all @user full`).
- Before spec 2.3, a re-pardoned sin showed the newest pardon's moderator with the oldest pardon's date (defect 7).
- The paging test checks every page is still visible, so the first sin's page can't have been overwritten by a later
  edit.

#### `PublishTests` (`Grimoire.IntegrationTests/Moderation/PublishTests.cs`)

- Covers `/Publish`, cases SIN-70 to SIN-80 in `docs/testing/03-sins.md`.
- Case map: publishing a ban is SIN-70; publishing again is SIN-71; after the post was deleted is SIN-72; a sin that
  isn't a ban is SIN-73; no ban log is SIN-74 and Q33 (spec 3.3, OQ-1); a ban log the bot can't send in is SIN-75;
  Unban needing a pardon is SIN-76 and SIN-77; a re-pardon is Q8b; a kick is SIN-78; no username history is SIN-79;
  the gates are SIN-80.
- A pardon with no reason is a legacy row (OQ-1); it publishes "No reason given", the same as before the port.

### Moderation: diagnostics

#### `DiagnosticsFindingsTests` (`Grimoire.IntegrationTests/Moderation/DiagnosticsFindingsTests.cs`)

- Covers cases DIAG-02 to DIAG-41 in `docs/testing/04-spamfilter-diagnostics.md`, and what `/Mutes Create` denies
  on voice and stage channels.
- The sections are D (Check: gates), E (what the report says) and G (the follow-up after `/Mutes`) of that catalogue.
- Case map: owner and Manage Guild are DIAG-02; no DM is DIAG-05; a bot without Manage Roles or Manage Channels is
  DIAG-06, DIAG-07, DIAG-24 and DIAG-25; each guild's report is DIAG-08; reading the cache is DIAG-41; announcement
  channels and threads, with categories getting only the bot checks, are
  DIAG-35; forum and media channels are DIAG-36 (KI-59 for media channels' lock findings); the
  bot's own role and managed roles are DIAG-37 (KI-58); channels @everyone can't see are DIAG-38 (KI-57); the voice
  text chat is DIAG-39 (KI-56); a channel the bot couldn't reply in once locked is DIAG-42; the follow-ups are
  DIAG-81 to DIAG-84.
- The report is read from the edit that carries the file (`FakeReply.WaitForFinalAsync`): Check edits its reply with
  progress first (spec 3.8, section 3.7).
- The mute role sitting above the bot isn't reported when the bot lacks Manage Roles, since Manage Roles comes first.
- Media channels get no lock findings because `/Lock` refuses them (KI-59).
- The bot's own role is left out because it often has an allow overwrite such as Send Messages in the mod log (KI-58). A
  staff role the bot also holds is held by people too, so it is still reported.
- A channel @everyone can't see needs no mute overwrite because no muted member can reach it (KI-57).
- Before the KI-56 fix the mute overwrite on voice channels denied only Connect and Speak; diagnostics flag such an
  overwrite because muted members can type in the channel's text chat.

#### `DiagnosticsIgnoreTests` (`Grimoire.IntegrationTests/Moderation/DiagnosticsIgnoreTests.cs`)

- Covers cases DIAG-51 to DIAG-70 in `docs/testing/04-spamfilter-diagnostics.md`.
- Case map: one item is DIAG-51; @everyone skipped is DIAG-53; only new items are DIAG-55; the same member twice is
  DIAG-56; an Administrator role is DIAG-57; removing only @everyone is DIAG-60; an empty list is DIAG-62; the gates
  are DIAG-63 and DIAG-64; a deleted ignored role is DIAG-67 (KI-62); a deleted role that isn't ignored is KI-62; a
  failed save is DIAG-69 (the generic reply since spec 3.8); per-guild lists are DIAG-70.
- A deleted role is taken off the ignore list when Discord deletes it because a deleted role can't be picked in
  Remove (KI-62).
- The ignore list is a settings document (spec 2.5).

#### `DiagnosticsTests` (`Grimoire.IntegrationTests/Moderation/DiagnosticsTests.cs`)

- Case map: Check's private reply is DIAG-01; the report after `/Mutes Create` is DIAG-80; Add is DIAG-50; @everyone
  alone is DIAG-52; already ignored and not ignored are DIAG-54 and DIAG-59; Remove and View are DIAG-58 and DIAG-61;
  the gates are DIAG-03 (permission) and DIAG-04 (Moderation off: Check runs and says it skipped it, the Ignore group
  is refused); text `!diagnostics check` is DIAG-09; `GetLayout` of a server the bot isn't in is `NotFound`.

### Moderation: settings and cross-checks

#### `ModSettingsTests` (`Grimoire.IntegrationTests/Moderation/ModSettingsTests.cs`)

- Covers `/ModSettings`, cases SIN-50 to SIN-60 in `docs/testing/03-sins.md`.
- Case map: View on a fresh guild is SIN-50; View of configured values is SIN-51; unit conversion is SIN-52; zero
  falling back to the 30-year default is SIN-53; too long to represent is SIN-54; PublicBanLog is SIN-55 and SIN-56;
  a ban log the bot can't send in is SIN-57; SelectChannel without a channel is SIN-58; the gates are SIN-59; the
  module off is SIN-60 and XC-71; the units description is M-10.
- The AutoPardon duration type's description used to name minutes and hours, though the choices are days, months
  and years (M-10).

#### `DiagnosticsFixTests` (`Grimoire.IntegrationTests/Moderation/DiagnosticsFixTests.cs`)

- Covers MOD-82, MOD-87 and DIAG-80, 82, 86 and 91. `ModerationLeftoverTests` went with Refresh; its case (MOD-87) is
  `Fix_LeavesARoleAllowInPlace_AndListsItByHand`.
- The bot isn't an Administrator, so the fake Discord's refusals apply; it holds every bit Fix writes unless a test
  takes one away. The fake's @everyone has no permissions, so a role's allow must include View Channel to count (KI-57).

#### `ModerationCrossCheckTests` (`Grimoire.IntegrationTests/Moderation/ModerationCrossCheckTests.cs`)

- Covers area 02 cross-checks, MOD-190 to MOD-196 in `docs/testing/02-moderation-actions.md`: one sin per action is
  MOD-190, the mod log off is MOD-193, a mod log the bot can't write to is MOD-194.
- MOD-191 is covered by the bot-permission tests in each command's class, MOD-192 (reviewing alerts) stays manual,
  MOD-195 by the expiry tests, which seed records as a restarted bot finds them, and MOD-196 (two guilds) was backlog
  item A-35.
- The class doc said the bot registers `/Kick` itself because production doesn't (KI-25); the class has no such
  registration now.

### Database: SQL tests (Dapper)

#### `SinRows` (`Grimoire.IntegrationTests/Database/SinRows.cs`)

- The domain stopped making a `Sin` with DD-4 (spec 3.2). These EF rows were first added for the tests of the readers
  that still used EF (/SinLog, /Publish, /UserInfo) until spec 3.6.

#### `DatabaseTestEnv` (`Grimoire.IntegrationTests/Database/Dapper/DatabaseTestEnv.cs`)

- Implements spec 1.3, section 8. A statement marked as a read that writes fails with `25006`
  (`read_only_sql_transaction`); that failure means a defect in the statement's marking.

#### `DapperDatabaseTests` (`Grimoire.IntegrationTests/Database/Dapper/DapperDatabaseTests.cs`)

- Covers spec 1.3, sections 6 and 8.
- The enum test is why SQL takes `ToString()` for enums: Dapper sends an enum as its number, Postgres casts anything to
  text on assignment so an insert quietly stores "1", and a comparison is refused.

#### `MuteSqlTests`, `LockSqlTests`, `SinSqlTests`, `SinReadWriteSqlTests` (`Grimoire.IntegrationTests/Database/Dapper/`)

- `MuteSqlTests` covers spec 3.4, section 6. The new mute replacing the one in force is MOD-96; an expiry that gave up
  keeping its failure is TD-4. The due query is a read, so it is retried and goes to the read-only connection.
- `LockSqlTests` covers spec 3.5, section 6. The new lock keeping the bits from before the first lock is MOD-151.
- `SinSqlTests` covers spec 3.2, section 6. Until spec 3.6 the EF readers (/SinLog, /Publish, /UserInfo) still read
  sins, so a row inserted through `SinSql.Insert` had to read back through EF as before. The `Sins.LatestBan` tests are
  spec 3.3, section 6; the newer ban winning over a later warn is MOD-42. Marking the insert as a read (and so
  retrying it) would be wrong; the read-only connection catches it.
- `SinReadWriteSqlTests` covers spec 3.6, section 6, in its subsections: 6.1 Find; 6.2 ForUser and 6.3
  CountsByModerator; 6.4 Pardon, 6.5 AddReason and 6.6 Forget; 6.7 PublishSql; 6.8 UserInfoSql. The first pardon's
  moderator and date with the newest reason is Q8b; only a Pending or Active mute being in force is OQ-4.
- The integration tests in the shared "Test collection" reset before they run and leave their rows behind, so the SQL
  and database tests reset both before and after each test.

### Database: settings layer

#### `SettingsTestsFactory` (`Grimoire.IntegrationTests/Database/SettingsLayer/SettingsTestsFactory.cs`)

- It applies the whole migration chain, both schemas (spec 2.0): the Settings migrations have no chain of their own.
  Only the Settings schema is reset between tests.

#### `SettingsRows` (`Grimoire.IntegrationTests/Database/SettingsLayer/SettingsRows.cs`)

- The Settings tables are spec 2.2's.

#### `SettingsSchemaTests` (`Grimoire.IntegrationTests/Database/SettingsLayer/SettingsSchemaTests.cs`)

- Covers spec 2.2, sections 6.1 and 6.2.
- The mute row constraint cases: an Active row needs its start, a Pending row hasn't started, an Expired row needs
  its end, only a Removed row has a moderator, a Removed row needs its moderator, and `Lifted` is not a state.
- A lock's transitions moved to `LockSqlTests` with spec 3.5, which runs the statements production runs.

#### `XpSqlTests` (`Grimoire.IntegrationTests/Database/Dapper/XpSqlTests.cs`)

- Covers spec 3.14, section 6. `AnEarnDuringTheBatch_DoesNotChangeItsTotals` commits an earn from a second connection
  between the batch's reads: at `RepeatableRead` the batch's two totals still agree. `AFailedBatch_RollsBackTheFold`
  is the mismatch path's rollback, with the failure forced.

#### `SettingsModuleFactory`, `SettingsSqlTests` (`Grimoire.IntegrationTests/Database/SettingsLayer/`)

- `SettingsModule` keeps only its remaining mute methods on EF; its documents go through the live capability.
- `SettingsSqlTests` covers spec 3.1, section 6.

#### Settings layer feature tests (`Grimoire.IntegrationTests/Database/SettingsLayer/`)

- Collections as versioned documents, history as the document's versions, and concurrent writes deciding what
  changed against the version each replaced are spec 2.5 (`RewardsTests`, `XpIgnoresTests`, `ChannelOverrideTests`,
  `DiagnosticsIgnoresTests`). Returning only what changed, so the reply and the mod log name only that, is X-12.
- Two concurrent removals of the same reward are decided against the version each replaced, so a deleted role is
  never reported twice.
- `LevelingSettingsTests`: a failed lookup isn't cached (S-2, XC-106) because caching the defaults would give the guild
  the wrong XP amount, timeout and level curve for a day. A stored value outside today's limits, such as a Base of
  1000 that main allowed and the migration copied in, is kept (S-1): rejecting it on read made every lookup fail and
  stopped leveling for the whole guild. One test builds a fresh module to bypass the cache the second write filled.
- `ChannelOverrideTests`: the redundant-write tests are LOG-26, the other-guild test LOG-33. An unchanged write
  refreshing the cache is KI-103 (spec 2.5); since spec 3.1 it stores the version it read (write-through) rather than
  clearing the entry.
- `AutoPardonTests`: the zero-duration test stores a zero directly to stand in for a corrupt or zero stored value.
- `DiagnosticsIgnoresTests` covers XC-103 (the ignore list's cache); the bot authoring the removal of a deleted role
  is spec 2.5.
- `SpamFilterOverrideTests` (settings layer): saving a new value and clearing the cache is XC-96.
- `SetModuleStateTests`: a missing module flag is already off (spec 2.2), so a redundant disable stores nothing. The
  cache invalidation test is XC-90.
- `OutageTests` is S-4: the `Result{T}` methods report an outage as a failure, not by throwing, so callers' failure
  paths run. An outage in the ignore lookup is a failure rather than "not ignored" because the caller decides what an
  unknown answer means.
- `MuteTests` (settings layer) seeds its Active mute row directly because the `AddMute` bridge was removed in spec 3.7.

### Database: migrations

#### `GrimoireSchemaCopyTests` (`Grimoire.IntegrationTests/Database/Migrations/GrimoireSchemaCopyTests.cs`)

- Covers spec 2.3, section 8: pardons (Q8), the discriminators and bigint ids in one rewrite (Q9, P-9), the dropped
  GuildId (Q11), the rename (TD-9) and the leaderboard view (Q12b, defect 23).
- Pardons keeping their moderator and date, with only a non-empty reason becoming history, is Q8 and OQ-1. The
  leaderboard view is Q12b, defect 23 and TD-9. Every live id being bigint, with the legacy tables untouched and no key
  between them, is P-9 and D-20.

#### `SettingsCopyTests` (`Grimoire.IntegrationTests/Database/Migrations/SettingsCopyTests.cs`)

- Covers spec 2.2, sections 2.5 and 8, and spec 2.5, section 6.3, for the collections.
- `TheRewardLog_StartsAsTheLevelLog_InANewVersion` covers spec 3.14's `LevelRewardLog` migration; the copy's own
  version 1 is read by number, since that migration adds a version 2.
- The large channel id above 2^53 is there because a JavaScript reader would round it; it must be copied exactly (OQ-3).
  A reward at level 0 becoming level 1 is also OQ-3.
- Every legacy mute becoming Active is OQ-2; the outbox's retry columns starting empty is spec 3.4. The overdue mute is
  Active too, and the processor expires it on its first tick. A mute whose sin is missing gets the sentinel values,
  and a guild with no mute role gets none.
- Guild 3's only override meant "inherit" and guild 2 has nothing, so neither gets a document.
- A copied document matching what C# writes is spec 2.5, section 3.7. The test compares the texts once both go through
  jsonb's normal form.

### Database: feature queries

#### Custom command, alert and leaderboard query tests (`Grimoire.IntegrationTests/Database/Features/`)

- Case map: `AlertOccurrenceStoreTests.DeleteOlderThan_removes_rows_last_seen_before_the_cutoff` is ALRT-33;
  `ForgetCommandTests.ForgetCommand_DoesNotAffectOtherCommands` is CC-33;
  `LeaderboardCommandTests.Overall_OtherGuildUsages_NotIncluded` is CC-81; in `GetLeaderboardTests`, the
  ranking is LVL-60, the top fifteen is LVL-61, no users is LVL-67, and the other-guild tests are LVL-68.
- These classes reset the database before each test too, because the harness classes in the same collection reset
  before they run and leave their rows behind.
- The short `Task.Delay` calls give the seeded rows distinct `CreatedAt` timestamps.
- `StatsCommandTests` seeds one use within the last 30 days, one within the last year but not 30 days, and one older
  than a year; the top-users test seeds three uses for user1, two for user2 and one for user3.
- `LeaderboardCommandTests`' overall test seeds wave with user1 twice and user2 three times (5 in all), and greet with
  user3 four times (4).
- `GetLeaderboardTests` refreshes the materialized view on dispose: Respawn truncates the underlying tables but leaves
  the view's last snapshot, so without the refresh the next test starts with stale rows. The user-centred test seeds
  users 1 to 20 with xp = i * 10, so a higher id is a better rank; user 10 (xp 100) has 10 users above it and rank 11,
  and its window is [rank-5, rank+9] = [6, 20], 15 users, clamped by the data at the bottom.

## Part 8: Integration tests: fake Discord and shared tests

### Integration tests: fake Discord

#### `FakeDiscordRest` (`Grimoire.IntegrationTests/FakeDiscord/FakeDiscordRest.cs`)

- `RecordedRequest.Activity` exists because the fake handler replaces the socket handler, which is where .NET creates
  the HttpClient span. The tests check span nesting through this recorded current span instead.
- `FakeDiscordRest._current` is an `AsyncLocal` holding the guild the request in flight is about; responses read it
  through `FakeDiscordRest.Guild`.
- The fake answers `PUT .../reactions/{emoji}/@me` for the bot's own reactions, such as the 🔒 on a private command run
  as text, and `POST .../typing`, which a deferred text command sends to show "is typing" in its channel.
- Granting @everyone is refused with a 400 (code 50028, "Invalid Role"). Every member holds @everyone (its id is the
  guild id), so Discord refuses to grant it. The exact answer isn't documented; a 400 that is neither Forbidden nor
  NotFound is a plausible one.
- `FakeDiscordRest.StableCommandId` derives command ids from the name because DSharpPlus keeps its command-id map in a
  static field: ids must not change between test hosts in the same process, or the hosts' maps would disagree.

#### `FakeDiscordRest.Components` (`Grimoire.IntegrationTests/FakeDiscord/FakeDiscordRest.Components.cs`)

- Webhook message tracking is harness item H-11. Discord keeps one id per message, so editing the original response
  changes that message rather than making a new one.
- A deferred response (callback type 5) decides whether the response is ephemeral; the later edit doesn't repeat the
  flag, so the fake keeps the defer's flags per token.
- A deferred response has no message until its first edit: a `PATCH @original` without a stored message creates it.
- Deleting a deferred response that never got its message is accepted, as the fake always did.

#### `FakeGuild` (`Grimoire.IntegrationTests/FakeDiscord/FakeGuild.cs`)

- The guild mirrors the accounts in `docs/testing/00-environment.md`. All ids are fixed so recorded payloads and
  assertions stay stable between runs.
- `#private` starts with an overwrite denying the bot's role View Channel and Send Messages.
- `FakeGuild.LevelLog` is kept apart from `ModLog` for review X-6.
- `FakeGuild.HasMediaChannel` is off by default so commands that walk every channel see the usual set.
- `FakeGuild.ChannelJson` always sends `available_tags` for forum and media channels: Discord always sends a forum's tag
  list, and DSharpPlus throws on a forum update without one.

#### `FakeGatewayTransport` (`Grimoire.IntegrationTests/FakeDiscord/FakeGatewayTransport.cs`)

- Frames are plain JSON because compression lives inside the real transport, which the fake replaces.

#### `FakePluralKit` (`Grimoire.IntegrationTests/FakeDiscord/FakePluralKit.cs`)

- Reading a 404 with code 20006 as "not a proxy" is spec 1.5, section 3.4. A proxy whose member was deleted, with
  `system` and `member` null, is Q37.
- The request path is under the configured endpoint: `messages/{id}` or `v2/messages/{id}`, so the fake takes the id
  after the last `messages/`.

### Integration tests: shared and cross-cutting

#### Test plan coverage

- The test classes cover cases from the `docs/testing/` plans: `AlertTests` is backlog A-31, `GatewayAndIssueTests`
  A-32, `GuildSyncAndInviteTests` A-33, `MultiGuildTests` A-35 (and MOD-196), `CommandMatrixTests` A-36,
  `PersistenceTests` A-37, `StartupMigrationTests` A-38, `GeneralLeftoverTests` A-39 (area 01 cases left over after
  A-01 to A-04), `GuildSyncGapTests` A-45 (sections E to H of `docs/testing/08-alerts-health.md`), `AlertGapTests`
  A-49 (sections A and B of `08-alerts-health.md`), `GuildIssueThrottleTests` A-49 (section C of
  `08-alerts-health.md`), `PluralKitAcrossFeaturesTests` A-50 (area 09 sections A and C), `StartupOrderTests` A-50
  (XC-28), `PaginationTests` A-52.
- `CommandChecksTests` is section A of `docs/testing/01-general-settings.md`. GEN-08 is covered with `/UserInfo`
  (A-03), and GEN-16 with multi-guild isolation (A-35).
- `GeneralSettingsCommandsTests` is section B of `01-general-settings.md`. GEN-22 (two guilds) is covered in A-35,
  GEN-36 (Embed Links) stays manual, and GEN-56 to GEN-59 (how `/Level` and `/Leaderboard` honour the channel) are in
  A-26.
- `ModuleCommandsTests` is section C of `01-general-settings.md`. GEN-71 (restart persistence) is covered in A-37, and
  GEN-72 and GEN-85 (two guilds) in A-35. `DisabledMessageLog_SavesNoMessages_AndEnablingItStartsSaving` is GEN-88
  for the message log; the leveling and user-log halves are in A-25 and A-23.
- `UserInfoCommandTests` is section D of `01-general-settings.md`. GEN-103's second guild is stood in for by XP rows
  with another guild id. GEN-119 (PluralKit) is in A-34.
- `PurgeCommandsTests` is section E of `01-general-settings.md`. GEN-139 is enforced by Discord's client, GEN-141, 143
  and 146 stay manual, GEN-147's message-log half is in A-22, and GEN-155 (PluralKit) is in A-34.
  `Count_HasAMinimumOfOne` is area 01 code observation 9; `All_LeavesMessagesAboutToPassFourteenDays` is area 01 code
  observation 8.
- `ChannelPermissionTests` is section D of `docs/testing/09-cross-cutting.md` (XC-54 to XC-62), plus GEN-143 and
  MOD-64. Its `#general` stands in for the doc's `#spam`. Per-channel permissions on interactions are harness item
  H-13.
- `ModuleToggleTests` is section E of `09-cross-cutting.md` (XC-74 to XC-91); `SettingsCacheTests` is section F (XC-97
  to XC-105; XC-104 and XC-105 are the two direct database edits); `RestartPersistenceTests` is section G.
- `PaginationTests`: `/SpamFilter View` pages without buttons since spec 3.7. SIN-13 is
  `SinLogTests.ALongLog_ShowsEveryPage`. `LogMessageViewOverrides_LongList_IsPaged` is 05-logging section
  C.
- Test case ids per test:
    - `AlertGapTests`: `ACommandThatFails_RaisesAnUrgentAlert_WithTheCommandAndGuild` ALRT-02;
      `AMissingUrgentChannel_IsLogged` ALRT-08 (KI-92); `AnUrgentPostThatIsRefused_IsLogged_AndNotAlertedAbout` ALRT-09;
      `AfterARefusedPost_TheNextRepeatIsPosted` ALRT-09 (KI-91); `AfterARestart_TheCooldownStartsEmpty` ALRT-10;
      `AFullQueue_DropsNewAlerts_AndKeepsTheQueuedOnes` ALRT-13; `AFullQueue_LogsEachDroppedAlert` ALRT-13 (KI-110);
      `RepeatsInTwoGuilds_AddToOneRow_AndTheReportShowsBoth` ALRT-21, 22; `ALongReport_SaysHowManyMoreAreInTheFile`
      ALRT-25; `WithoutAWarningChannel_TheDayIsStillMarkedDone` ALRT-26;
      `AMissingWarningChannel_KeepsRowsOpen_AndIsRetried` ALRT-27; `AMissingWarningChannel_IsLogged` ALRT-27 (KI-92);
      `ARefusedWarningChannel_FailsEachTick_AndKeepsRowsOpen` ALRT-28 in part; `AFlushedWarning_SurvivesARestart`
      ALRT-29; `AnUnflushedWarning_SurvivesACleanRestart` ALRT-30 (KI-94);
      `AfterTodaysReport_ARestartDoesNotPostASecondOne` ALRT-31 (KI-95).
    - `AlertTests`: `AnUrgentAlert_IsPostedAtOnce` ALRT-01; `AfterAPostTimesOut_LaterAlertsAreStillProcessed` ALRT-12
      (I-1); `RepeatsOfTheSameProblem_AreHeldBack_ThenCounted` ALRT-03, ALRT-04 (the cooldown);
      `DifferentProblems_AreNotHeldBackByEachOther` ALRT-05; `WithoutAnUrgentChannel_NothingIsPosted` ALRT-06;
      `Warnings_AreFlushed_ThenReportedOnceADay` ALRT-20 to ALRT-23; `ALongReport_AttachesTheFullReportAsAFile`
      ALRT-25; `TheReport_WaitsForItsTimeOfDay` ALRT-24; `WithoutAWarningChannel_NoReportIsPosted_AndWarningsStayOpen`
      ALRT-26; `ACommandThatFails_RaisesAnUrgentAlert_EvenWhenTheErrorReplyFails` ALRT-02 (I-8).
    - `ChannelPermissionTests`: `Warn_WithManageMessagesOnlyInTheChannel_IsAllowed` XC-54 (`/Warn`) and GEN-143's first
      half; `OutsideTheChannel_DiscordHidesTheCommand_AndTheBotDoesNotCheckAgain` XC-56 and GEN-143's second half;
      `Warn_InAThreadUnderTheChannel_IsAllowed` XC-57; `PurgeAll_WithManageMessagesOnlyInTheChannel_Runs` XC-54
      (`/Purge All`) and GEN-143's first half; `LockAndUnlock_WithManageMessagesOnlyInTheChannel_Work` XC-54 (`/Lock`
      and `/Unlock`); `GuildLevelCommands_IgnoreTheChannelOverwrite` XC-55;
      `Owner_WithoutRoles_RunsTheChannelCheckedCommands` XC-58; `MissingPermissionAndModuleOff_AreBothShown` XC-59;
      `BotPermissionDeniedInTheChannel_IsRefusedThere_ButNotElsewhere` XC-60, the channel-level half;
      `Unlock_WithoutManageRoles_IsRefusedByTheGate` XC-61 and KI-102 (fixed in spec 3.5);
      `CommandsStatsAndLeaderboard_AreOpenToAnyMember` XC-62; `Warn_ByAMemberWithOnlyManageMessages_IsAllowed` MOD-64;
      `Spam_ByAMemberWithManageChannelsOnlyInTheChannel_IsStillMuted` SPAM-14.
    - `CommandChecksTests`: `Owner_IsAllowed_WithoutAnyRole` GEN-01;
      `Administrator_IsAllowed_WithoutExplicitManageGuild` GEN-02;
      `MemberWithoutManageGuild_GetsAnEphemeralPermissionError` GEN-03 and GEN-04;
      `ManageGuildRole_Allows_AndRemovingItDeniesAgain` GEN-05 and GEN-06; `NoCommand_IsAvailableInDirectMessages`
      GEN-07; `CommandInADisabledModule_GetsTheModuleDisabledError` GEN-10 (moderation), GEN-11 (leveling), GEN-12
      (commands), GEN-13 (message log), GEN-14 (user log); `EnablingAModule_UnblocksItsCommandsImmediately` GEN-10,
      GEN-15 and XC-90; `ModulesCommands_WorkWithEveryModuleDisabled` GEN-17, GEN-86 and XC-86.
    - `CommandMatrixTests`: `EachCommand_IsRegisteredForTheExpectedMembers` and `EveryRegisteredCommand_IsInTheTable`
      XC-50 and the section D registration table; `EachModuleGatedCommand_RefusesWithItsModuleOff` XC-70, GEN-11
      (level), GEN-12 (commands stats), GEN-13 (log message view).
    - `GatewayAndIssueTests`: `AnIssue_PostsOncePerDay_AndCountsRepeats` ALRT-40 to ALRT-42;
      `DifferentIssues_AreThrottledSeparately` ALRT-43; `AReconnectRequest_IsResumed_AndCommandsStillWork` ALRT-66;
      `AResumeAfterDowntime_IsRecordedAsAWarning` ALRT-63; `TheWatchdog_AlertsAfterTwoMinutesDown` ALRT-61 (the
      watchdog part); `ADroppedConnection_IsNoticed` ALRT-61 (the detection).
    - `GeneralLeftoverTests`: `Level_ByAModerator_OutsideTheUserCommandChannel_IsPublic` GEN-57;
      `PurgeAll_DeletesPinnedMessagesToo` GEN-144; `GeneralSettingsAndModules_SurviveARestart` GEN-170;
      `AModuleStateEditedInTheDatabase_IsStaleUntilARestart` GEN-171;
      `AfterTheBotLeavesAndRejoins_ModulesViewStillWorks`
      GEN-172; `TwoModuleSetsAtOnce_BothComplete_AndTheNewestWriteWins` GEN-173.
    - `GeneralSettingsCommandsTests`: `View_OnAFreshGuild_ShowsNoneForBoth_Ephemerally` GEN-20;
      `View_ShowsConfiguredChannelsAsMentions` GEN-21; `View_WithADeletedChannel_ShowsItsMentionWithoutFailing` GEN-23;
      `ModLogChannel_SelectChannel_SetsItAndAnnouncesIt` GEN-30;
      `ModLogChannel_CurrentChannel_UsesTheChannelTheCommandRanIn`
      GEN-31 and GEN-39; `ModLogChannel_Changing_AnnouncesInTheNewChannel` GEN-33;
      `ModLogChannel_Off_ClearsTheSetting_IgnoresAnyChannel_AndPostsNothing` GEN-32, GEN-34 and GEN-38;
      `ModLogChannel_WhereTheBotCannotSend_IsRefused_AndChangesNothing` GEN-35;
      `SelectChannelWithoutAChannel_IsRejected`
      GEN-37 and GEN-54; `SelectChannelWithoutAChannel_ErrorIsEphemeral` GEN-37;
      `ChangingASetting_WithoutManageGuild_IsDenied` GEN-40 and GEN-60; `UserCommands_SelectChannel_SetsItAndLogsIt`
      GEN-50; `UserCommands_CurrentChannel_UsesTheChannelTheCommandRanIn` GEN-51; `UserCommands_Off_ClearsItAndLogsIt`
      GEN-52; `UserCommands_AcceptsAChannelTheBotCannotSendIn` GEN-53 (area 01 code observation 3);
      `UserCommands_WithNoModLog_WorksQuietly` GEN-55.
    - `GuildIssueThrottleTests`: `RepeatsTheSameDay_AreNotPosted_ButAreCounted` ALRT-41;
      `TheSameProblemInAnotherGuild_IsPostedThereToo` ALRT-44;
      `WithoutAModLog_NothingIsPosted_ButTheProblemIsLoggedAndCounted` ALRT-46;
      `AProblemWithNowhereToGo_IsShownOnceAModLogIsSet` ALRT-46, 47 (KI-96); `ADeletedModLog_IsOnlyInTheDailyReport`
      ALRT-51.
    - `GuildSyncAndInviteTests`: `Startup_StoresEveryMembersUsernameNicknameAndAvatar` GLD-01;
      `WithoutManageServer_StartupStillSyncs_AndJoinsAreLoggedWithNoInvite` GLD-05, GLD-46 (I-2);
      `AJoin_WithAnInviteThatHasNoInviter_ShowsItsCreatorAsUnknown` GLD-44;
      `Restarting_DoesNotDuplicateHistory` GLD-02, XC-11; `AJoin_ShowsTheInviteThatWasUsed` GLD-40;
      `AJoin_WithASingleUseInvite_ShowsIt` and `AJoin_WithASingleUseInvite_CountsTheUse` GLD-41, LOG-141;
      `ConsecutiveJoins_AreMatchedToTheirOwnInvites` GLD-43; `ARejoin_DoesNotCauseAFalseAvatarChange` GLD-61, LOG-172;
      `ANewMember_GetsHistoryWhenTheyJoin` GLD-60.
    - `GuildSyncGapTests`: each test's name starts with its GLD case. Fixed issues they cover: GLD-04 KI-97, GLD-07
      KI-89, GLD-21 KI-100, GLD-23 KI-90, GLD-49 KI-98, GLD-50 KI-108.
    - `ModuleCommandsTests`: `View_ListsEachToggleableModuleWithItsState` GEN-70 and GEN-73;
      `Set_TogglesTheModule_RecordsWhoDidIt_AndLogsIt` GEN-80, GEN-81 and GEN-89;
      `Set_ToTheCurrentState_RepliesAndLogsAgain` GEN-82; `View_RightAfterSet_ShowsTheNewState` GEN-83 and XC-90;
      `Set_WithNoModLogChannel_WorksQuietly` GEN-84; `Set_ByAModeratorWithoutManageGuild_IsDenied_AndChangesNothing`
      GEN-87; `DisabledMessageLog_SavesNoMessages_AndEnablingItStartsSaving` GEN-88, LOG-64 and XC-77.
    - `ModuleToggleTests`: `LevelingOff_EarnsNoXp_AndUserInfoHasNoLevelFields` XC-74;
      `DisablingLeveling_AfterItWasRead_StopsXpAtOnce` XC-91;
      `UserLogOff_StoresAndLogsNoNicknameChange_AndTheNextLogShowsTheOlderValue` XC-75 and XC-76;
      `MessageLogOff_ADeleteOfASavedMessage_IsNotRecorded` XC-78; `ModerationOff_ClientBanAndUnban_LeaveNoSinAndNoLog`
      XC-79; `ModerationOff_MutesAndLocksStillExpire` XC-82;
      `CommandsOff_NeitherTheTextTriggerNorTheSlashCommandAnswers`
      XC-85; `EveryModuleOff_ModulesSet_IsStillLogged` XC-87; `NewGuild_HasNoModuleRows_AndEveryModuleIsOff` XC-88.
    - `MultiGuildTests`: `BothGuildsMembers_AreSyncedAtStartup` XC-09; `ModuleSettings_AreSeparate` XC-107;
      `ABanInB_OnlyAffectsB` and `AMuteInB_OnlyAffectsB` MOD-196; `AMuteInB_DoesNotUseAsMuteRole` MOD-111;
      `MutesViewInB_ShowsBsOwnSetting` MOD-89; `ALockInA_LeavesBAlone` MOD-176.
    - `PaginationTests`: `IgnoreView_TheInvokerPagesForwardBackAndToEitherEnd` LVL-130; `Buttons_WorkForTheInvokerOnly`
      SPAM-64, MOD-143; `SpamFilterView_With150Overrides_IsPaged` SPAM-64; `MutesView_EphemeralList_PagesForTheInvoker`
      MOD-143. CC-43 (KI-113, `CommandsHistory_ThirtyLongVersions_ShowsEveryPage`) went with the paged History.
    - `PersistenceTests`: `ChangingTheXpAmount_AppliesToTheNextMessage` XC-92; `AddingAReward_ShowsInTheNextLevelCheck`
      XC-93; `IgnoringAMember_AppliesToTheirNextMessage` XC-94; `ANeverOverride_AppliesToTheNextMessage` XC-95;
      `Settings_SurviveARestart` XC-110.
    - `PluralKitAcrossFeaturesTests`: `WithoutAnApiEndpoint_AQuickDelete_IsStillLogged` XC-07;
      `DeletingAnOldProxy_UsesTheStoredLink_WithoutALookup` XC-32;
      `FiveQuickProxies_AreAllLinked_AndNoneLoggedAsDeleted`
      XC-37 and KI-111 (the queueing is SH-2); `InANeverLoggedChannel_NothingIsSaved_AndPluralKitIsNotAsked` XC-39;
      `ProxiedMessages_EarnXpOnlyForTheMember_OncePerTimeout` XC-40, XC-41 and LVL-20;
      `LevellingUpThroughProxies_RewardsTheMember` XC-42; `SpamThroughProxies_MutesTheMember_AndLeavesTheProxies` XC-43
      and SPAM-31; `AProxiedTrigger_RunsOnlyFromTheOriginal` XC-44 and CC-125; `InALockedThread_TheOriginalIsDeleted`
      XC-46; `InALockedThread_TheProxyIsDeletedToo` XC-46 and KI-112; `PurgeUser_OnTheMember_LeavesTheProxies` XC-47
      and GEN-155.
    - `PurgeCommandsTests`: `All_DeletesTheNewestMessagesInOneBulkDelete` GEN-130;
      `All_WithCountOne_UsesTheSingleDelete` GEN-131; `All_WithMoreThanOneHundred_DeletesThemAll` GEN-135;
      `All_WhenTheBotLacksManageMessages_IsRefused` GEN-140; `Purge_IsRegisteredForManageMessagesOnly` GEN-142 and
      GEN-156; `All_WorksInsideAThread` GEN-145; `All_IsLoggedToTheModLog` GEN-147;
      `User_DeletesOnlyTheTargetsNewestMessages` GEN-150; `Text_DeletesTheCommandsMessage_AndRepliesByDirectMessage`
      (spec 3.18b, OQ-2). Since spec 3.18b the counts, batching and 14-day cases are unit tests in
      `Features/Shared/Purge/PurgeScanTests` and `PurgeMessagesTests`: GEN-132 to GEN-134, GEN-136 to GEN-138,
      GEN-151 to GEN-154, GEN-157, GEN-158.
    - `RestartPersistenceTests`: `ModuleStates_SurviveARestart` XC-111; `ThreadLock_SurvivesARestart` XC-115;
      `Mute_SurvivesARestart_AndIsGivenBackOnRejoin` XC-116; `XpTimeout_SurvivesARestart` XC-117;
      `SpamMuteLength_CountsMutesFromBeforeARestart` XC-118; `CustomCommand_SurvivesARestart` XC-121.
    - `SettingLookupFailureTests`: the class covers I-5 and X-5; the unported-gate test is KI-105;
      `AGatedCommand_WithExpiredModuleStatesDuringAnOutage_PassesTheGate_OnTheLastGoodValue` SET-10.
    - `SettingSaveFailureTests`: the class covers I-4;
      `SpamFilterOverride_ThatCannotBeSaved_GivesTheGenericReply_AndNoLog`
      SPAM-51 (spec 3.7).
    - `SettingsCacheTests`: `MovingTheDeleteLog_AppliesToTheNextDelete` XC-97;
      `ChangingTheMuteRole_AppliesToTheNextMuteAndSpamMute` XC-98; `AnExpiredThreadLock_StopsDeletingPostsAtOnce`
      XC-100 (spec 3.5, section 3.6); `ShorteningAutoPardon_HidesOlderSinsInTheNextSinLog` XC-101;
      `MovingTheUserCommandChannel_AppliesToTheNextLevel` XC-102; `ADirectDatabaseEdit_IsStaleUntilARestart` XC-104;
      `SettingTheValueTheDatabaseHolds_ClearsAStaleCache` XC-105.
    - `StartupMigrationTests`: `OnAnEmptyDatabase_AllMigrationsAreApplied_AndTheBotWorks` XC-20;
      `OnADatabaseOneMigrationBehind_TheLastMigrationIsApplied` XC-21; `OnAnUpToDateDatabase_NothingIsMigrated` XC-01.
    - `StartupOrderTests`: `TheWarningServices_StartAfterMigrations` XC-28.
    - `UserInfoCommandTests`: `WithEverySectionEnabled_ShowsEveryField` GEN-100; `ForAMember_ShowsTheirJoinDate`
      GEN-100,
      GEN-114, GEN-115 and GEN-117; `UsernamesAndNicknames_ShowTheNewestThree` GEN-101 and GEN-121;
      `ForAUserWithNoHistory_ShowsUnknownsAndZeros` GEN-113 and GEN-118; `Level_CountsOnlyThisGuildsXp` GEN-102 and
      GEN-103; `CanGainXp_IsNoForAnIgnoredMember_AndYesOtherwise` GEN-104 for an ignored member;
      `CanGainXp_IsNoForAMemberWithAnIgnoredRole` GEN-104 for an ignored role;
      `EarnedRewards_ListsOnlyRewardsAtOrBelowTheMembersLevel` GEN-105 and GEN-106;
      `SinCounts_ArePerType_AndExcludeSinsOlderThanTheAutoPardonWindow` GEN-107 and GEN-108;
      `EachSection_AppearsOnlyWithItsModule` GEN-109 to GEN-111; `UserLogSection_AppearsWithItsModule` GEN-109;
      `WithEverySectionDisabled_ShowsOnlyTheJoinDate` GEN-112; `ForTheBot_Works` GEN-116;
      `WithoutManageMessages_IsDenied`
      GEN-08 and GEN-120.

#### Alerts (`Grimoire.IntegrationTests/Shared/AlertTests.cs`, `AlertGapTests.cs`)

- Failed alert posts in these tests are 403s, never timeouts, because of KI-54: after a timeout, the next post to the
  same channel can fail inside DSharpPlus.
- `AlertTests.AfterAPostTimesOut_LaterAlertsAreStillProcessed` sends its later alert as a warning, which goes to the
  buffer without a request, for the same reason (KI-54).
- `AlertTests.ACommandThatFails_RaisesAnUrgentAlert_EvenWhenTheErrorReplyFails` is I-8: the error reply used to come
  first and throw when the response was deleted, so the alert never went out.

#### `BoundaryProbes` and `BoundaryTests` (`Grimoire.IntegrationTests/Shared/Boundary/`)

- The probes are test-only users of the spec 1.2 boundaries (OQ-3). They were written before any production code ran
  through the boundaries (Phase 3), to prove the wiring inside the real host: registration, DSharpPlus's own events,
  and the fake Discord REST. `BoundaryTests` is spec 1.2, section 8.
- The defect test asserts only the urgent alert: `CommandHandler` may also raise a SlowCommand warning once the command
  finishes, since the fake interaction's id dates it long ago, and whether that has arrived yet is a race.
- Without the boundary, `CommandHandler`'s `CommandErrored` path would log "Error on Command" under its own source, with
  the exception DSharpPlus caught. The boundary logs the defect once, under `Grimoire.Commands`.
- `ModuleGateTests` is spec 3.1, sections 2.4 and 8.

#### `ChannelPermissionTests` (`Grimoire.IntegrationTests/Shared/ChannelPermissionTests.cs`)

- `/Warn` being channel-level is intended, so channel-only moderators can warn (KI-17).

#### `CommandMatrixTests` (`Grimoire.IntegrationTests/Shared/CommandMatrixTests.cs`)

- The two settings `View` commands are not module gated: they report whether their module is on.

#### `DSharpPlusTimeoutInvestigation` (`Grimoire.IntegrationTests/Shared/Discord/DSharpPlusTimeoutInvestigation.cs`)

- The investigation is for KI-54 and DSP-3, DSP-4 and DSP-5 (spec 1.4, section 3.10; `docs/upstream/dsharpplus.md`).
- The case where an earlier post to the channel went through and then one timed out is KI-54 as it was found.
- A post straight after the bot starts, before DSharpPlus has cached the guild, is where KI-54's
  `NullReferenceException` came from in the first runs of the investigation, with no timeout at all (DSP-4).
  `DiscordChannel.Guild` dereferences `Discord` without a check.
- The later-post case is past the startup race that `APostRightAfterStartup_GoesThrough` looks at: the guild and the
  channel are cached.
- More than one POST in the check means DSharpPlus sent the timed-out message again (DSP-5).

#### `LiveDiscordTests` (`Grimoire.IntegrationTests/Shared/Discord/LiveDiscordTests.cs`)

- The class is spec 1.4, section 8. Creates are never retried (Q25); deletes are idempotent.
- The fake's DM channel id is the recipient's id plus 1,000.

#### `GeneralLeftoverTests` (`Grimoire.IntegrationTests/Shared/GeneralLeftoverTests.cs`)

- In the concurrent module-set test, a disable that runs before the enable is stored finds Leveling off already (spec
  2.2: a missing flag is off).

#### `GeneralSettingsCommandsTests` (`Grimoire.IntegrationTests/Shared/GeneralSettingsCommandsTests.cs`)

- `UserCommands_AcceptsAChannelTheBotCannotSendIn` pins the current behaviour. Unlike ModLogChannel there is no send
  check; that may be fine, since replies are interaction responses.

#### Guild sync and invites (`Grimoire.IntegrationTests/Shared/GuildSyncAndInviteTests.cs`, `GuildSyncGapTests.cs`)

- Ready doesn't wait for the startup sync. Each guild's invites are listed on `GuildAvailable` and its history saved
  after the download, separately; a join before the listing has no invites to match against (KI-52), so set-up waits
  for the history rows and then settles, which waits for the listings too.
- A missing invite list (no Manage Server) must not stop the startup sync or the join log (I-2).
- `GLD47` and `GLD49` move the bot's clock past the 30 s window with a `TimeProvider` of the test's own
  (`ShiftedTime`): inside the window a revoked single-use invite is still a candidate, by design.
- A join in each guild is logged only when each guild is tracked, which the multi-guild sync test relies on.
- The username handler ignores history newer than two seconds; the rejoin tests wait so a stray log would show.
- One test inserts a nickname row that stands in for a nickname set before the bot started: it replaces the sync's
  empty-nickname row.

#### `ModuleCommandsTests` (`Grimoire.IntegrationTests/Shared/ModuleCommandsTests.cs`)

- Module names are strings in the theory data because the command's enum is internal, so it can't be a public test
  parameter.
- The toggle test starts every module off. Setting the current state stores nothing new, so each later step is a real
  change.
- A guild that never set a module has no Modules document, and every module is off.

#### `MultiGuildTests` (`Grimoire.IntegrationTests/Shared/MultiGuildTests.cs`)

- The sync runs on `GuildDownloadCompleted`, in the background: ready doesn't mean it has finished.
- A custom command's use is recorded after the post. The test waits for it so it can't land after the next test's
  reset.

#### `PaginationTests` (`Grimoire.IntegrationTests/Shared/PaginationTests.cs`)

- `/SpamFilter View` replies with page 1 and sends each later page as a follow-up, as `/SinLog` does (`Reply.Pages`,
  spec 3.7).
- `/Commands History`: the oldest version is on the last page, however the pages are sent. Each page used to edit the
  deferred response, so only the last was left (KI-113).

#### `PluralKitAcrossFeaturesTests` (`Grimoire.IntegrationTests/Shared/PluralKitAcrossFeaturesTests.cs`)

- The harness sets `pluralkitUserAgent`; the endpoint test sets `pluralkitApiEndpoint` empty, which hides the endpoint
  as if the key were removed.
- The proxy in a locked thread is deleted too, or a locked member could still post through PluralKit (KI-112). Every
  webhook message in a locked thread is deleted (spec 3.5, OQ-3).

#### `LivePluralKitTests` (`Grimoire.IntegrationTests/Shared/PluralKit/LivePluralKitTests.cs`)

- The class is spec 1.5.
- The rate test expects the burst plus a second's refills: 7, under PluralKit's published 10.
- The queue test sends a few more than the burst and the queue hold, so a token refilled while they start can't make
  room.

#### `PooledContextTests` (`Grimoire.IntegrationTests/Shared/PooledContextTests.cs`)

- The class is review item P-8.
- Getting the same instance back from the pool shows pooling is on; otherwise the timeout check would prove nothing.

#### `RestartPersistenceTests` (`Grimoire.IntegrationTests/Shared/RestartPersistenceTests.cs`)

- The module-state test restarts without `ConfigureModerationAsync`, which would turn Moderation back on.
- In the mute test, the startup check (spec 3.4) may give the role back first, if the role exists by the time the
  guild downloads.

#### `SchemaIndexTests` (`Grimoire.IntegrationTests/Shared/SchemaIndexTests.cs`)

- Every index is written on each insert, so one that no query needs only slows writes.
- The named unused indexes are the ones the review found no query for.
- The Settings collection tables' indexes went with their tables (spec 2.5), so they are no longer in the list.

#### Settings failures (`Grimoire.IntegrationTests/Shared/SettingFailureCallerTests.cs`, `SettingLookupFailureTests.cs`, `SettingSaveFailureTests.cs`)

- `SettingFailureCallerTests` is S-4: the mute and XP-ignore lookups were changed to report a failure instead of
  throwing, so each caller has to handle it. As decided for S-4, with the ignore list unknown nobody gets XP, rather
  than everybody.
- The tests read the settings first, so they come from the cache once a table is broken.
- The spam filter records first because nothing would ever lift a mute role given without a record. It has recorded
  the sin and the mute in one transaction since spec 3.7, as `/Mute` does (spec 3.4).
- Lifting a mute takes the role off first (spec 3.4); the mute still ends at its end time, as before.
- `SettingLookupFailureTests` starts cold: the set-up read the Modules document, and a warm cache answers through an
  outage (spec 2.2).
- The unported command's gate, with module states never loaded and the table unreadable, used to say the module was
  disabled (KI-105).
- In the XP test, the rewards lookup is the last read, after the XP is saved. Its failure is logged before it returns.
- `WhileRewardsUnreadableAsync` stores an unparsable rewards document instead of breaking a table: every guild setting
  is a document in one table since spec 2.5, so breaking the table would break the settings read before the rewards
  too.
- In `SettingSaveFailureTests`, every guild setting, the collections included, is a document in `GuildSettings` (spec
  2.5), so that table's inserts are refused.

#### `SettingsCacheTests` (`Grimoire.IntegrationTests/Shared/SettingsCacheTests.cs`)

- In the auto-pardon test, the sin is no longer listed, only counted in the summary line (spec 3.6, OQ-3).

#### `SettingsServiceTests` (`Grimoire.IntegrationTests/Shared/SettingsServiceTests.cs`)

- The class is spec 3.1 in the real host; `/settings history` is C7's smoke test. The bridge and the effect sharing
  one cache is plan rule 2.

#### `StartupMigrationTests` (`Grimoire.IntegrationTests/Shared/StartupMigrationTests.cs`)

- The one chain is spec 2.0.
- EF reads the migration history before the table exists on a fresh database, and logs that as an error.
- Spec 2.0 proved on a copy of production that running Settings `Initial` straight after `ModelRedesign` copies the
  same data as the old order (the whole Grimoire chain first). A new migration id that moved `Initial` needs that check
  again.

#### `StartupOrderTests` (`Grimoire.IntegrationTests/Shared/StartupOrderTests.cs`)

- The test reads the order from `AddGrimoire` instead of running a slow migration.

#### `TelemetryWiringTests` (`Grimoire.IntegrationTests/Shared/Telemetry/TelemetryWiringTests.cs`)

- The class and its probe worker are spec 1.6, section 8; the HttpClient span nesting under the Discord span is spec
  1.6, section 4.
- The test uses the host's own pool, built by `AddGrimoire` as production does, so its name is checked too.
- Npgsql 11 traces the command, and a connect when the pool has to open one, under the statement's span. The guild log
  gate's settings read, still on EF, has its own Npgsql span directly under the item.
- In `NpgsqlsSpans_AreNeverRoots`, startup and the guild sync run unported EF queries with no Grimoire span around
  them.

#### `UserInfoCommandTests` (`Grimoire.IntegrationTests/Shared/UserInfoCommandTests.cs`)

- The User Log section makes the command throw (KI-23).
- Pardoned sins inside the auto-pardon window still count; A-14 checks whether that matches `/SinLog`.

## Part 9: Integration tests: harness, custom commands, leveling and logging

### Integration test infrastructure

#### `GrimoireCoreFactory` (`Grimoire.IntegrationTests/GrimoireCoreFactory.cs`)

- `GrimoireCoreFactory.DataSource` is one pool for every test bot on the fixture's database. Before the bot built its
  own data
  source (spec 1.3), every host shared Npgsql's process-wide pool for the connection string. A fresh pool per host
  makes each bot's startup open cold connections, which shifts its background timing.
- `GrimoireCoreFactory.InitializeAsync` gets its database from `TestPostgres`, a copy of the template that has both
  schemas through the one migration chain (spec 2.0). Integration tests run the whole bot, which also reads guild
  settings, so the settings schema must exist before Respawn takes its table snapshot, or the settings tables would
  never be reset between tests.
- `GrimoireCoreFactory.AgeUsernamesAsync` moves the startup sync's username rows back a minute, so a test's newer
  rows sort after them.
- Respawn ignores `__EFMigrationsHistory`: the bot checks for pending migrations at startup, and wiping the history
  would make it re-run them.

#### `TestPostgres` (`Grimoire.IntegrationTests/TestPostgres.cs`)

- Added by the integration test performance work (2026-12-13), with `TestCollections`. One container for the run,
  instead of one per collection fixture: copying a migrated template (`CREATE DATABASE … TEMPLATE`) takes well under
  a second, while each container would start and run the whole chain.
- Copies are made one at a time: Postgres refuses to copy a template while another session is connected to it. The
  server and template connections don't pool, so no idle connection to the template stays open.
- `max_connections` is raised to 500. Nine fixture databases each have the bot's data source plus the pools of the
  connection strings the tests open, and Npgsql keeps idle connections for five minutes.
- It is an assembly fixture only so the container is stopped when the run ends; fixtures reach it through its static
  `CreateDatabaseAsync`.

#### `TestCollections` (`Grimoire.IntegrationTests/TestCollections.cs`)

- Before 2026-12-13 every harness and database test was in one `"Test collection"`, so they ran one at a time: 9m 40s
  for the suite. Collections by area, each with its own database, run side by side (about 1m 40s).
- `Serial` runs alone, after the others. It holds the tests that measure real time (spam message spacing in
  `SpamEventsTests` and `SpamFilterTests`, the PluralKit token bucket and its "under a second" checks), which CPU
  load from the other collections would skew, and the tests whose bot adds commands (`unregisteredCommands`):
  DSharpPlus.Commands keeps its slash command map in a static field (DSP-11), so the last bot in the process to
  register replaces every other bot's map. Command ids are the same in every host (`FakeDiscordRest.StableCommandId`),
  so the shared commands still resolve, but a command only one bot added disappears from the map, and its
  interaction fails as `CommandNotFound`.

#### `TrackingEventDispatcher` (`Grimoire.IntegrationTests/TrackingEventDispatcher.cs`)

- DSharpPlus's `DefaultEventDispatcher` starts each event's handlers and drops the task, so nothing outside it can
  tell when they finish. This dispatcher does the same work and keeps the task.
- The marker event is how `SettleAsync` knows earlier payloads are dispatched: `DiscordClient` handles gateway
  payloads one at a time, in order, and passes an unknown event name to the dispatcher as `UnknownEventArgs`. When the
  marker arrives, every earlier payload's handlers have been started. The test host turns `LogUnknownEvents` off, so
  markers don't log a warning each.
- Commands are covered too: DSharpPlus.Commands runs a command inside its interaction or message handler.

#### `MigrationChain` (`Grimoire.IntegrationTests/MigrationChain.cs`)

- The chain is the one chain of spec 2.0 (C12). The runtime contexts have no migrations, so it is the only way a test
  database gets its schema.

#### `FakeAutocomplete` (`Grimoire.IntegrationTests/FakeAutocomplete.cs`)

- Autocomplete support is harness item H-12.
- The fake request carries an empty `resolved` object: Discord sends no resolved data with autocomplete, but
  DSharpPlus reads it without a null check.

#### `TestOutputSink` (`Grimoire.IntegrationTests/TestOutputSink.cs`)

- The sink replaces Serilog's console sink combined with `[assembly: CaptureConsole]`. That pair deadlocked when xunit
  ran with its JSON console reporter (the mode vstest and Stryker use): a log write held the console lock while
  waiting for xunit's logger lock, and xunit held its lock while waiting for the console (spec 0.4, section 2a).
- `TestOutputSink.Emit` swallows `InvalidOperationException`: it is thrown when the test has finished and its output
  can no longer be written to.

#### `HostBuilder.cs` (`Grimoire.IntegrationTests/HostBuilder.cs`)

- The file held only a commented-out `HostBuilder<T>` from before the fake-Discord harness (a `WebApplicationFactory`
  style host over Mediator and the old services). It was dead code and is removed; the file is now only its header.

#### `GrimoireTestBot` (`Grimoire.IntegrationTests/GrimoireTestBot.cs`)

- `unregisteredCommands` exists so the logic of command classes production forgot to register can still be tested.
  Each use should cite the known issue that tracks the missing registration.
- `GrimoireTestBot.StartAsync` configuration: a test can pass its own connection string, such as an empty database
  for the startup tests. `validImageExtensions` is read by `Attachments`, which the logs
  need; it has the same value as `appsettings.json`.
- The shared container's `NpgsqlDataSource` is registered as an instance, so disposing one test host leaves the pool
  open for the next.
- `configureHost` is for extra configuration or replaced services for one test, such as alert channels or a manual
  clock.
- The harness has two seams: DSharpPlus resolves its websocket transport (`ITransportService`) and its REST
  `HttpClient` from DI, and the host replaces both.
- Image downloads for log embeds go to a fake CDN (`FakeCdn`), so no test touches the real network.
- `MaximumConcurrentRestRequests` is raised to 1,000: the client-side REST throttle only slows startup's ~30 command
  registrations against a fake.
- Unregistered commands are added to the `CommandsExtension` before the client starts, because commands are built from
  the extension's list when the client starts; they join the real ones.
- `GrimoireTestBot.WaitUntilReadyAsync` waits for DSharpPlus's log line about the slash command mapping, because that
  line is the only signal that
  comes after the mapping is built.
- It also waits until every cached channel's `Guild` answers. Right after `GUILD_CREATE` a cached channel can lack its
  client, and `DiscordChannel.Guild` throws (DSP-4). With the collections running side by side, several bots start
  while the code is still being JIT-compiled, which is when that window is widest, and `LiveDiscordTests` failed with
  "Discord could not be reached" once.
- `GrimoireTestBot.SettleAsync` replaced the fixed "nothing happens" windows (2 s each, in about 170 tests) and the
  150–600 ms pauses between steps. A pass sends a marker through the gateway, waits for the handler runs dispatched
  before it, then waits until the host is idle: no open root span on this host's `ActivitySource` (guild-log posts and
  worker items run outside handlers), no guild-log post queued or being posted (`GuildLog.PendingCount`), and no REST
  request being answered. It repeats until a
  whole pass finds nothing running, so work that causes more events (a ban that sends `GUILD_BAN_ADD`) is followed.
- The span listener samples nothing (`ActivitySamplingResult.None`), so it changes no sampling decision; Grimoire's
  sampler already keeps every root span. It listens only to its own host's `ActivitySource`, so bots in other
  collections don't count.
- `GuildLog.PendingCount` was added for it: the queue's own count drops when the publisher takes a post, before
  the post's span opens, and under load a settle pass could fall in that gap (1 in about 200 tries of a ban followed by
  `SettleAsync`).
- `SettleAsync` needs a connected gateway: while the fake gateway holds a reconnect it times out, so
  `GatewayAndIssueTests` checks the first silent minute through `LiveGatewayHealthIO.SilentFor`.
- What `SettleAsync` can't see: the urgent alert queue (its post counts once the REST request starts), and work
  inside a command that keeps running, such as a paginator waiting for clicks. `PaginationTests` keeps a window for
  clicks on an open paginator.
- `GrimoireTestBot.SeedActiveMuteAsync` replaces the `SettingsModule.AddMute` bridge
  removed in spec 3.7. `GrimoireTestBot.MuteInForceAsync` uses the spec 3.4 production statement.
  `GrimoireTestBot.LockThreadAsync` records
  through `/Lock`'s production record (spec 3.5).
- `GrimoireTestBot.SendMessage` mints message ids from the current time because the bot dates a message by its
  snowflake, and the retention worker purges messages by that date.
- `GrimoireTestBot.SendSystemMessage` covers spec 3.7, Q14b: system messages
  carry the member as author.
- `GrimoireTestBot.SendMessageMentioning` fills the `mentions` array because DSharpPlus reads user mentions from that
  array, not from the
  content.
- A message from a webhook author (such as a PluralKit proxy) is sent with no `member`: webhook authors aren't
  members, so Discord sends none.
- `GrimoireTestBot.EventuallyAsync` exists because gateway events are handled in the background, so a
  test polls until the bot's write is visible.
- A slash interaction's member carries `permissions` resolved for the channel the command was run in, as Discord
  resolves both permission fields for that channel (harness item H-13).
- The interaction's `resolved.channels` collection is always sent, because DSharpPlus reads resolved channels without
  a null check.
- `GrimoireTestBot.ResponseMessageOf`, `ClickButton` and `ChooseInSelect` are harness item H-11.
- `FakeReply.WaitForAsync` waits for either an original-response edit or a follow-up after a deferral: an error replaces
  the
  deferred response with an ephemeral follow-up, which has its own visibility.
- Two XML docs were misplaced: the `_scheduledServices` summary sat on `SecondGuildIdOffset`, and the
  `MemberJoins` summary sat on `MemberJoinsWithInvite`. Both now sit on their members.

### Custom commands: integration tests

The custom command tests carry the case ids of the backlog's area 07 test plan (CC-xx). `CustomCommandSettingsTests`
is backlog A-29 and `CustomCommandUseTests` is A-30; the `*GapTests`, `TextTriggerTests` and
`CustomCommandAutocompleteTests` are backlog A-48, area 07 (sections A to I). Review decisions C-1 to C-8 and D-1 come
from the branch review (`docs/review/review-decisions.md`).

#### `CustomCommandAutocompleteTests` (`Grimoire.IntegrationTests/CustomCommands/CustomCommandAutocompleteTests.cs`)

- Backlog A-48, area 07 sections D and H.
- Cases: `NameChoices_WithNothingTyped_AreTheFirstFiveByName_WithPlaceholderHints` CC-100;
  `NameChoices_ForATypo_PutTheClosestNameFirst` CC-101 (matched by edit distance);
  `NameChoices_ForA300CharacterWord_StillAppear` CC-102; `NameChoices_LeaveOutAForgottenCommand` CC-34;
  `NameChoices_LeaveOutRestrictedCommands_TheMemberCannotRun` CC-103 (KI-86);
  `NameChoices_LeaveOutOtherGuildsCommands` CC-104.
- CC-51 and CC-52 (the `version` autocomplete) went with Revert: `VersionPickerTests` (labels, pages) and
  `CustomCommandSqlTests.VersionPage_NumbersFromTheOldest_NewestFirst_UpToAndCounted` cover the version menu.

#### `CommandEditorTests` (`Grimoire.IntegrationTests/CustomCommands/CommandEditorTests.cs`)

- Spec 3.17 Part B's smoke tests, driven through the modal, buttons and menus.
- Cases: `Learn_ANewName_ModalThenEditorThenSave_AndTheCommandWorks` CC-01, CC-09 (a deny role from the menu);
  `Learn_AnExistingName_OpensTheEditor_WhoseEditTextChangesIt` CC-11; `TheOwnerAndAnAdministrator_CanLearn` CC-23;
  `WithoutAModLog_SaveStillWorks` CC-25; `AMemberWithoutManageServer_IsRefusedOnTheEditor` CC-26;
  `History_PickAnOlderVersion_AndRestoreIt` CC-40, CC-50, CC-57; `History_EditAnOlderVersion_AndSaveIt` CC-60;
  `History_OfAnUnknownName_SaysSo` CC-41.
- Sections A and C of `docs/testing/07-custom-commands.md` were rewritten for the editor and the picker; the ids they
  kept point at the unit and SQL tests that replaced `CustomCommandLearnGapTests` (removed with Learn's options) and
  the History and Revert cases: `CommandDraftTests`, `EditorRouteTests`, `EditorSessionsTests`, `PickVersionTests`,
  `VersionPickerTests`, `InteractionBoundaryTests` and `CustomCommandSqlTests` (`Version`, `VersionPage`). CC-43 and
  CC-51 to CC-55 went with the paged History and Revert.

#### `CustomCommandManageGapTests` (`Grimoire.IntegrationTests/CustomCommands/CustomCommandManageGapTests.cs`)

- Backlog A-48, area 07 sections B to F.
- Cases: `Forget_ARestrictedCommand_RemovesItsRoles` CC-32; `Forget_ThenTheTextTrigger_PostsNothing` CC-34;
  `Forget_ANameWithASpace_IsAParseError` CC-35 (Forget's name goes through the name converter);
  `ManagingSubcommands_NeedManageGuild` CC-22, CC-36, CC-46; `EverySubcommand_NeedsTheModule` CC-24, CC-37, CC-46,
  CC-69, CC-82; `Stats_OfARestrictedCommand_AreHiddenFromMembersWhoCannotRunIt` CC-68
  (KI-86); `Leaderboard_OfARestrictedCommand_IsHiddenFromMembersWhoCannotRunIt` KI-86;
  `Leaderboard_OfAnUnusedCommand_SaysSo` CC-79.

#### `CustomCommandSettingsTests` (`Grimoire.IntegrationTests/CustomCommands/CustomCommandSettingsTests.cs`)

- Backlog A-29. Usage rows are seeded directly; recording them is covered by A-30 (`CustomCommandUseTests`).
- Cases: `History_OfAnUnknownCommand_SaysSo` CC-41;
  `Forget_DeletesEveryVersionAndItsUsage` CC-30; `Forget_AnUnknownCommand_SaysItWasAlreadyForgotten` CC-31;
  `Forget_IsLoggedWithTheBotsMention` CC-30; `Stats_CountsUsesByPeriod_AndListsTopUsers` CC-65;
  `Stats_ForAnUnusedCommand_ShowsZeros` CC-66; `Leaderboard_RanksCommands_OrUsersOfOneCommand` CC-75, CC-76;
  `Leaderboard_WithNoUsage_SaysSo` CC-77; `Learn_NeedsManageGuildAndTheModule` CC-22, CC-24;
  `Learn_WithABadName_SaysWhatIsWrong` CC-05 (review C-4); `Learn_RegistersTheNameLength` CC-14 (C-4);
  `Learn_RegistersOnlyTheName`; `Revert_IsNotRegistered`; `Forget_AnUnknownCommand_LogsNothing` CC-31 (C-8);
  `Stats_ForAnUnknownCommand_SaysSo` CC-67 (C-8); `Leaderboard_ForAnUnknownCommand_SaysItDoesNotExist` CC-78 (C-8);
  `Leaderboard_Footers_CountPastTheFifteenShown` CC-80 (C-8).
- Review C-4: Learn says what is wrong with a name, where it used to say only "Failed to parse name.", and the name
  became a plain string again, so Discord's client enforces its length. A bad colour is now one of the editor's
  problems (`CommandDraftTests`).
- Review C-8: Forget of a missing command changes nothing, so the mod log hears nothing; Stats of a never-created name
  says so, as History does, instead of showing zeros.

#### `CustomCommandUseTests` (`Grimoire.IntegrationTests/CustomCommands/CustomCommandUseTests.cs`)

- Backlog A-30.
- Cases: `SlashCommand_RepliesWithTheContent_AndRecordsTheUse` CC-85;
  `SlashCommand_FillsMentionAndMessage_AndLeavesEveryoneAsTyped` CC-88; `SlashCommand_AnEmbedCommand_RepliesWithAnEmbed`
  CC-86; `SlashCommand_Restricted_OnlyRunsForItsRoles` CC-92; `SlashCommand_ThatDoesNotExist_DeletesTheResponse` CC-93;
  `TextTrigger_PostsTheContent_AndRecordsTheUse` CC-110;
  `TextTrigger_FillsMentionFromTheFirstWord_AndMessageFromTheRest`
  CC-111; `TextTrigger_WithoutAMention_KeepsTheWholeMessage` CC-112 (C-8); `ALegacyCommandWithABlankColour_StillRuns`
  CC-115 (D-1); `TextTriggers_ThatShouldNotRun_PostNothing` CC-116; `TextTrigger_WhereTheBotCannotPost_IsReported`
  CC-117; `TextTrigger_ThatRendersEmpty_PostsNothing_AndRecordsNoUse` CC-118 (C-1, C-7);
  `SlashCommand_ThatRendersEmpty_DeletesTheResponse_AndRecordsNoUse` CC-94;
  `TextTrigger_WhereTheBotCannotPost_RecordsNoUse` CC-117 (C-7).
- D-1: `main` let a blank embed colour through. Stored data is trusted now, so such a row loads and the embed goes out
  with no colour, instead of the row throwing for every query that loads it.
- C-1: Discord refuses an empty message, and on `main` that error raised an urgent alert on every use of a command
  that rendered empty. C-7: nothing was sent, so no use counts.
- `CustomCommandUseTests.WaitForUsesAsync`: a use is recorded after the reply, so a test that ends on the reply must
  wait for it. Otherwise the write can land after the next test has reset the database.

#### `CustomCommandSlashGapTests` (`Grimoire.IntegrationTests/CustomCommands/CustomCommandSlashGapTests.cs`)

- Backlog A-48, area 07 section G, plus the ping behaviour decided in review C-3.
- Cases: `AnEmbedCommand_WithoutAColour_SendsNoColour` CC-87 (Discord's default colour shows);
  `ARoleAsTheMention_ShowsTheRole` and `TheEveryoneRoleAsTheMention_DoesNotPingEveryone` CC-89;
  `WithoutMentionOrMessage_ThePlaceholdersAreRemoved` CC-90; `EveryoneInTheContent_PingsNobody` CC-21 (slash path);
  `TheMentionedMember_IsPinged` CC-88 (C-3); `MentionsInTheMessage_AreLeftAsTyped_AndPingNobody` CC-91 (C-3: the
  sanitiser was removed, so the message is left as typed); `ALongReply_IsCutTo2000Characters` CC-95;
  `ANameWithASpace_IsAParseError` CC-96; `WithTheModuleDisabled_SaysSo` CC-97;
  `InAChannelTheBotCannotPostIn_TheReplyStillWorks` CC-98; `ACommandFromAnotherGuild_IsNotFound` CC-99.
- DSharpPlus writes the `allowed_mentions` ids as JSON numbers, not strings, so the tests compare them with
  `ToString()`.

#### `TextTriggerTests` (`Grimoire.IntegrationTests/CustomCommands/TextTriggerTests.cs`)

- Backlog A-48, area 07 section I.
- Cases: `ASpaceAfterTheBang_StillRuns` CC-120; `ADifferentlyCasedName_DoesNotRun` CC-121 (KI-87);
  `ANewlineAfterTheName_DoesNotRun` CC-122; `RepeatedSpaces_InTheMessage_Collapse` CC-123;
  `AnUnknownUserMention_StaysInTheMessage` CC-114; `AReplyMessage_Runs` CC-124; `APluralKitProxy_RunsTheCommandOnce`
  CC-125; `ANameStartingWithABang_IsTriggeredWithTwo` CC-20; `EveryoneInTheContent_PingsNobody` CC-21 (text path);
  `ARoleMention_FillsMention_AndPingsThatRole` and `EveryoneInTheMessage_IsLeftAsTyped_AndPingsNobody` CC-113 (C-3);
  `AnEmbedCommand_WithoutEmbedLinks_IsReported_NotRaised` CC-119 (KI-84); `Learn_OfABuiltInCommandName_IsRefused` and
  `ACustomCommandSavedUnderABuiltInName_DoesNotAnswer_TheBotCommandDoes` CC-126 (KI-85);
  `StatsAndForget_RunAsTextCommands` KI-85.
- CC-119: a refused empty message after Discord drops the embed should be reported like a channel the bot can't post
  in, not raised as an error on every use.
- CC-126: the bot's own commands run as text commands with the same `!` prefix, which is why Learn refuses a custom
  command named like one. The stored-under-a-built-in-name case covers rows saved before Learn refused them.
- In `ACustomCommandSavedUnderABuiltInName_DoesNotAnswer_TheBotCommandDoes`, the moderator sends `!leaderboard`: a
  member without Manage Messages gets no text reply outside the user command channel, as `/Leaderboard` would answer
  them privately. `!leaderboard` runs `/Leaderboard` with Top as its default option.
- KI-85: Learn and History are slash-only: they open a modal or a message with components, which text can't show.

### Leveling: integration tests

The leveling tests carry the case ids of the backlog's leveling test plan, `06-leveling.md` (LVL-xx). Review
decisions X-1 to X-12 and P-2 come from the branch review (`docs/review/review-decisions.md`).

#### `AwardReclaimTests` (`Grimoire.IntegrationTests/Leveling/AwardReclaimTests.cs`)

- Backlog A-47: the `/Award` and `/Reclaim` cases of `06-leveling.md` section H that `IgnoreAndAwardTests` doesn't
  cover.
- Cases: `Award_GrantsTheRewardOnlyOnTheNextEarnedMessage` LVL-141 and LVL-44 (from 10 XP, 100 more is level 5, and
  the next message's 5 XP stays on level 5); `Award_LevelUpIsAnnouncedOnTheNextEarnedMessage` LVL-141;
  `Award_TheMaximumTwice_AddsUp_AndLevelStillAnswers` LVL-143; `Award_HasNoRankCheck` LVL-144;
  `Award_ToAUserWhoLeft_IsRefused_AndNothingIsSaved` LVL-145; `Award_ToAnIgnoredMember_IsAccepted` LVL-146;
  `ReclaimAll_KeepsTheRewardRoles_AndTheLevelDropsToOne` LVL-153; `Reclaim_FromAUserWhoLeft_Works` LVL-154;
  `WithLevelingDisabled_IsRefused` LVL-156.
- `Award_LevelUpIsAnnouncedOnTheNextEarnedMessage` is skipped (KI-109). The test plan expects the next earned message
  to post the level-up too. It doesn't: the handler compares the level before and after that message's XP, and the
  award already moved the member to level 5, so a level reached through `/Award` is never announced.

#### `GainXpTests` (`Grimoire.IntegrationTests/Leveling/GainXpTests.cs`)

- Backlog A-25.
- Cases: `AMessage_EarnsXp_WithATimeout` LVL-01; `ASecondMessage_DuringTheTimeout_EarnsNothing` LVL-02;
  `Messages_ThatShouldNotCount_EarnNothing` LVL-05 (bot), LVL-08 (ignored member), LVL-09 (ignored role), LVL-10
  (ignored channel), LVL-13 (module off); `AnIgnoredChannel_DoesNotAffectOtherChannels` LVL-10;
  `CrossingALevel_PostsToTheLevelingLog` LVL-14; `StayingOnALevel_PostsNothing` LVL-15;
  `ReachingARewardLevel_GrantsTheRole_DmsTheMessage_AndLogsIt` LVL-30;
  `ARewardMessageWithBackslashes_IsSentAsWritten_ExceptForLineBreaks` LVL-30 (X-4);
  `ARewardForAHigherLevel_IsNotGrantedYet` LVL-31; `ARewardRoleTheBotCannotGrant_IsReported` and
  `ARewardRoleTheBotCannotGrant_IsNotLoggedAsEarned` LVL-37;
  `AMemberWithAManagedRole_StillEarnsTheReward` LVL-40 (X-1); `ARewardTheBotCannotGrant_DoesNotBlockTheOthers`
  LVL-39 (X-1); `AfterARestart_TheStoredCooldownStillHolds` (spec 3.14, Q18); `WithTheLevelUpLogOff_RewardsAreStillPosted`
  and `TheTwoLogs_PostToTheirOwnChannels` (the split logs, spec 3.14).
- LVL-41 and LVL-42, the lazy removal of rewards for deleted roles, went with spec 3.14: the delete event and the
  weekly scan remove them (spec 3.8c, 3.8d).
- X-4: only `\n` becomes a line break in a reward message. `Regex.Unescape`, used before, threw on `\o/` and lost the
  DM, and it stripped Markdown escapes.
- X-1: rewards are granted role by role. Granting the whole role list would include a managed role such as Server
  Booster, which DSharpPlus refuses.
- Spec 2.5: removing a reward for a deleted role is a new version of the rewards document, written by the bot. After
  one add and one removal the document is at version 2.

#### `IgnoreAndAwardTests` (`Grimoire.IntegrationTests/Leveling/IgnoreAndAwardTests.cs`)

- Backlog A-28.
- Cases: `IgnoreAdd_StopsXp_AndIsLogged` LVL-120; `IgnoreRemove_LetsXpThroughAgain` and
  `IgnoreRemove_SaysWhatIsNoLongerIgnored` LVL-124; `IgnoreAdd_OfAnIgnoredItem_SaysSo_AndSavesNothing`,
  `IgnoreAdd_WithSomeAlreadyIgnored_ReportsBoth` and `IgnoreRemove_OfAnItemNotIgnored_SaysSo_AndSavesNothing` review
  X-12; `IgnoreView_WithNothingIgnored_SaysSo` LVL-128; `IgnoreView_ListsChannelsRolesAndUsers` LVL-127;
  `IgnoreView_WithHundredsOfItems_IsSplitAcrossPages` LVL-130 (X-3); `Ignore_OffersAChannelOption` LVL-121;
  `Ignore_AChannel_CanBeAddedAndRemoved` LVL-121, LVL-125; `IgnoreAdd_WithNothingSelected_SaysSo` LVL-122;
  `IgnoreAdd_ByAMemberWithoutManageGuild_IsRefused` LVL-132 (Add only); `Award_AddsXp_AndIsLogged` LVL-140;
  `Reclaim_TakesXp_NeverMoreThanTheyHave` LVL-147 (Amount, 20), LVL-148 (Amount, 80), LVL-149 (All);
  `Reclaim_FromAMemberWithNoXp_SaysSo` LVL-152; `Reclaim_AnAmountOfZero_IsRejected` LVL-151;
  `AwardAndReclaim_NeedManageMessages` LVL-155.
- X-3: View lists one item per line so the paginator can split a long list across pages.
- `/Ignore` has a separate channel option because Discord's mentionable options only offer users and roles.
- Review P-2: a reclaim keeps who took the XP (`ReclaimedXp.ModeratorId`).

#### `IgnoreCommandTests` (`Grimoire.IntegrationTests/Leveling/IgnoreCommandTests.cs`)

- Backlog A-47: the `/Ignore` cases of `06-leveling.md` section G that `IgnoreAndAwardTests` doesn't cover.
- Cases: `AddAndRemove_NameTheirListTheSame` KI-82; `Add_SomeoneAlreadyIgnored_SaysSo_AndAddsNoRow` LVL-123 (X-12);
  `Remove_SomeoneNotIgnored_SaysSo_AndRecordsNothing` LVL-126 (X-12); `View_WithOnlyUsers_StillShowsTheEmptyHeadings`
  LVL-129; `WithLevelingDisabled_IsRefused` LVL-133.
- `TrackedRowsAsync` reads the XP exclusions document past the cache; the exclusions are a settings document since
  spec 2.5 (C14).

#### `LevelAndLeaderboardGapTests` (`Grimoire.IntegrationTests/Leveling/LevelAndLeaderboardGapTests.cs`)

- Backlog A-46: the `/Level` and `/Leaderboard` cases of `06-leveling.md` sections C and D that
  `LevelAndLeaderboardTests` doesn't cover.
- The leaderboard view is refreshed after seeding and around the reset because Respawn doesn't refresh materialized
  views.
- Cases: `Level_ForAUserWhoLeft_ShowsTheirXp_WithTheirUserProfile` LVL-56;
  `Level_WhenTheNearestRewardsRoleWasDeleted_ShowsTheNextReward` LVL-57 (skipped, KI-79: the nearest reward is picked
  before its role is looked up); `Leaderboard_Top_WithAUser_IgnoresTheUser` LVL-66;
  `Leaderboard_LeavesOutAMemberReclaimedToZero` LVL-71 (Q12b, spec 2.3).

#### `LevelAndLeaderboardTests` (`Grimoire.IntegrationTests/Leveling/LevelAndLeaderboardTests.cs`)

- Backlog A-26. The view is refreshed by the tests because Respawn doesn't refresh materialized views.
- Cases: `Level_WithNoXp_ShowsLevelOne` LVL-50; `Level_ShowsTheMembersXpAndProgress` LVL-51;
  `Level_ForAnotherUser_ShowsTheirXp` LVL-52; `Level_IsEphemeral_UnlessAModeratorOrInTheUserCommandChannel` LVL-54 and
  GEN-58 (member, no channel), GEN-57 (moderator), LVL-55 and GEN-56 (member, in the channel);
  `Level_ShowsTheNextRewardAndItsLevel` and `Level_ShowsTheNearestReward` LVL-53; `LevelingCommands_NeedTheModule`
  LVL-59 (level), LVL-74 (leaderboard); `Leaderboard_Top_RanksMembersByXp` LVL-60;
  `Leaderboard_User_ShowsTheMembersNeighbourhood` LVL-62; `Leaderboard_User_NearTheBottom_StillShowsFifteen` LVL-63
  (X-8); `Leaderboard_Me_WithNoXp_SaysNotFound` LVL-64; `Leaderboard_UserOptionWithoutAUser_IsRejected` LVL-65;
  `Leaderboard_PicksUpNewXp_AfterTheRefreshTask` LVL-69, LVL-70.

#### `LevelingCacheTests` (`Grimoire.IntegrationTests/Leveling/LevelingCacheTests.cs`)

- Backlog A-47: the leveling cross-checks of `06-leveling.md` section I.
- Cases: `ASettingChangedInTheDatabase_IsOnlySeenAfterARestart` LVL-170; `ASettingSetByCommand_AppliesToTheNextMessage`
  LVL-171; `ARewardAndAnIgnoreAddedByCommand_BothApplyAtOnce` LVL-172;
  `TurningTheModuleOffAndOn_KeepsTheTimeout_AndOthersEarnAgain` LVL-173.

#### `LevelingGuildIsolationTests` (`Grimoire.IntegrationTests/Leveling/LevelingGuildIsolationTests.cs`)

- Backlog A-47: the `06-leveling.md` sections F to H cases that need two guilds.
- Cases: `RewardsInB_DoNotShowInA` LVL-118; `AMemberIgnoredInA_StillEarnsInB` LVL-134; `ReclaimAllInA_OnlyCountsAsXp`
  LVL-157.

#### `LevelSettingsGapTests` (`Grimoire.IntegrationTests/Leveling/LevelSettingsGapTests.cs`)

- Backlog A-47: the `/LevelSettings` cases of `06-leveling.md` section E that `LevelSettingsTests` doesn't cover.
- Cases: `View_WithADeletedLogChannel_ShowsItsIdOrSaysItIsGone` LVL-82 (skipped, KI-78: View shows a blank
  `Log-Channel`); `Set_TheSameValueAgain_StillRepliesAndLogs` LVL-88; `Set_TextTime_GivesThatTimeout` LVL-89;
  `Set_Base_ChangesTheLevelCurve` LVL-90; `LogSet_CurrentChannel_UsesTheChannelItRanIn` LVL-92; `LogSet_Off_IsLogged`
  LVL-93; `LogSet_SelectChannel_WithoutAChannel_IsRefused` LVL-94; `LogSet_WhereTheBotCannotEmbedLinks_IsRefused`
  LVL-96 (every log is an embed, so Embed Links is required); `LogSet_ACategoryOrForum_IsRefused` LVL-97.

#### `LevelSettingsTests` (`Grimoire.IntegrationTests/Leveling/LevelSettingsTests.cs`)

- Backlog A-27.
- Cases: `View_ShowsTheModuleTimeoutAndLogChannel` and `View_ShowsTheNumbersPlainly` LVL-80;
  `Set_StoresTheValue_AndLogsIt` LVL-83 (TextTime, 10), LVL-84; `Set_OutOfRange_IsRejected_AndNothingChanges` LVL-85,
  LVL-86; `LogSet_StoresTheChannel_ViewShowsIt_AndOffClearsIt` LVL-81, LVL-91; `LogSet_WhereTheBotCannotSend_IsRefused`
  LVL-95; `LevelSettings_NeedManageGuild` LVL-98 (View only);
  `LevelSettings_WithLevelingDisabled_ViewShowsIt_AndChangesAreRefused` LVL-99, XC-72; `RewardLogSet_SetsTheRewardLog_AndLogsIt`
  (the split logs, spec 3.14).

#### `RewardCommandGapTests` (`Grimoire.IntegrationTests/Leveling/RewardCommandGapTests.cs`)

- Backlog A-47: the `/Rewards Add` cases of `06-leveling.md` section F that `RewardCommandsTests` doesn't cover.
- Cases: `Add_AtLevelZero_IsRefused` LVL-102 (Q41b, spec 2.5, OQ-3); `Add_WithABlankMessage_IsRefused` LVL-108.
- The lowest reward level is 1 because every member is at least level 1 (Q41b).
- DSharpPlus's failed parameter check for a level of 0 is logged by the command error handler, as for any
  out-of-range option, so `Add_AtLevelZero_IsRefused` doesn't assert an empty error log.

#### `RewardCommandsTests` (`Grimoire.IntegrationTests/Leveling/RewardCommandsTests.cs`)

- Backlog A-28.
- Cases: `Add_StoresTheReward_AndLogsIt` LVL-100; `Add_ForARoleThatIsAlreadyAReward_MovesIt_AndSaysSo`,
  `Add_WithANewMessage_AtTheSameLevel_SaysTheMessageChanged` and `Add_OfTheRewardAlreadySet_SaysSo_AndLogsNothing`
  LVL-101 (spec 2.5, UX change 1); `Add_ARoleAboveTheBot_IsRefused` LVL-103; `Add_ARoleLevelWithTheBot_IsRefused`
  LVL-104 (X-11); `Add_AManagedRole_IsRefused` LVL-105 (X-11); `View_ListsEveryReward` LVL-110;
  `Remove_DeletesTheReward_AndLogsIt` LVL-114; `Add_ByAMemberWithoutManageGuild_IsRefused` and
  `Remove_ByAMemberWithoutManageGuild_IsRefused` LVL-116; `Rewards_NeedTheModule` and `Remove_NeedsTheModule` LVL-117;
  `Level_DuringADiscordOutage_FailsInsteadOfShowingTheRewardAsMissing` LVL-58 (I-9);
  `View_ListsADeletedRoleByItsId` LVL-112 (X-10); `View_WithNoRewards_SaysSo` LVL-111 (X-10);
  `View_WithLongRewardMessages_IsPaged_WithEachMessageWhole` LVL-113 (X-10; a later page is a follow-up since spec 3.14); `Remove_OfARoleThatIsNotAReward_IsRefused`
  LVL-115 (X-7); `Add_AsText_KeepsTheWholeMessage` (KI-117).
- Review X-6: reward changes go to the mod log, not the leveling log, and say who made them.
- X-11: Discord needs the bot's top role strictly above a role to grant it, so a role level with the bot's is refused.
  A managed role can't be granted by anyone, so it can't be a reward.
- I-9: `/Level` used to show "None" during an outage, as if the next reward's role were deleted. Only "not found" means
  a role is gone; any other failure now fails the command, and it is reported.
- X-10: `/Rewards View` with long messages used to fail outright, and an empty list used to be a blank embed.

#### `RewardGrantTests` (`Grimoire.IntegrationTests/Leveling/RewardGrantTests.cs`)

- Backlog A-46: reward cases of `06-leveling.md` section B beyond `GainXpTests`, plus `@everyone` as a reward (KI-75)
  and the `/Rewards Add` checks LVL-106 and LVL-107.
- Cases: `TwoRewardsReachedAtOnce_AreBothGranted_AndLoggedInOneLine` LVL-32;
  `ARewardWithoutAMessage_IsGranted_WithoutADm`
  LVL-33; `ARewardForAMemberWithClosedDms_IsStillGranted_AndOnlyLoggedAsInformation` LVL-34;
  `ARewardTheMemberAlreadyHolds_IsNotGrantedOrLoggedAgain` LVL-35;
  `ARewardRoleRemovedByHand_IsGrantedAgain_OnTheNextGain`
  LVL-36; `ARewardWhileTheBotLacksManageRoles_IsReported` LVL-38;
  `ARewardReachedThroughAward_IsGrantedOnTheNextEarnedMessage` LVL-44; `AnEveryoneReward_DoesNotStopTheOtherRewards`
  LVL-43 (KI-75); `AddingEveryoneAsAReward_IsRefused` LVL-106 (KI-75);
  `AddingARewardWhileTheBotLacksManageRoles_IsRefused` LVL-107 (KI-76).
- LVL-43: the fake answers 400 code 50028 to an `@everyone` grant; Discord's exact answer isn't documented. Since spec
  3.14 a refused grant is a value, so the other rewards still go.
- In `ARewardRoleRemovedByHand_IsGrantedAgain_OnTheNextGain`, the amount is set to 1 so 15 to 16 XP stays on level 2:
  the grant then comes from the retry of missing rewards, not from a level-up. A manual clock moves past the cooldown,
  which is held in memory and in the stored rows.

#### `XpCompactionTests` (`Grimoire.IntegrationTests/Leveling/XpCompactionTests.cs`)

- Spec 3.14, section 8: one tick of `XpCompaction` folds a member's old earned rows and leaves every member's total
  and `/Level` as they were.

#### `XpGainGapTests` (`Grimoire.IntegrationTests/Leveling/XpGainGapTests.cs`)

- Backlog A-46: the XP gain cases of `06-leveling.md` section A that `GainXpTests` doesn't cover, including
  ignored channels with threads or categories (KI-73). LVL-03 and LVL-04, an ended cooldown, are `CooldownTests` and
  `XpSqlTests` since spec 3.14.
- Cases: `AReply_EarnsXp` LVL-06; `ASystemMessageOrASlashCommand_EarnsNothing` LVL-07;
  `AWebhookCopyOfAMessage_EarnsNothing_TheOriginalEarnsOnce` LVL-20 without PluralKit (A-50 covers the PluralKit
  lookup itself); `JumpingSeveralLevels_PostsOneLevelUp_ForTheNewLevel` LVL-16;
  `WithTheLevelingLogOff_ALevelUpIsPostedNowhere_ButTheXpIsSaved` LVL-17; `TwoMembers_EachEarnTheirOwnXp` LVL-18;
  `XpInOneGuild_IsSeparateFromAnother` LVL-21; `AThreadUnderAnIgnoredChannel_EarnsNothing` LVL-11 (X-12);
  `IgnoringACategory_IsRefusedOrWarned` LVL-131 and LVL-12 (skipped, KI-73).
- LVL-131: `/Ignore Add` currently accepts a category with the usual "now ignored" reply, but ignoring it does nothing
  for the channels in it. The fake guild has no channel inside a category, so LVL-12's XP check stays manual.
- `ASystemMessageOrASlashCommand_EarnsNothing` ends with an ordinary message that still earns, so the check isn't
  passing on a broken handler.
- `XpGainGapTests.DispatchMessage` exists because `GrimoireTestBot.SendMessage` can't send a message type or a reply.

### Logging: integration tests

The logging tests carry the case ids of the backlog's logging test plan, `docs/testing/05-logging.md` (LOG-xx), and of
the cross-cutting plan (XC-xx, GEN-xx, ALRT-xx). Review decisions L-1 to L-11, I-1 to I-16, R-1 and SH-2 come from the
branch review (`docs/review/review-decisions.md`).

#### `LogRetentionTests` (`Grimoire.IntegrationTests/Logging/LogRetentionTests.cs`)

- Backlog A-24; the log-post cases (LOG-180 to 183) were removed with the feature (spec 3.13).
- Cases: `SavedMessages_OlderThan31Days_AreDeleted` LOG-184; `UserHistory_IsTrimmedOnceADay` LOG-186 (L-10);
  `UserHistory_IsTrimmedToTheNewestThree` LOG-185. The statements' edges are in `Database/Dapper/RetentionSqlTests`.
- L-10: the history trim scans every member's history, which is why it runs on the first tick and then once a day, not
  every minute.
- In `UserHistory_IsTrimmedToTheNewestThree`, the startup sync's rows are the newest, so two of the five seeded rows
  survive.

#### `MessageDeleteAttributionTests` (`Grimoire.IntegrationTests/Logging/MessageDeleteAttributionTests.cs`)

- Backlog A-44, area 05 section G.
- Cases: `TwoDeletesByAModerator_AreBothAttributed` LOG-87; `ASelfDelete_AfterAModeratorsDelete_IsNotAttributed` LOG-88;
  `ASelfDelete_AfterAModeratorDeletedAnUnsavedMessage_IsNotAttributed` LOG-89 (skipped, KI-64: a moderator's delete of
  an unsaved message never moves the cached audit count, so the author's later self-delete is credited to the
  moderator); `WithoutViewAuditLog_TheDeleteIsLoggedUnattributed_AndReported` LOG-95.
- Discord updates the same audit entry for a second delete; the fake serves the options object it was given, so the
  test raises its count in place.

#### `MessageEventEdgeTests` (`Grimoire.IntegrationTests/Logging/MessageEventEdgeTests.cs`)

- Backlog A-44, area 05 sections E (saving), F (edits), G (deletes), H (bulk deletes), I (reactions) and L (what the
  cleanup purges).
- Cases: `AMessage_IsSaved_EvenWithNoLogChannelSet` LOG-60; `EachAttachment_IsSavedWithItsFullUrl` LOG-61;
  `AReply_IsSavedWithTheMessageItRepliesTo` LOG-62; `ASecondEdit_ShowsTheFirstEditAsBefore` LOG-71;
  `AnEditThatRemovesAllTheText_IsLogged` LOG-76 (skipped, KI-69); `ALinkPreviewBeingAdded_IsNotLogged` LOG-77;
  `WithTheEditLogOff_TheEditIsRecorded_ButNotPosted` LOG-78; `ADeletedReply_LinksTheMessageItRepliedTo` LOG-90;
  `ADeleteLogTheBotCannotPostIn_IsReported` LOG-100; `BulkDelete_CountsEveryMessagePurged` LOG-111 (skipped, KI-70);
  `BulkDelete_OfOnlyUnsavedMessages_PostsNothing` LOG-112; `BulkDelete_DumpListsTheAttachments` LOG-113;
  `WithTheBulkDeleteLogOff_TheDeletesAreRecorded_ButNotPosted` LOG-114; `ABulkDeleteLogThatDiscordRefuses_IsReported`
  LOG-115; `WithTheMessageLogOff_ABulkDeleteIsIgnored` LOG-116; `AUnicodeReaction_NextToACustomOne_IsASecondRow`
  LOG-121; `ClearingReactions_OnAMessageFromBeforeARestart_SoftDeletesThem` LOG-128;
  `OnlyMessageLogPosts_AreQueuedForPurge` LOG-187; `PurgingTheBotsLogPost_LogsNothing` LOG-188.
- LOG-115: the fake's 403 on the log channel stands in for a missing Attach Files.

#### `MessageLogEventsTests` (`Grimoire.IntegrationTests/Logging/MessageLogEventsTests.cs`)

- Backlog A-22. Attachments and PluralKit proxies are covered by A-34 (`PluralKitTests`).
- Cases: `Edit_IsRecorded_AndLoggedWithBeforeAndAfter` LOG-70; `Edits_TheLogDoesNotTrack_AreIgnored` LOG-73 (unlogged),
  LOG-74 (bot); `Edit_ThatOnlyChangesCase_IsIgnored` LOG-72; `Delete_IsRecorded_AndLoggedWithTheContent`
  LOG-85; `Delete_WithAttachments_ReuploadsTheImage_AndListsTheOtherFiles` LOG-91 (L-1);
  `Delete_OfALongMessageWithFourImages_FitsInOnePost` LOG-93 (I-6);
  `Delete_WithAnImageTooLargeToUpload_ListsIt_AndStillLogs`
  LOG-92 (I-6); `Delete_WithAnUpperCaseExtension_TreatsItAsAnImage` LOG-91 (I-16);
  `Delete_WithAnAttachmentStoredByNameOnly_StillLogs` LOG-91; `Delete_WithAnImage_WhosePostFails_IsNotPostedTwice`
  LOG-91b; `Edit_WithTheEditLogOff_LooksUpNoAvatar` LOG-94b (LOG-2, defect 17);
  `AfterALogPostTimesOut_LaterLogsAreStillPosted` I-1; `TheBotsOwnMessages_AreNotSaved` LOG-63 (bot, L-2);
  `Delete_OfAnUncachedPostByTheBot_IsIgnored` LOG-97 (L-2); `Delete_ByAModerator_IsAttributed` LOG-86 (KI-39);
  `DeletedByModeratorEntry_KeepsItsModerator` LOG-86 (KI-51); `Delete_OfAnUnloggedMessage_IsIgnored` LOG-96;
  `BulkDelete_IsRecorded_AndLoggedWithADump` and `BulkDelete_DumpNamesTheAuthors_InMessageOrder` LOG-110 (L-9);
  `Delete_WithTheDeleteLogOff_RecordsIt_ButDownloadsNothing` LOG-94 (L-7);
  `ALogChannelTheBotCannotPostIn_IsReportedToTheGuild` LOG-79, ALRT-49 (I-11);
  `ADeletedLogChannel_IsReportedToTheGuild` LOG-80, ALRT-48 (R-1); `AMessageThatCannotBeSaved_IsRaisedAsAnError` LOG-65
  (L-11); `WithTheMessageLogOff_EditsAndDeletesAreIgnored` LOG-101; `Delete_OfAnUncachedMessage_StillNamesTheAuthor`
  LOG-98, XC-119 (L-3); `Edit_ThatIsLong_SendsBeforeAndAfterInSeparatePosts` LOG-75 (L-5).
- I-6: each image embed used to carry a full copy of the text, so four images with about 1,500 characters passed
  Discord's 6,000-character cap on a message's embeds and lost the whole log. A file over the upload limit would make
  Discord refuse the whole post, which is why it is listed instead.
- `EmbedLength` counts what Discord counts toward the 6,000: title, description, field names and values, footer and
  author.
- Attachments stored by file name only are rows saved before full URLs were stored.
- A log post that gets a 5xx isn't retried (Q25, spec 1.4): the 5xx may come after Discord already posted it, and a
  retry would post it twice. This reverses I-7's retry, which also had to rewind the image uploads.
- LOG-2 (defect 17): the edit log is gated before the avatar lookup, so a disabled edit log costs no REST call.
- `AfterALogPostTimesOut_LaterLogsAreStillPosted` deletes one message at a time: delete handlers run concurrently, so
  either log could otherwise take the timeout.
- L-2: the bot stopped saving its own posts. A post saved before that, too old to be cached, is recognised by its
  stored author; otherwise each purged log post would be logged as deleted.
- KI-51: the moderator id of a deleted-by-moderator entry used to be mapped to a shadow property, so it was never saved.
- L-9: the dump names each author because it is a text file, where a raw mention means nothing.
- L-7: with the delete log off, nothing is downloaded for a log nobody sees.
- I-11: a log channel the bot can't post in is reported to the guild, not only written to the bot's own logs.
- R-1: a deleted log channel is reported so the guild can pick another.
- L-11: a failed save loses the message from the log, so it is raised as an error, not only written to the log file.

#### `MessageLogSettingsGapTests` (`Grimoire.IntegrationTests/Logging/MessageLogSettingsGapTests.cs`)

- Backlog A-43: the `/Log Message` cases of `05-logging.md` sections A to C that `MessageLogSettingsTests` doesn't
  cover, plus XC-73.
- Cases: `Set_ToTheSameChannelAgain_RepliesAndLogsAgain` LOG-05; `Set_OffWithAChannel_IgnoresTheChannel` LOG-07;
  `Set_ToACategory_IsRefused` LOG-08 (category); `Set_InOneGuild_LeavesTheOtherGuildsViewAtNone` LOG-13;
  `Set_Reply_UsesTheSettingsDisplayName` LOG-01 (skipped, KI-66); `Override_WithoutAChannel_AppliesToTheCurrentChannel`
  LOG-25; `Override_InheritWithNoOverride_RepliesRemoved_AndStoresNothing` LOG-27;
  `Override_Never_StillLogsEditsAndDeletesOfMessagesSavedBefore` LOG-28; `Override_NeedsManageGuildAndTheModule` LOG-29;
  `ViewOverrides_ListsNeverAndAlways_ButNotInherit` LOG-30; `ViewOverrides_WithNoOverrides_SaysSo` LOG-31 (skipped,
  KI-71); `ViewOverrides_LeavesOutDeletedChannels_ButKeepsTheirRows` LOG-32;
  `LogViews_WithTheirModulesOff_AreBothRefused`
  XC-73, LOG-19, LOG-50.
- LOG-32: the kept row of an override on a deleted channel is the other half of KI-71; the test pins it.
- XC-73: both Log Views being refused with their module off is open as KI-65, a decision; the test pins the current
  behaviour.
- `OverrideRowsAsync` reads the stored overrides document past the cache; the overrides are a settings document since
  spec 2.5 (C14).

#### `MessageLogSettingsTests` (`Grimoire.IntegrationTests/Logging/MessageLogSettingsTests.cs`)

- Backlog A-21.
- Cases: `View_OnAFreshGuild_ShowsNoLogChannels_Ephemerally` LOG-15; `Set_StoresTheChannel_LogsIt_AndViewShowsIt` LOG-01
  (DeleteLog), LOG-02 (BulkDeleteLog, EditLog), LOG-16; `Set_Off_ClearsTheChannel` LOG-04;
  `Set_CurrentChannel_UsesTheChannelTheCommandRanIn` LOG-03; `Set_WhereTheBotCannotSend_IsRefused` LOG-09;
  `Set_SelectChannelWithoutAChannel_IsRejected` LOG-06; `View_WithADeletedChannel_SaysSo` LOG-17;
  `NeverOverride_StopsLogging_AndInheritRestoresIt` LOG-20, LOG-21, LOG-22; `AlwaysOverrideOnAThread_WinsOverItsParent`
  LOG-23; `Override_IsLoggedToTheModLog` LOG-20; `Set_ToAForum_IsRefused` LOG-08 (L-11);
  `Set_WhereTheBotCannotAttachFiles_IsRefusedForTheDeleteLog_ButNotTheEditLog` LOG-10 (L-11);
  `LogMessage_NeedsManageGuildAndTheModule` LOG-11 and LOG-18 (permission), LOG-12 and LOG-19 (module), View only.
- L-11: the override log's title goes in the embed's author line, where Discord doesn't render mentions, so it names
  the moderator by name.
- The delete log needs Attach Files because it re-uploads images; every log needs Embed Links because every log is an
  embed.

#### `PluralKitBulkDeleteTests` (`Grimoire.IntegrationTests/Logging/PluralKitBulkDeleteTests.cs`)

- Backlog A-44, XC-45. `BulkDeletingProxies_NamesTheMemberBehindThem` is skipped (KI-104: the dump names proxies by the
  webhook id because it doesn't read `ProxiedMessageLink`).
- `ProxyAsync` waits 600 ms after each proxy. Its comment said the PluralKit rate limiter allows two lookups a second
  and refuses the rest; the live capability now queues lookups in a token bucket (5 a second), so the wait may be
  stale.

#### `PluralKitTests` (`Grimoire.IntegrationTests/Logging/PluralKitTests.cs`)

- Backlog A-34.
- Cases: `TheOriginalBeingReplacedByAProxy_IsLinked_NotLogged` XC-30, LOG-99;
  `AProxyOfADeletedMember_IsNotLoggedOrLinked`
  Q37; `DeletingTheProxy_IsLoggedWithTheOriginalAuthorAndSystem` XC-31, LOG-99;
  `AMessagePluralKitDoesNotKnow_IsLoggedAsUsual`
  XC-33; `EditingAProxy_ShowsTheOriginalAuthorsAvatar` XC-34, LOG-81 (L-11);
  `DeletingAnUnloggedMessage_AsksPluralKitNothing`
  XC-38, LOG-96 (L-8); `APluralKitFailure_StillLogsTheDelete` XC-35 (I-3); `ABurstOfDeletes_IsAllLogged` XC-36 (I-3,
  SH-2); `WithoutPluralKitConfigured_TheWarningIsLoggedOnce` XC-06 (I-15).
- Q37: PluralKit sends no system or member when the member was deleted.
- I-3: the PluralKit lookup is optional, so its failure must not cost the delete log.

#### `ReactionTests` (`Grimoire.IntegrationTests/Logging/ReactionTests.cs`)

- Cases: `ReactingToALoggedMessage_SavesTheReaction` LOG-120;
  `RemovingAReaction_SoftDeletesIt_AndReactingAgainRevivesIt` LOG-122;
  `RemovingAnEmojiForEveryone_SoftDeletesOnlyThatEmoji` LOG-123;
  `ClearingAllReactions_SoftDeletesEveryReactionOnTheMessage` LOG-124; `ReactingToAMessageTheLogNeverSaved_SavesNothing`
  LOG-125; `WithTheMessageLogOff_ReactionsAreIgnored` LOG-126, XC-77;
  `PurgingOldMessages_DeletesTheirReactions_RemovedOrNot` LOG-127.
- Handlers run concurrently in the background, so absence can only be checked over a window.

#### `UserLogEventGapTests` (`Grimoire.IntegrationTests/Logging/UserLogEventGapTests.cs`)

- Backlog A-45: sections J (join and leave) and K (nickname, username and avatar changes) of
  `docs/testing/05-logging.md`. The test names keep the case ids as prefixes (`LOG140_…`).
- Skipped: `LOG142_WithoutManageServer_AVanityGuildsJoin_IsAnUnknownInvite` (KI-67: the join log reads "Vanity Invite"
  whenever the guild has a vanity URL); both `LOG166_…` tests (KI-68: each guild's update writes its own username row,
  and a guild whose update arrives more than 2 seconds after the first logs nothing).
- The `Green`, `Yellow` and `Red` constants are `GrimoireColor.Green`, `Yellow` and `Red` as Discord receives them.
- The startup sync stores the invites and then the history; a join before then has no invites to match, so
  `StartAsync` waits for the history rows.
- A snowflake minted now dates an account to now (used for the new-account join).
- The username handler ignores history newer than two seconds, to skip the rows the startup sync just wrote, so the
  username tests wait 2.5 s first (also in `UserLogTests.UsernameChange_IsRecorded_AndLogged`).

#### `UserLogSettingsTests` (`Grimoire.IntegrationTests/Logging/UserLogSettingsTests.cs`)

- Backlog A-43: the `/Log User` cases of `05-logging.md` section D that `UserLogTests` doesn't cover.
- Cases: `Set_CurrentChannel_UsesTheChannelTheCommandRanIn` LOG-42; `Set_SelectChannelWithoutAChannel_IsRejected`
  LOG-43; `Set_WhereTheBotCannotSend_IsRefused` LOG-44;
  `Set_WithoutAttachFiles_IsRefusedForTheAvatarLog_ButNotTheNicknameLog` LOG-45 (the avatar log uploads images);
  `Set_ToACategory_IsRefused` LOG-46; `View_WithADeletedChannel_SaysSo` LOG-48; `Set_NeedsManageGuildAndTheModule`
  LOG-49,
  LOG-50; `Set_Reply_UsesTheSettingsDisplayName` LOG-40 (skipped, KI-66).

#### `UserLogTests` (`Grimoire.IntegrationTests/Logging/UserLogTests.cs`)

- Backlog A-23.
- Cases: `View_OnAFreshGuild_ShowsNoLogChannels` LOG-47; `Set_StoresTheChannel_AndOffClearsIt` LOG-40, LOG-41;
  `LogUser_NeedsManageGuildAndTheModule` LOG-49 (permission), LOG-50 (module), View only;
  `Join_IsLogged_WithTheInviteUnknown` LOG-142; `Leave_IsLogged_WithTheMembersRoles` LOG-145;
  `NicknameChange_IsRecorded_AndLogged` LOG-160; `FirstNickname_IsRecorded_AndLogged` LOG-161;
  `UsernameChange_IsRecorded_AndLogged` LOG-165; `AvatarChange_IsRecorded_AndLoggedWithTheNewImage` LOG-168;
  `AvatarChange_WithTheAvatarLogOff_IsRecorded_ButNotDownloaded` LOG-170 (L-7); `GuildAvatarChange_IsRecorded_AndLogged`
  LOG-169 (L-4); `AnUpdateRightAfterAFirstJoin_IsNotLoggedAsAChange` LOG-172 (L-6);
  `AnAvatarUpdate_WithNoStoredAvatar_IsNotLogged` LOG-171 (L-6); `Leave_OfAMemberWithManyRoles_IsStillLogged` LOG-146
  (L-11: the roles used to be lost with the log); `RoleChange_IsNotLoggedAsAnAvatarChange` LOG-164;
  `WithTheUserLogOff_NothingIsLogged` LOG-150, LOG-174.
