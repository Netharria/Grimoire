# Code notes

Code that has to be written a certain way for a reason the code itself can't show: a library or Discord quirk, a
trap, or something that looks wrong but isn't. Anything the XML docs or the code already say doesn't belong here, nor
does history. Entries name code as `Type.Member` with the file path, never line numbers. `DSP-` entries are in
[`upstream/dsharpplus.md`](upstream/dsharpplus.md). Where a note and the code disagree, the code wins: fix the note.

## Domain, data and settings

### Unions widen with `As()`

A union's cases are nested records named for what they are, so a factory on the union can't take its case's name
(`ModerationActor.Moderator` is the nested type). `As()` on the base, inherited by every case, widens without a cast and
without renaming the cases. `CodeShapeTests` parses the sources with `Microsoft.CodeAnalysis.CSharp` 5.9.0, which
reads `closed`.

### Times truncated to the microsecond

`StoredTime.Of` truncates to the microsecond, in UTC; `NewSin.At`, `PardonReasonHistory.Create`, the mute and lock
orders, `ModeratorCall.At` and the SQL modules' time parameters go through it. .NET keeps 100 ns ticks, which Postgres
rounds away, and these times are part of a key compared with what Postgres stored.

### `Errors` (`Grimoire.Domain/Errors.cs`)

- `Unavailable.From` builds the inner error with `Error.New(message, exception)`, not `Error.New(exception)`: the latter
  turns a `TimeoutException` or an `OperationCanceledException` into language-ext's own expected error and drops the
  exception.
- `ErrorCase`'s fixed codes exist only because `Expected` needs a code, and language-ext's `Is` and `@catch` compare
  codes.

### `InvariantViolationException` (`Grimoire.Domain/InvariantViolationException.cs`)

- Used instead of `System.Diagnostics.UnreachableException` so it can't be confused with one thrown by a library.

### `LinkedEnvIO` (`Grimoire/Functional/Effects/LinkedEnvIO.cs`)

- language-ext beta-78's `EnvIO.New(token: …)` isn't safe to dispose while the parent token cancels on another thread:
  the parent's `Cancel()` throws `ObjectDisposedException` (5,430 times in 20,000 runs of a stress test; it surfaced
  as a failed host shutdown).
- `LinkedEnvIO` owns the registration on the parent and disposes it first. `CancellationTokenRegistration.Dispose` waits
  for a callback already running, so nothing cancels the `EnvIO` after it is gone.

### `Create` and `FromDatabase` factories (`Grimoire.Domain`, `Grimoire.Settings/Domain/Values`)

- `FromDatabase` never revalidates: one stored row outside today's limits would otherwise break every query that loads
  it. `SettingsJson.RewardMessageConverter` reads through `FromDatabase` for the same reason.
- `CustomCommandContent.FromDatabase` reads content as stored: rerunning `Create` would unescape it again on every read.
- `CustomCommandContent.Create`: slash options can't hold a newline, so the two characters `\n` stand for one. Nothing
  else is unescaped, because a backslash is usually meant literally, as in `C:\temp`.
- `AttachmentUrl`, `AvatarUrl`, `InviteCode`, `InviteUrl` and `Username` have `FromDiscord` instead of `Create`: their
  values come only from Discord or a stored row, so there is nothing to validate.
- `AutoPardonWindow.FromDatabase` is read only from the moderation document's JSON, so the Dapper handler test skips
  it. A stored window of 0 or less reads as no setting.
- `MessageLogSql.History` reads a row with no content as dropped and a moderator delete with no moderator as a plain
  delete: `MessageHistory` has no check constraint to rule them out.
- Old `AttachmentUrl` rows hold only the file name, not a full signed URL.

### Channel rules (`Grimoire.Settings/Domain/Documents/ChannelRules.cs`)

- Every channel rule map stores `ChannelRule` by name ("Always", "Never"), in the XP exclusions, the message log and
  spam filter overrides alike. Renaming a case needs a data migration of all three documents.

### `ModerationDuration` (`Grimoire.Domain/ModerationDuration.cs`)

- The 1 to 36,500 day range keeps an end time computed from it from overflowing.

### Strongly-typed ids (`Grimoire.Domain/StronglyTypedIds.cs`)

- The ids implement `IComparable` so they can key language-ext's sorted `Map` and `Set`.
- `SinId` is `long`, not `ulong`, because its column is a `bigserial`: a `ulong` would silently truncate an id above
  `long.MaxValue` on a round trip.
- Snowflakes are stored as `bigint`. They stay below 2^63 until about 2084, so the cast keeps order and equality.

### `ReactionEmoji` (`Grimoire.Domain/Reaction.cs`)

- `Standard.Create` refuses a value starting with `<`: only custom emoji start with `<`, which keeps the stored form
  unambiguous.
- `Custom.Create` takes an `Option<EmojiName>`: `None` is a deleted emoji, whose name Discord leaves out. An empty name
  from Discord is still refused, not read as deleted.

### The EF model (`Grimoire.Migrations`)

- `Sin` and `ProxiedMessageLink` share a name with a domain type: the files that name them alias the model's class
  inside the namespace block.
- `EmbedCustomCommandConfiguration`: older rows may hold a blank colour, which reads as no colour (`DiscordColor` can't
  parse it).
- `XpHistoryConfiguration`: `ReclaimedXp.ModeratorId` shares the `AwarderId` column with `AwardedXp`; old reclaim rows
  stored the moderator there.
- `ModerationActorConverter.ToColumn` and `FromColumn` are separate methods because expression trees can't hold a
  switch.
- `SettingsRowConfigurations`: there is no check constraint on `Document`'s values, so a new kind of document needs no
  migration. The `EndTime` indexes are filtered to items in force, which includes Pending: a Pending item can expire
  too.
- A thread lock never retries; its retry columns exist so the three state tables read the same way, and so an Expired
  lock can record that its thread was deleted.
- EF maps the settings tables to row classes (`SettingsRows.cs`), not the domain records, because a state union isn't a
  column.

### `DapperTypeHandlers` (`Grimoire.Data/Dapper/DapperTypeHandlers.cs`)

- The handlers live in Grimoire.Data, not in the bot, because the domain's `FromDatabase` factories are internal and
  visible only to that project.
- Types deliberately left without a handler:
    - enums: Dapper sends their number and ignores handlers for them, so SQL takes `ToString()`;
    - `ModerationActor`: Dapper never hands a `NULL` to a class's handler, so it is read as `long?` through
      `DatabaseColumns.Actor` (a `NULL` is `System`);
    - arrays: handlers don't apply to elements, so `= ANY(@ids)` takes `DatabaseColumns.Ids`' `long[]`.
- `Register` runs once: Dapper's handler table is process-wide.
- `DateTimeOffsetHandler` exists because Npgsql refuses a `timestamptz` with a non-zero offset and reads one back as a
  UTC `DateTime`.
- `OptionHandler` sets the inner type on a `NULL` parameter so Postgres doesn't have to guess the type of a `NULL`.

### `LevelCurve` (`Grimoire.Settings/Domain/LevelCurve.cs`)

- `LevelAt` uses a binary search: counting up one level at a time would take billions of steps for a huge award and
  freeze the bot, and an estimate to skip ahead could land past the answer for a small Base and Modifier.
- Thresholds round half to even, so the flattest curve (Base 1, Modifier 1) has levels 2 to 52 sharing a threshold of
  1; `Reached` reports the highest of them.

### Settings documents (`Grimoire.Settings/Domain/Documents`)

- `DiagnosticsIgnoreList.Targets` and `XpExclusions.Targets` use `Enumerable.Select`, not `Set.Select`: the latter
  would build another sorted set, and targets have no order.
- `XpExclusions.ExcludesMessage` walks the parent chain bounded by the chain's size, so a loop in bad data can't spin.
- `RewardChange` is decided against the version the write replaced, so a reply can't be wrong after a race.
- `DocumentWrite.Plan` compares with `EqualityComparer<T>.Default`: on a generic `T`, `==` compares references, so
  every write would count as a change.
- `SettingsJson`:
    - `Parse` throws on a document that doesn't parse: reading it as defaults would quietly turn a guild's modules and
      logs off.
- `JsonConverters` (shared by `SettingsJson` and `IssueCheckJson`):
    - snowflakes are strings because JavaScript readers round numbers above 2^53;
    - the snowflake converter reads and writes property names too, so a snowflake can key a `Map`;
    - `Map` keeps its keys sorted and compares by value, so the same content always writes the same JSON and the
      "unchanged" check works.
- `Provenance.FromDatabase`: versions copied from the old tables have `SetBy` 0 and `SetAt` 0001-01-01; this is the only
  place those sentinels become `Copied`.

## The language-ext runtime (`Grimoire/Functional`)

### Boundaries (`Functional/Boundary`)

- `[ModuleGate]` is enforced by `CommandRunner`, not as a DSharpPlus check, so a failed settings lookup takes the
  boundary's outage path.
- `ModeratorCall.Of` checks the guild although `[RequireGuild]` makes the failure unreachable: it keeps each request's
  `Validate` total.
- `ActingMembers.ModeratorName` exists because the audit log shows a mention as a raw id.
- `CommandRunner.Execute` lifts the privacy function into the effect (`Pure(unit).Bind(...)`), and `CommandBoundary`
  lifts the input and the act, so a throw while building them is a defect inside the boundary, not an exception to
  DSharpPlus.
- `CommandBoundary` logs and alerts an outage or a defect before the reply, because the reply is the step most likely
  to fail.
- `ThreadLockGate` runs before the delivery is chosen: a text command from a member a thread lock applies to gets no
  reply or reaction (the lock already deletes the message), and a slash command replies privately. DSharpPlus's text
  processor isn't a step of `HandleMessage`, so the lock's own step can't stop the reply. A failed lock or permission
  lookup runs the command as usual: an outage there mustn't stop every command, and the lock still deletes the
  message. Channel locks aren't checked: a member they apply to can't post, so their commands never arrive.
- `[SlowAfter]` raises one command's slow-command limit (`Invocation.SlowAfterMs`): `/Diagnostics Check` and `Fix` read
  every channel and their slow alerts were noise. Past the longer limit they still alert, so a hang is reported.
- `Outcome.Classify`: some language-ext errors (`Errors.None` among them) iterate as nothing at all; they are still a
  defect.

### Retries

Only lookups and idempotent calls are retried. Never retried:

- anything that creates a message (a reply, a follow-up, a DM, `SendMessage`, uploads): past Discord's 3-second window
  a retried initial response or defer can't succeed, and a 502 may come after Discord already posted, so a retry posts
  twice;
- `Ban`, though Discord treats it as idempotent: a retry after a lost answer would mislead the moderator. `Unban`
  retried after one that went through gets a 404 "not banned", `Kick` "Unknown Member";
- database writes, transactions, streams and `Db<RT>.WriteReturning`: a retry after a commit whose answer was lost
  writes twice. `Sql` carries whether a statement only reads because the Dapper method can't say: an
  `INSERT … RETURNING` goes through `Query`.

`serialization_failure` and `deadlock_detected` aren't transient: they need a write or a serializable transaction,
which aren't retried.

### `LiveCommandIO` (`Functional/Capabilities/LiveCommandIO.cs`)

- `Refuse` deletes a deferred response before following up: a follow-up straight after a defer only edits the deferred
  response, which keeps the defer's visibility, so an ephemeral refusal would show publicly. A response already gone
  counts as deleted.
- The edit of an existing response and that delete are retried here, not in `Discord<RT>`, because only this class
  knows whether a reply creates the response or edits it. The edit builds its message on each attempt, so a file's
  stream is never reused.

### Capabilities (`Functional/Capabilities`)

- `LiveLogIO.Write` suppresses CA2254: the template is a constant at each call site and is passed through, not built.
- `IGuildIssueIO.Report` doesn't wait: no caller depends on the post, and the post needs settings and a Discord call.

### Effects (`Functional/Effects/Effects.cs`)

- `Effect.When` and `Effect.Unless` exist because a conditional in a query step is target-typed, which Rider reports as
  an ambiguous `SelectMany` although the compiler picks the `Eff` overload.
- `Effect.Require` exists because binding an `Option` directly in a `from` clause fails with language-ext's
  `Errors.None`, which the boundary treats as a defect.
- `Traverse` over `Eff` is applicative: it runs every item at once, with no limit, and fails with the first error.
  `TraverseM` runs them one after another. `Effect.InGroups` runs a few at a time, for Discord lookups over a list.
- `PluralKit<RT>.Ask`: the timeout cancels the call, so a capped lookup ends as `Cancelled` too. Only the run's own
  token means shutdown; anything else was the cap.

### `NpgsqlDatabaseIO.Transaction` (`Functional/Data/NpgsqlDatabaseIO.cs`)

- Begin, body, commit and dispose run inside one plain `async` method with `await using`, never through language-ext's
  `Bracket`, `Finally` or an IO step between opening and disposing. In beta-78 `Bracket` is `Use(x).Finally(Fin(x))`,
  and `IOFinal` skips the release twice over: `IOFinalAsync` runs it with `Final.RunAsync(envIO)` on the same `EnvIO`,
  which returns `FromCanceled` before running anything once that token is cancelled; and `IOFinal.Invoke` clears
  `finalShouldRun` before reading a completed task's result, so a use that fails at once skips it too.
  `Uninterruptible()` on the release doesn't help. A skipped release leaves the connection idle in a transaction,
  holding its locks, until collected (`TransactionCancellationTests` fail on the `Bracket` form).
- Begin also stays out of IO: the runner stops at the next step once the token is cancelled, which would lose a session
  just opened.
- The release only disposes the session: disposing an Npgsql transaction that wasn't committed rolls it back.
- A commit that succeeds just before cancellation can still report the run as cancelled; the transaction is committed.

### `DatabaseErrors` (`Functional/Data/DatabaseErrors.cs`)

- `Kind`: a `query_canceled` that isn't from the run's token is a statement timeout, and an
  `OperationCanceledException` that isn't from it means Npgsql gave up on its own.
- `DatabaseException` never holds row or parameter values or Postgres's `Detail`, which can hold row values.

### Discord (`Functional/Discord`)

- `MemberSnapshot.TopPositionOf` replaces `DiscordMember.Hierarchy`, which throws (DSP-10).
- `DiscordFailure.Message` never holds Discord's `errors` object, which can echo our content.
- A 403 on the guild lookup (`DiscordOperation.IsGuildLookup`) means the bot isn't in the guild. It gets no
  `BotRefusal`, so no guild issue goes to a guild the bot can't post in.
- Missing Access without a named permission means the bot can't see the channel, so the refusal names View Channel.
- `DiscordErrors.Defect` and `PluralKitProblem.Unexpected` put the description in the exception's own message:
  language-ext rethrows an exceptional error's exception while an effect runs and rebuilds the error from it, and only
  the message survives.
- `DiscordFailureKind.LibraryFault` is the `NullReferenceException` inside DSharpPlus's REST client (DSP-4).
- `LiveDiscordIO` resolves `DiscordClient` on first use: it depends on the error handler, so resolving it at
  construction would be a dependency cycle.
- `DeleteMessage`, `AddReaction`, `DeleteReaction` and `BulkDelete` call the bot's REST client by id: going through a
  `DiscordMessage` would fetch the message first when it isn't cached.
- `LiveDiscordIO.PermissionsIn` calls `GetPermissionsForMemberAsync` with the default `skipCache: false`, which
  computes from DSharpPlus's cache and makes no request: thread-lock enforcement asks for every message in a locked
  thread.
- Every audit-log reason goes through `AuditLogReason.Fit` in `LiveDiscordIO`: Discord takes at most 512 characters
  of `X-Audit-Log-Reason`, and DSharpPlus sends the header as given. Callers pass the full text; the sin and the mod
  log keep it.

### Reading DSharpPlus's cache directly (`Functional/Discord/LiveDiscordIO.cs`)

Live code calls DSharpPlus's API methods (`GetGuildAsync`, `GetChannelAsync`, `GetMemberAsync`), which answer from the
cache first. Reading the cache directly misses anything not cached, so each exception is listed here.

- `JoinedGuilds` (`Client.Guilds.Keys`): the mute and lock workers use it every few seconds to pick the servers the bot
  is in. DSharpPlus has no cache-first method for it, and Discord's paged list of the bot's servers would be a
  rate-limited request each tick. READY adds every server at once as an unavailable stub and `GUILD_CREATE` fills each
  in; a server the bot is removed from while connected leaves the list, one in an outage stays marked unavailable, and
  one removed while disconnected stays until a restart (DSP-12). So the list means "probably joined": the settings scan
  asks Discord (`ConfirmJoined`) before writing, and stranded items wait for an Unknown Guild.
- `GuildsDownloaded` is our own flag (`GuildDownloadHandler`): DSharpPlus keeps whether `GuildDownloadCompleted` fired
  private, and since READY fills the list with stubs, a non-empty `JoinedGuilds` doesn't mean the download finished.
  It's never cleared: a reconnect's servers are already cached.
- `Guild` (and so `GetLayout`) fails with `Unavailable` for a server that is still an unavailable stub: its empty
  channel and role lists would read as "everything deleted". `GetGuildAsync` returns the stub without asking Discord.
- `ConfirmJoined` calls `GetGuildAsync(guild, withCounts: true)`, which skips the cache: the question is whether the
  cache is stale.
- `Existence` reads Discord's codes instead of `Classify`: a plain `NotFound` can't tell Unknown Channel (10003) or
  Unknown Role (10011), which mean deleted, from Unknown Guild (10004), which means the scan stops for that server. A
  403 is `Hidden`, never deleted.
- `ModeratorCallRead<RT>` takes the invoker from `ctx.Member`, built from the interaction's or message's own payload.
  With the GuildMembers intent on, an interaction doesn't update the cached member (`DiscordClient.UpdateUser`), so
  `GetMemberAsync` could return older roles to the rank checks. The lookup is only the fallback.

### PluralKit (`Functional/PluralKit`)

- `LivePluralKitIO.Limits`: 5 a second is half PluralKit's published 10 for reads, since its docs don't say what the
  limit is per. One token every 200 ms with a burst of 2 keeps any second under 7; a bucket of 5 refilled 5 at a time
  would let 10 through when the refill lands mid-second.
- `AddPluralKit` reads its settings lazily from the built configuration: with a key missing the HttpClient's setup
  can't throw (`DisabledPluralKitIO` is used), and a source added after `AddGrimoire`, as the tests do, still counts.
- The client adds its `User-Agent` and `Authorization` headers without validation: a user agent the header parser
  dislikes would otherwise throw while the client is set up.

### `LiveSettingsIO` (`Functional/Settings/LiveSettingsIO.cs`)

- `Latest` reads the database, never the cache: a stale value must not be a write's base.
- `ReadCached` runs the load inside FusionCache's factory as a task, so its error is thrown as an `ErrorException` and
  turned back into the `Error` by `ToError`; that keeps a cold-cache outage `Unavailable`.
- The cache holds `StoredDocument<T>` so a read can tell an old version from a new one. FusionCache's stampede lock
  covers factories, not `SetAsync`, and stores whatever a factory returns: a load that read the database before a
  write and finished after the write's `Store` (or one cut short by the soft timeout that finished in the background)
  would overwrite the newer entry. `Store` records the version in `_newest` before caching; `ReadCached` expires and
  reloads an older entry, up to `ReadAttempts` reads. The record is per process, which is enough with one instance.

### Telemetry (`Functional/Telemetry`)

- `ExportHealth` listens to the OpenTelemetry SDK's EventSources: that's the only place it reports dropped data and
  failed exports. `OnEventWritten` checks its primary-constructor parameters for null because the listener can be
  called before they are set.
- `UrlRedaction`: Discord puts the interaction or webhook token in the URL path, which .NET doesn't redact (only query
  strings). A token is valid for 15 minutes, so it never leaves the process.
- The exporters use HTTP with protobuf so the path is the standard `/v1/traces` under the endpoint, which a reverse
  proxy can route.
- The Serilog OTLP sink suppresses instrumentation for its own requests.
- The gauges are registered once the host starts because their sources are singletons resolved on first use.
- A settings read opens a span only when it loads from the database; every read is counted on
  `grimoire.settings.reads` by document and cache outcome. A span per read was most of the spans recorded.
- Npgsql's meter is recorded but not its spans: each `db` span already names its statement.
- `LiveTelemetryIO` runs a span's body inside one async method because `Activity.Current` is an `AsyncLocal`.
- Ids go on tags as text: an exporter would send a `ulong` past `long`'s range as a double.
- An item's key goes in a tag, never the span name, so span names stay bounded.
- A feature tag-name constant that shares its name with an enum in the same class ends in `Tag`
  (`GuildIssueTelemetry.IssuePostTag`): without it the constant hides the enum inside that class.

### Workers (`Functional/Workers`)

- `EffectBackgroundService.RecordRun` reads the state and swaps it without a compare-and-swap loop: ticks run one at a
  time, so the two can't interleave with another tick.
- `Backoffs.Failed` caps the exponent at 20 so the shift can't overflow.

## Features: moderation

### Locks (`Features/Moderation/Lock`)

- `LockPermissions.Capture` keeps only the lock set's bits of @everyone's overwrite; every other bit stays as the
  server has it, and restoring puts back only those bits.
- A category gets both the text and voice sets because its overwrite reaches the voice channels synced to it. Voice
  and stage channels get the text set too, since they have a text chat (`LockPermissions.VoiceSet`);
  Send Thread Messages is left out because they have no threads.
- `LockPermissions.ModeratorCan` (and `LockChecks`' moderator check) exist because Discord checks the moderator only
  in the channel the command was run in: without it a moderator of one channel could lock any other. It is
  channel-level on purpose, so channel moderators may lock their own channels.
- `LockPermissions.BotLacks` is Discord's rule: "Only permissions your bot has in the guild or parent channel (if
  applicable) can be allowed/denied (unless your bot has a MANAGE_ROLES overwrite in the channel)", and an
  administrator bypasses overwrites. A thread needs Manage Messages because its lock deletes what's posted.
- `LockPermissions.ToBits` builds the stored bits from the flags, never by parsing `ToString()`. Every lock bit is
  below 63, so it fits a `bigint`.
- `BotOverwrite` allows, for the bot itself: Manage Roles (Discord's exception, so the bot may deny Connect and Speak
  without holding them); View Channel (it sees what it locks); Send Messages, Embed Links and Add Reactions (a lock's
  @everyone deny applies to the bot too); Manage Messages (threads take their parent's overwrites, so a thread lock
  can delete).
- `LockActions.Activate` and `MuteActions.Activate` swallow a failed state update: the overwrite or role is already
  on, so the failure must not undo it.
- `LockActions.Restore` skips a thread: a thread has no overwrite, so such a row is an old lock.

### Text arguments (`Lock/LockArgumentConverters.cs`, `DurationArgumentConverter.cs`, `TextArguments.cs`, `Leaderboard/LeaderboardArguments.cs`, `Awards/ReclaimArguments.cs`)

- DSharpPlus holds one command per name, consumes each word before its converter runs, and a converter can't hand a
  word back. So these converters never fail: each carries what it read, and the shell or the request's `Validate`
  refuses it with Grimoire's own message instead of DSharpPlus's parse error.
- `ChannelShape` matches only a mention, link or id, never a name: DSharpPlus's own channel converter matches names
  ignoring case, which would turn a reason starting with "spam" into a lock of #spam.
- A snowflake has 17 to 20 digits and a length at most 6, so a channel id and a duration can't be confused in text.
- `/Lock`'s `channel` parameter is a nullable `TrailingChannel?` because DSharpPlus passes null for an optional
  struct's default, which a plain struct can't take.
- `ChoiceArgument.Of` reads only `int` and `long` (a slash integer reaches a converter as a `long`), never
  `Convert.ToInt32`, which throws on other `IConvertible` values.
- `ChannelPick`'s text setting names are the enum members' names (`deletelog`): DSharpPlus registers its own
  `EnumConverter<T>` for every enum parameter, so a converter of ours can't take over an enum's text form.
- Sin ids register as integer options because Discord documents `min_value` for numbers only; on a string option it
  could refuse the whole registration.

### Mutes (`Features/Moderation/Mute`)

- `MuteRoles.Candidates` tries the mute's recorded role first, so a changed mute-role setting doesn't strand a mute's
  role.
- `MuteActions.Rethrow` fails at shutdown so a stopping bot doesn't record a false failure.
- `MuteSql.RecordUnlessInForce` reads first so the usual case (a mute in force) writes nothing and uses up no sin id;
  the insert's `ON CONFLICT` closes the race with a `/Mute` that commits in between.
- `MuteSql.InsertPendingUnlessInForce`'s `WHERE` must be `IX_Mutes_InForce`'s filter exactly, or Postgres can't infer
  the index for `ON CONFLICT`.
- `/Unmute` takes the role off before writing the record, so a refused role leaves the mute in force and the command
  can be run again.
- The mute and lock processors keep everything when no guild is joined: before the guild download the bot can reach
  nothing.

### Rank and moderation checks

- `ModerationRank`: the bot's own rank is checked first because Discord refuses the bot for the owner and anyone at
  or above its top role, and the bot's message is clearer. The mute role doesn't count towards the target's rank: it
  often sits high and shouldn't protect the muted.
- `InvokerRank` (`Features/Shared/InvokerRank.cs`): a setting that names a role the bot later gives out (a level
  reward, the mute role) checks the invoker with `InvokerRank.CanGive` as well as the bot. The bot gives the role on
  the invoker's behalf, so without it a member with Manage Server could give themselves any role below the bot,
  Administrator included. The rule is Discord's for giving a role by hand: the owner may choose any role; anyone else
  needs Manage Roles or Administrator, and the role must be below their highest role, since Administrator doesn't skip
  the hierarchy. A setting saved before the check isn't rechecked.
- `/Warn` is channel-level on purpose so channel-only moderators can warn: never add a guild-wide gate.
- No DM is tried for a bot: bots can't receive DMs from bots.
- The moderation DM goes before the reply, so the reply can say how it went.
- `ModerationEmbeds` shows reasons verbatim because an embed never pings.
- A failed `/Ban` or `/Unban` cancels its `BanHandoff` claim, so it can't be pinned on a later outside ban.
- `/Ban`, `/Unban` and `/Kick` ask the moderator for guild-wide Manage Messages, not Ban Members or Kick Members:
  the guild Grimoire was built for depends on moderators with Manage Messages banning. The bot still needs Ban or Kick
  Members.
- The ban or kick DM goes before the action, while the bot can still reach the member. When Discord then refuses,
  `ModerationErrors.AfterDirectMessage` adds to the reply that the member was already messaged. An outage or defect
  keeps the generic reply, which doesn't show the message; then it isn't known whether the action went through.
- `HandoffTable.Expect` drops entries older than 2 minutes, so a ban whose event never came isn't kept until a
  restart.
- `BanHandoff` exists because Discord's ban events name only the guild and the user, and every ban the bot makes looks
  like the bot's own in the audit log. `/Ban` and `/Unban` leave who asked, and the events take it.
- `BanHandoff`, `BotDeletions`, `ThreadLocks`, the spam tracker, the XP cooldown and `DeleteAttribution` hold per-guild
  state in memory. That relies on sharding putting a guild on one instance.
- `ModerationChecks` and the audit reasons: the audit log shows a mention as a raw id, so names and plain text go
  there (`ActingMembers.ModeratorName`, "/Purge by mod").
- `AutoPardonChange` checks the day count as a `long` before it becomes a `TimeSpan`, so a huge amount is "too long",
  never an overflow.

### Spam filter (`Features/Moderation/SpamFilter`)

- `CatchSpam` runs its setup checks before any write, so a setup problem records nothing, and deletes last, so a
  refused delete (the step most likely to fail) can't cost the DM or the log.
- `MessageFacts.ContentHash` uses `string.GetHashCode`, which is randomised per process; that's fine for state that
  dies with the process.
- `SpamScore.AttachmentPoints` is flat because Discord groups several images into one gallery.
- The points are never in a cache: `HybridCache` may hand back a copy, which would silently reset every member.
  `Atom.Swap` retries the function on a race, so two messages from one member handled at once both count and only one
  gets the verdict.
- `SpamEscalation.Length` caps above 10 counted mutes: shifting further would overflow.
- `SpamFilterOverrideRequest.Validate` checks the channel's own guild because a text command can name another guild's
  channel, and `guild.Channels` holds no threads.

### Diagnostics and Fix (`Moderation/Diagnostics`, `Shared/Diagnostics`)

What Discord allows, checked on real Discord: a bot can't allow Manage Roles in an overwrite that doesn't already (D-1);
once a person grants it (Manage Permissions), it may write any bit there (D-2); without that, only bits it holds
in the server or through its role's allow on the category (D-3); nothing on a voice or stage channel without Connect
(D-4); and a write replaces the overwrite whole, so leaving Manage Roles out takes a person's grant away (D-5).
`BotWrites.CanWrite` is that rule, and `BotOverwrite.Merge` keeps every bit the overwrite allowed.

- An API edit of a category changes only the category; only Discord's client keeps synced channels in step. So a
  synced channel is fixed at its category and every channel synced with it, and a refused category stops its group
  (writing its synced channels alone would unsync them).
- `FixPlan` merges every change to one overwrite into one edit: two writes to it in one run would race their own reads.
- Categories are planned first, against the layout as their edits leave it, because the bot's category overwrite adds
  to what it may write in its channels (D-3).
- Fix checks again from what it wrote (`GuildLayout.Apply`), not a second `GetLayout`: its writes reach the cache only
  with Discord's `CHANNEL_UPDATE`.
- `CreateMuteRole` runs Fix at once with `layout.WithRole(role)`: Discord's answer is the role, so nothing waits for
  the gateway.
- `SyncGroups` compares overwrites as hash sets: language-ext's `Set` is ordered and overwrites have no order.
- The checks leave out bot-managed roles (nobody is muted or locked out through one) and Administrator roles
  (Administrator ignores overwrites); the bot checks are skipped for an Administrator bot.
- The ignore list's files are in `Shared/Diagnostics` because DSharpPlus registers `/Diagnostics Ignore` only as a
  class nested in `DiagnosticsCommands`, and a partial class can't span namespaces.
- `FakeGuild.OverwriteRefusal` checks only the bits a write changes. Real Discord wasn't checked for a write that
  carries an unchanged bit the bot doesn't hold.
- The attached files name members from the history tables (`MemberNames<RT>`), not Discord: one read per report, and
  it names members who left. The ids read are every member overwrite in the layout and the ignored members, so the
  read happens before the modules scan. A failed read shows ids instead of failing Check or Fix, which run most when
  something else is wrong. The embeds keep mentions, which Discord already shows as names.
- A channel's line in the file lists only the bits an edit adds (`PlannedEdit.Allowed`/`Denied`), in Discord's bit
  order. An edit that serves several purposes shows its whole change under each, since `FixPlan` merges the bits
  before writing. Synced channels with the category's change are folded into one line under it.
- A leak lists the target's own allow within the blocked set (`Allowed & set`): a lock denies only on @everyone, and a
  role's or member's channel allow beats both that and the mute role's deny, so the allow is always the cause.
- `AdminOnlyChannels` only lists; the checks still run in those channels. It judges each role on its own (with
  @everyone): role allows beat role denies, which beat @everyone's overwrite, which beats server permissions, so a member
  with several roles sees a channel only if one of them alone would. Any member overwrite allowing View Channel counts
  except the bot's: an overwrite holds only an id, so whether that member is an admin isn't known. Ignored roles and
  the mute role count as everyone else.
- By-hand steps come from `ManualSteps` (click paths with no final period, so callers join them), naming the bot's role
  through `TextStyle.MyRole`. Channel settings call Manage Roles "Manage Permissions" (`PermissionNames.InChannel`), so
  the channel steps use that name. Guild issue texts use the plain Markdown style: they're kept as text and posted
  later, without a layout, so they say "my role".

## Features: other modules

### Namespaces and folder names

A folder or type named like a namespace segment hides a type elsewhere, so some are named oddly on purpose:
`Moderation/ModSettings` (a `Moderation.Settings` namespace hides `Grimoire.Settings`), `Leveling/MemberLevel` (a
`Level` namespace hides the `Level` type), `Cleanup` in `Shared/SettingsCleanup` (a `SettingsCleanup` class would
resolve to the namespace), and `MentionText` (DSharpPlus has `DSharpPlus.Entities.Mentions`).

In the `…Moderation.Mute` namespaces (`Features/Moderation/Mute`, its unit tests), `using Mute = Domain.Mute;` sits
inside the namespace, wrapped in `#pragma warning disable IDE0065`: outside it, the enclosing `Mute` namespace wins over
the alias and every `Mute` is a namespace (CS0118). Every other using goes outside.

### Layout exceptions

- Static fields, initialized properties and constructors keep their place when a file is put in call-tree order:
  static initializers run in the order they are written.
- A worker's wording and pure helpers are in a class named after its core (`MuteProcessing`, `LockProcessing`),
  because the service class already has the file's name. The Sins command shells end in `Command` (`SinLogCommand`)
  for the same reason: the action's pure class has the action's name.
- `ModerationDiagnostics.ModuleSection` isn't `Module`: a member named `Module` hides the `Module` enum in that class.
- `GuildIssue` stays in `Shared/GuildIssues`, not beside `IGuildIssueIO` in `Functional/Capabilities`:
  `IssueCheck.SetAgain` holds a settings-cleanup `RemovedSetting`, and moving the check would put feature types in
  the runtime layer.

### Module gates

`/ModSettings View`, `/LevelSettings View` and `/UserInfo` have no module gate: the views report whether the module is
on, and `/UserInfo` checks each part's module before asking it for its fields.

### Custom commands (`Features/CustomCommands`)

- `/Commands Learn` refuses a built-in command name, and `RunTextCommand` doesn't answer for a stored one: the bot's
  own commands run as text commands with the same `!` prefix. `IsBuiltInCommandName` ignores case because text
  commands match names whatever their case. A text alias added to a bot command must be added there too.
- `/Commands Learn` takes the name as a string, not through the name converter, so the user hears what's wrong with
  it: the converter only says it failed.
- Learn and History are slash-only: they open a modal or a component message, and Discord accepts a modal only as an
  interaction's first response, so they run through `CommandRunner.Open`, which never defers.
- Stats, Leaderboard and the name autocomplete treat a command the member can't run as missing, so its name isn't
  given away.
- `CommandCatalog` counts each server's writes and reloads a catalog loaded before the newest count, for the same race
  as `LiveSettingsIO`'s.
- The version menu pages by number from the oldest, so a page's bounds stay put while newer versions are saved; 23 a
  page leave room for "Newer" and "Older" in Discord's 25.
- `TextCut.To` steps back one character when the cut splits a surrogate pair. Empty is its own case
  because Discord refuses an empty message. The `@everyone` role is written "@ everyone" so it never pings.
- `RunTextCommand` takes the first word as `%Mention` only when it's in the message's own resolved mentions (both
  `<@id>` and `<@!id>`), so no lookup is made.
- A role target pings only when `CommandPing<RT>.Checked` allows it: the role is mentionable, or the invoker has
  Mention Everyone or Administrator in the channel. Otherwise the bot, which often holds Mention Everyone, would ping a
  role the member couldn't. The role is still written into the message, so it shows by name. A failed lookup leaves it
  unpinged and never fails the use.
- Without Embed Links, Discord drops the embed and refuses the then-empty message with 400 (50006), which arrives as
  `Invalid`: for an embed that's the `CannotEmbedInChannel` issue.
- `RunSlashCommand` reads the invoker's permissions through `Discord<RT>.PermissionsIn`: the interaction's are
  guild-wide.
- In a custom command's content and a reward message, `\n` stands for a newline because slash options can't hold one.
  Nothing else is unescaped: a backslash is often meant (`C:\temp`, `\o/`) or escapes Markdown, and `Regex.Unescape`
  threw on `\o/`.

### Leveling (`Features/Leveling`)

- `EarnXp` awards nothing if the exclusions can't be read: XP given to an excluded member can't be taken back cleanly.
- The level is worked out from the total `XpSql.Earn` returns, not a second read, so two gains at once can't both
  announce the same level.
- `XpSql.Fold` inserts the sum at the newest deleted row's time, which keeps the row inside the folded range, so the
  next fold takes it in. Awards, reclaims and migrated XP are never folded: they carry who and why.
- `CompactXp` reads the totals, folds and reads them again in one `RepeatableRead` transaction: at `ReadCommitted` an
  earn committed between the reads would show as a mismatch.
- `XpSql.Reclaim`'s `ReclaimLock` is the two-key form of `pg_advisory_xact_lock` (class 3150 and a hash of the guild
  and member), a separate key space from `UserLogSql`'s one-key per-user lock. Nothing else may take advisory locks
  keyed by a user id.
- `GrantRewards` grants one role at a time: replacing the whole role list fails if the member has a managed role such
  as Server Booster, undoes changes the cache hasn't seen, and lets one role the bot can't grant block the rest.
- `/Rewards Add` refuses a role level with the bot's top role: Discord needs the bot's top role strictly above a role
  to grant it.
- `LeaderboardSql.Page` casts `TotalXp` to `bigint`: it's `numeric` in the view (a `sum` of `bigint`).
- `idx_leaderboard_view_guild_user` must stay: `REFRESH MATERIALIZED VIEW CONCURRENTLY` needs a unique index.
- The leaderboard's refresh time is the one row of `LeaderboardRefresh`, written by the refresh, not a column of the
  view: a `now()` column changed every row, so each concurrent refresh rewrote the whole view.

### Message logging (`Features/Logging/MessageLogging`)

- The `message_log` step runs before the thread lock's or spam filter's delete, which decide first and delete after
  it, so the delete log finds the row.
- The bot's own messages aren't saved: they are mostly logs, so their purge would be logged as a delete, and that log
  purged and logged in turn, forever. `LogDelete` also checks the stored author because old rows of the bot's posts are
  too old to be cached.
- `SaveMessage` writes the message, its `Created` row and attachments in one statement: a replay after a resume
  conflicts and writes nothing, and the foreign keys hold because Postgres checks them at the statement's end.
- `MessageLogSql`'s history is four parallel arrays, not `jsonb`, so the typed values need no JSON converters. Npgsql
  reports an array column as `System.Array`, which Dapper's constructor match requires, so `StoredRow` declares them
  as `Array`.
- An edit's row is keyed by Discord's `edited_timestamp`, so a replayed edit writes nothing. The shell drops an update
  without `edited_timestamp`: Discord sends one for a link preview, a pin or a flag.
- Discord caps a message's embeds at 10 and 6,000 characters together: a long edit is two posts (the embed copy is
  taken before either field is added), only the first attachment embed carries the text, and the reactions field
  takes only the room left.
- A reaction add's conflict update applies only to a removed row: a gateway resume can replay an old add, and moving
  `ReactedAt` would make its later removal look quick.
- Discord's reaction remove event names whose reaction went, not who removed it, and the audit log doesn't record
  reaction removals, so the log never says the member removed it.
- The bot's reaction removals are announced (`ExpectReaction`) before the write, so the announcement never lingers when
  the write finds nothing.
- The reaction clear event's guild is the payload's `guild_id` (`args.Guild`), not the cached channel's.
- A super reaction and a normal one with the same emoji are one row: DSharpPlus doesn't expose `burst` (DSP-16).
- Bots' reactions aren't recorded: many add a "working" reaction and remove it when done. Only the add says whether
  the reactor is a bot.
- `DeleteAttribution`: Discord merges a moderator's deletes of one author's messages in one channel into one audit
  entry and raises its count, so an entry is a pool of units and each delete claims one atomically. A delete of a
  message the log never saved still uses up its unit. A bulk delete claims the matching bulk entry whole; `/Purge`
  announces its batches instead (`BotDeletions<RT>.TakeAny`), so its own audit entry is left unclaimed.
- `LiveDiscordIO.RecentDeletes` drops repeated entry ids: DSharpPlus pages until it has the limit (DSP-14).
- `BulkDump` puts an edited message's earlier versions in a `<details>` section, each in a code block, so a version
  holding `</details>` or a fence can't close it; the blank lines around the summary let the code blocks render.
  Over Discord's 10 MiB upload limit, earlier versions are dropped, longest histories first.
- The bulk delete file name is UTC without commas or colons, which some systems refuse.
- `Override` keeps mentions out of the embed title: the title is the author line, where Discord doesn't render them.
- `LogRetention` purges at most 5,000 messages a tick, oldest first, so a backlog is cleared over a few ticks. The trim
  never deletes a member's newest row, which `UserLogSql.Record` compares against.

### Attachments (`Features/Logging/Attachments.cs`)

- A file over the unboosted upload limit isn't attached: Discord would refuse the whole post.
- Images are downloaded whole into memory while the signed URL is fresh; the download stops one buffer past the
  limit, so a body sent without a length can't fill memory.
- Files are added with `AddFileOptions.ResetStream` so the stream is reset after sending.
- `AttachmentRef.Parse` takes the name from the URL's path, leaving out the signed query. A failed download is logged
  by host and file name, never the URL, whose query is a signature.
- `AttachmentRef.Parse` fetches only https URLs on `AttachmentRef.DiscordHosts` (`cdn.discordapp.com`,
  `media.discordapp.net`); any other URL is shown by name and never requested. Add a host there if Discord serves
  attachments from a new one.
- `DiscordEmbedBuilderExtensions` drops a chunk that is only whitespace: a regex split keeps the whitespace it split
  on, and an empty field after trimming makes `AddField` throw and lose the log.

### User logging and invites (`Features/Logging/UserLogging`)

- `KnownProfiles` moves an entry only after its write commits, through a compare-and-set `Claim`: of two events
  carrying the same change (one per guild), only the one whose claim succeeds posts. `Fill` adds only missing entries:
  the sync's members are a snapshot, and an update that arrived meanwhile is newer.
- The startup sync reads members from DSharpPlus's cache directly: the guild download has just filled it, and a REST
  listing costs a request per thousand members per guild at every start.
- `UserLogSql.Record` writes under a per-user `pg_advisory_xact_lock` keyed by the user id, so two guilds' events for
  one username change write one row. `RecordMany` takes no lock; at worst it repeats a history row.
- `UsernameBackfill` pages by user id after a cursor, so an id Discord doesn't know (404) is skipped rather than read
  again in a loop.
- Avatars compare by `AvatarKey`: old rows store `?size=128` URLs and new ones `?size=1024`, for the same image.
- A `null` display name row means "no nickname" in old data; it's brought up to date quietly.
- About 45 role mentions pass a field's 1,024 characters, so a leave's roles are split across fields.
- Invites (`InviteTracking`):
    - each listing replaces the guild's state, so drift heals at the next logged join; a listing never moves a count
      back (two joins at once can swap their listings);
    - a guild the bot can't list is untracked, not tracked empty, so its first listing blames no invite;
    - a listing can show more uses than its join (joins at the same moment); the extra are kept as `LeftoverJoins`
      for the window;
    - a used-up limited invite vanishes from the listing, so its count is the stored one plus this join;
    - deletes never read the audit log: Discord sends the same `INVITE_DELETE` for a revoke, an expiry and a used-up
      invite. A deleted invite stays a candidate for 30 s (`InviteTracking.Window`), long enough for its join;
    - `GetInvites` checks Manage Server before any request, so no guild issue goes to a server that never granted it.

### Alerts, issues and the gateway (`Features/Shared`)

- `AlertKey`'s hash input (`Type|Discriminator|Exception|frame`) must not change: open rows merge by it.
  `AlertSettings` keeps `channelId` as the urgent channel's key for existing deployments.
- Warnings never queue: `LiveAlertIO.Send` merges them into the in-memory `WarningBatch` at once, so a stuck urgent
  post can't hold them up. A full urgent queue drops rather than waits: callers must never wait on alerting.
- `UrgentAlertPoster` never raises an alert or guild issue about its own channel: that alert would queue behind itself.
- Urgent alerts are posted with no allowed mentions: their text carries error messages and issue summaries, which
  can hold names from a server.
- `WarningReports` runs the flush and the report as two items of one worker, flush first, so nothing writes the rows
  between the report's read and its mark. Whether today's report went out is read from the rows, so a restart doesn't
  post twice.
- `WarningReportFormatter` keeps the report within 4,096 characters: DSharpPlus throws above it.
- DSharpPlus never raises the disconnect, zombie or resume events (DSP-2), so the gateway's health comes from
  `TimedTransport`, which decorates `ITransportService` and stamps every frame. `AddTimedTransport` re-registers the
  last `ITransportService`, so it must run after anything that replaces the transport.
- A gap is reported ten seconds after it ends, so a following `SessionCreated` decides between "resumed" and "new
  session".
- `GuildStatus` counts `JoinedGuilds`: DSharpPlus removes a guild before raising `GuildDeleted`. It picks the phrase
  from the clock, so a join or leave between rotations keeps the phrase the rotation worker is showing.
- `ReportIssue` posts the issue itself, not through the guild log queue, so the daily throttle is taken only when the
  post went out. A deleted or refused mod log is recorded as its own issue without a post, and never again when the
  issue reported was that one, so the report can't loop.
- `LiveGuildIssueIO` resolves `GrimoireEnv` lazily: `GrimoireEnv` holds `IGuildIssueIO`, so taking it at construction
  would be a cycle.
- `GuildIssueSql.Record` isn't retried: it counts, so a retry after a lost answer would count twice.
- `LogChannelCannotPost` lists everything the log needs: Discord's 403 doesn't say which bit was missing.
- Embed footers show no markdown, so the issue footer names the commands without backticks.
- `IssueCheckJson` sets `AllowOutOfOrderMetadataProperties`: `jsonb` reorders an object's keys, so `kind` isn't first
  when read back. Its polymorphism is in the options' resolver; Stryker reports those mutants as surviving because the
  options are a static resolved once per process. The round-trip tests cover them.

### Guild log (`Features/Shared/GuildLog`)

- The gated overload runs `build` on the caller: the publisher is the single reader and would otherwise wait on every
  avatar and image download.
- `GuildLogPublisher` checks the module and channel again before posting: the setting can change while the message
  waits.
- The send takes no cancellation token: DSharpPlus's send can't be cancelled, and registering on the stopping token
  races the host disposing it (`ObjectDisposedException`).
- The publisher's `Report` doesn't wait: the report goes through this same queue, so waiting for room would wait on
  the only reader.
- Messages still queued at shutdown are not posted.
- Turning the moderation log off isn't logged: `GuildLogs.Post` reads the setting after the write.

### Settings cleanup and stranded items

- A module that's off isn't cleaned: an event never reads a disabled module's documents. The weekly scan removes what's
  left once it's on again.
- The cleanup describes a deleted channel or role by what it was set up as, with its name when the event carried one:
  a mention of something deleted shows nothing useful.
- `SettingReferencesTests` finds every document member that names a channel or role by reflection, so a new setting
  fails until `SettingReferences.Of` and `Cleanup` cover it. The mute role is the one setting that isn't a reference.
- `StrandedItems` expires only on `NotFound` from `GetGuild`, after `GuildsDownloaded`, so an outage or a stale cache
  never does. A row expires at its end time, not end plus the retry window: the window is for refusals, which can't
  happen where the bot can't act.
- `/Unmute` uses a `BotRemoved` mute's role only when the member still holds it; otherwise the configured role.
- The rejoin notice runs on `GuildCreated`, which DSharpPlus raises only for a server it didn't have cached, so a
  restart's download doesn't repeat it.

### Command events (`Functional/Boundary/CommandEvents.cs`, `ClientErrors.cs`)

- `IAlertIO` and `IGuildIssueIO` are resolved at each use, not injected: the handler is built while `DiscordClient` is.
- On `UnauthorizedException` the guild issue and the alert go before the reply: the reply throws if the interaction was
  already answered or deleted.
- `RecordDuration` times from Discord's timestamp, gateway delay included, because that is what the user waits for.
- `CommandContextExtension.RequiredGuild`: `[RequireGuild]` has already refused a command outside a guild, so a null
  guild there is a bug in the command's attributes.
- `RequireUserGuildPermissionsAttribute` needs no case for the owner or Administrator: DSharpPlus's `Permissions`
  already counts them as having every permission.

### `/Purge` (`Features/Moderation/Purge`)

- Every page is read before the first delete, so an outage while reading deletes nothing.
- `PurgeWindow.Margin` keeps 5 minutes inside Discord's 14 days: Discord refuses a whole bulk delete for one message
  past it.
- A batch of one goes through the single delete: the bulk delete takes 2 to 100.
- Text `!purge` deletes its own message with the first batch and replies by DM: a reply to a message the purge removes
  would fail.
- `LiveDiscordIO.BulkDelete` goes by id through `DiscordRestApiClient`: `DeleteMessagesAsync` takes entities, which
  snapshots can't give back. It's the client `DiscordClient` uses, so rate limits are shared.

### PluralKit (`Functional/PluralKit`, `Features/Logging/MessageLogging/DeletedMessageLookup.cs`)

- `PluralKitWindow` is 60 s: PluralKit deletes an original within a second or two of the proxy, and answers for
  originals for 30 minutes.
- `PluralKitOptions` gives the endpoint a trailing `/` so `messages/{id}` resolves under `/v2/`, not beside it.
- `PluralKitMessage` holds only the fields the bot reads: each extra required field is one more way for an API change
  to break the lookup. An unreadable answer is `Unavailable`, so the delete is logged as usual rather than linked
  wrongly.

### Settings commands (`Features/Shared/Commands`, `GeneralSettings`)

- `/GeneralSettings UserCommands` needs no bot permissions in the channel: replies there are interaction responses.
- `LogChannelSetting` checks the channel through `PermissionsIn`, never the cache. A thread needs Send Messages in
  Threads, not Send Messages.

## Host, migrations and deployment

### Host (`Grimoire/Program.cs`, `GrimoireServiceRegistration.cs`, `DiscordStartService.cs`)

- `Host.CreateDefaultBuilder` loads `appsettings.json`, then `appsettings.{Environment}.json`, user secrets (in
  Development), environment variables and the command line; later sources win. Don't add the file again after them.
- The `NpgsqlDataSource` is named `grimoire` so Npgsql's pool metrics are tagged with that, not the connection string.
- Production connects to Postgres directly (port 25060, not the PgBouncer port), with a limit of 22 connections. The
  pool is 10: during a deploy the old and new instance both hold one, and migrations and the console need the rest.
  Auto-prepare (50 statements, after 2 uses) needs a direct connection; `NoResetOnClose` skips the reset on each
  return to the pool. A connection string that sets the pool size or auto-prepare keeps its own values.
- `ConnectionProperties:CaCertificate` holds the database CA's PEM (on App Platform, bound to the database's
  `${<db>.CA_CERT}`). With it the `ConnectionProperties` string uses `VerifyFull` and the data source trusts that CA;
  without it, `Require` (encrypted, unverified) and a startup warning, so docker-compose's self-signed Postgres still
  works. A value that holds no certificate stops the host: it's a mistake, not a choice. `Trust Server Certificate` is
  gone: Npgsql ignores it since 6.0. The string is built with `NpgsqlConnectionStringBuilder`, so any password works.
  `DatabaseSettings.ToString` leaves out the connection string, which holds the password.
- The gateway intents are listed one by one, for the events the bot handles: `AllUnprivileged` also brought typing,
  voice states, polls and others that were parsed and cached for nothing. A new event handler may need its intent
  added.
- DSharpPlus's message cache keeps a message 5 minutes after its last use and at most an hour. Edits and deletes of
  older messages come from the database.
- `InvariantGlobalization` is on: nothing formats by culture.
- The image isn't published ReadyToRun: crossgen2 in SDK 11.0.101 crashes on language-ext's generics
  (`IndexOutOfRangeException` in `GenericCycleDetection`, after about 8 minutes), natively as well as in Docker. It
  saved only a second or two of startup. Try it again on a later SDK; the restore must then pass
  `PublishReadyToRun` too, or the publish can't find the runtime pack (NETSDK1094).
- The image runs as the runtime image's `app` user (`$APP_UID`, 1654). The bot writes nothing to disk: logs go to the
  console and files are built in memory. A feature that writes a file needs a writable directory first.
- `GatewayClientOptions.ZombiedThreshold` is 1, Discord's documented rule: DSharpPlus's default of 5 is about 3.5
  minutes, past the watchdog's two-minute `DownAfter`; with 1 a zombied connection resumes within about 83 s and shows
  as a gap warning, not an urgent alert.
- The gateway decompressor is DSharpPlus's default, zstd over .NET 11's `ZstandardDecoder`. The harness's frames are
  plain JSON, so only a run against Discord checks it.
- `DiscordStartService.StopAsync` doesn't disconnect: on 02624 a second `DisconnectAsync` throws (DSP-18), and the
  container's `DiscordClient.Dispose` always disconnects. The cost: the gateway closes after `UrgentAlertPoster` and
  `GuildLogPublisher` have drained, so a log for an event in those seconds is dropped. Put the disconnect back once
  DSP-18 is fixed.
- `GlobalSuppressions`' `DSP0007` suppression is a DSharpPlus analyzer false positive; remove it once the analyzer is
  fixed.

### Migrations (`Grimoire.Migrations`)

- `MigrationRunner.CommandTimeout` is 30 minutes: a migration can rewrite a large table in one statement, and a timeout
  rolls it back. It registers no retrying execution strategy: a failed migration is rolled back and the host stops.
- `GrimoireSchema` is hand-written because EF emits one `ALTER TABLE` per column, and Postgres rewrites a table once
  per statement. It runs after `DropOrphanedLegacyForeignKeys` because Postgres refuses a foreign key from `bigint` to
  `numeric`.
- `RemoveUnneccessaryKeys`' three raw `DELETE … USING` statements have no trailing semicolon. EF runs each on its own,
  so startup and `database update` apply it, but a migration script that includes it (from the first migration, or
  `--idempotent`) fails in psql or pgAdmin. It stays as it ran in production; script only from `SpamFilterOverrides`
  on.
- EF reads the migration history before the table exists on a fresh database, and logs that as an error.
- Respawn must ignore `__EFMigrationsHistory`: the bot checks for pending migrations at startup.

### Deploy scripts (`docs/operations/deploy/`)

- `2.4-preflight.sql` is generated: edit `gen-2.4-preflight.py`, then `python3 -I gen-2.4-preflight.py >
  2.4-preflight.sql`.
- `2.4-post-deploy-vacuum.sql` must stay one statement: pgAdmin sends a whole file as one string, which Postgres runs
  as one transaction, and `VACUUM` refuses to run inside a transaction block.
- `2.4-post-deploy.sql`'s M-1 expects the chain's last migration; `2.4-rehearse.sh` checks it before each rehearsal.
- `2.4-rehearse.sh`: under `pipefail`, never end a pipeline with a reader that stops early (`head`, `grep -q`): the
  writer's SIGPIPE fails it. `run_bot` uses an invalid token so the host stops after migrating, before any worker can
  change data: never give it a real token.

### Telemetry config (`deploy/otel-lgtm/tail-sampling.yaml`)

- `decision_wait` is 30 s. A worker tick's root span must end well within it, or Tempo shows the trace as "root span
  not yet received": that's why a compaction tick stops starting batches after 10 s and `UsernameBackfill` reads one
  page of 50 per tick.
- `ottl_condition` and the `drop` policy need a recent contrib collector.

### Project files

- `Grimoire` keeps `Microsoft.EntityFrameworkCore.Design`: `dotnet ef --startup-project Grimoire` needs it.
- `FinShouldExtensions.cs` and `AlertTestHelpers.cs` are shared with the integration project as linked files.

## Tests

### Unit tests

- `IdConverterTests.Converter` turns off EF's service provider caching: EF caches a built model per context type for
  the whole process, and mutation testing changes the convention under a running process.
- `ModuleGateRulesTests.Has` uses `IsDefined`, not `GetCustomAttribute`: DSharpPlus's `RequirePermissions` derives
  from `RequireGuild`, so a command can carry two, which `GetCustomAttribute` refuses as ambiguous.
- `DiscordErrorsTests` builds DSharpPlus's exceptions by reflection (their constructors are internal): a DSharpPlus
  upgrade that changes them fails these tests first.
- `LiveTelemetryIOTests` gives each test its own source and meter, so tests running in parallel never see each other's
  spans. Tag tests run the effect inside a probe span: a tag outside a span goes nowhere.
- `RedactingProcessorTests` is where URL redaction is checked: the harness's fake REST handler replaces the socket
  handler that makes HttpClient spans (`RecordedRequest.Activity` stands in for them there).
- `DatabaseTestEnv` runs reads on a read-only connection: a statement marked as a read that writes fails with `25006`.

### Mutation testing (`stryker-config.json`, `tools/MutationFloor.cs`)

- Stryker runs only the unit tests. A file that holds nothing but wiring (DSharpPlus, Npgsql, host or DI calls) is
  excluded by path in `mutate`, after its logic has moved into a pure function with unit tests. A new wiring file goes
  on that list in the change that creates it.
- Log text isn't mutated: `ignore-methods` lists `Log<*>.Debug` and its siblings (the generic form; `Log.Error`
  doesn't match) and each `[LoggerMessage]` partial by name (a `Log*` wildcard would also catch `SinLog.Log`). A new
  partial goes on the list.
- Every mutated file scores at least 60% by `MutationFloor`. `OutboxSteps.cs` is excepted in the tool: its one
  survivor is `RethrowAtShutdown`'s shutdown branch, and language-ext fails an effect on a cancelled token before that
  check runs, so the check is never true. The shutdown checks in `EventBoundary` and the PluralKit lookup's catch have
  equivalent mutants for the same reason.
- Stryker reuses its test host across mutants, so a value built once (a static field, a `{ get; } =` initializer,
  cached `JsonSerializerOptions`) keeps the first mutant's code. Such a value holding logic or text is a `=>` property
  or built by a method the tests call (`IssueCheckJson.NewOptions`, `DapperTypeHandlers.Handlers`).
- Retry schedules are written as `jitter(…).Apply(exponential(…).Take(n))`: with `&` and `|`, the swapped operator
  gives the same schedule, a mutant no test can kill.

### Integration test harness (`Grimoire.IntegrationTests`)

- `TestPostgres` runs one container and copies a migrated template per fixture. Copies are made one at a time (Postgres
  refuses to copy a template while another session is connected), and `max_connections` is 500 for the
  fixture databases' pools.
- The settings schema must exist before Respawn takes its table snapshot, or the settings tables are never reset.
- Respawn truncates tables but leaves a materialized view's snapshot: tests refresh the leaderboard view after
  seeding and on dispose.
- Collections by area run side by side, each with its own database. `Serial` runs alone, after the others: tests that
  measure real time (spam spacing, the PluralKit token bucket), and bots that add commands (`unregisteredCommands`):
  DSharpPlus.Commands keeps its slash command map in a static field (DSP-11), so the last bot to register replaces
  every other's map.
- `FakeDiscordRest.StableCommandId` derives command ids from the name: DSharpPlus's command-id map is static, so ids
  must match between test hosts in one process.
- The shared `NpgsqlDataSource` is registered as an instance, so disposing one host leaves the pool open; a fresh pool
  per host would shift each bot's background timing.
- `TrackingEventDispatcher` keeps each handler's task, which DSharpPlus's `DefaultEventDispatcher` drops. A marker
  event tells `SettleAsync` that earlier payloads are dispatched: `DiscordClient` handles payloads in order and passes
  an unknown event name as `UnknownEventArgs`.
- `SettleAsync` waits until no root span is open on its host's `ActivitySource`, no guild-log post is pending
  (`GuildLog.PendingCount`, which counts a post the publisher has taken but not finished) and no REST request is
  being answered, and repeats until a whole pass finds nothing. It needs a connected gateway, and can't see the
  urgent alert queue or a command still running.
- `WaitUntilReadyAsync` waits for DSharpPlus's slash command mapping log line (the only signal after the mapping is
  built), and until every cached channel's `Guild` answers: right after `GUILD_CREATE` a cached channel can lack its
  client (DSP-4).
- Unregistered commands are added to the `CommandsExtension` before the client starts, when commands are built.
- `MaximumConcurrentRestRequests` is 1,000: the client-side throttle only slows startup against a fake.
- `SendMessage` mints message ids from the current time: the bot dates a message by its snowflake.
  `SendMessageMentioning` fills `mentions`, which DSharpPlus reads instead of the content. A webhook author is sent
  with no `member`.
- A slash interaction's member carries `permissions` resolved for its channel, as Discord sends. `resolved.channels`
  is always sent, and autocomplete carries an empty `resolved`: DSharpPlus reads both without a null check.
- `FakeGuild.ChannelJson` always sends `available_tags` for forum and media channels: DSharpPlus throws on a forum
  update without one. The fake's @everyone has no permissions, so a role's allow must include View Channel to count.
- The fake keeps a deferred response's flags per token: the later edit doesn't repeat them. A `PATCH @original`
  without a stored message creates it.
- The fake answers granting @everyone with 400 code 50028; Discord's exact answer isn't documented.
- `FakeReply.WaitForAsync` takes an original-response edit or a follow-up: an error replaces the deferred response
  with an ephemeral follow-up. Diagnostics reports are read from the edit that carries the file (`WaitForFinalAsync`),
  since Check edits its reply with progress first.
- `TestOutputSink` replaces Serilog's console sink with `[assembly: CaptureConsole]`, which deadlocked under xunit's
  JSON reporter (vstest, Stryker). `Emit` swallows `InvalidOperationException`, thrown once the test has finished.
- Failed alert posts in tests are 403s, never timeouts: after a timeout, the next post to the same channel can fail
  inside DSharpPlus (DSP-4).
- A test that grants a role does it through the gateway, so DSharpPlus's cached member sees it.
- The reaction removal looks the message up first, since DSharpPlus removes a reaction only through the message, so
  the fake must know the message.
- Handlers run concurrently in the background: absence (of a delete, a log) is checked after `SettleAsync`, and a
  write recorded after the reply (a custom command's use) must be awaited before the test ends, or it lands after the
  next test's reset.
- Tests that break a settings table read the settings first, so they come from the cache; `SettingLookupFailureTests`
  starts cold instead.
