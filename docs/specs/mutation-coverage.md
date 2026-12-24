# Spec: every mutated file at 60% or more

Status: **draft, for review.**

## 1. Goal and baseline

Every file Stryker mutates scores at least 60% (killed and timed-out mutants over killed, survived and uncovered).
Stryker keeps running only `Grimoire.UnitTests`.

Baseline: the full run of 2026-12-23 21:43 (`StrykerOutput/2026-12-23.21-43-28`, at `0be1964f`).

| | |
|---|---|
| Files with mutants | 376 |
| Files under 60% | 107 |
| Mutants still to kill to lift those files to 60% | 662 |
| Killed / survived / uncovered (whole run) | 5366 / 928 / 1053 |

About 900 of the 1053 uncovered mutants are in live adapters and host wiring that only the integration tests reach.
About 150 survivors are log message templates. Most of the remainder are untested logic, telemetry names and
user-facing text.

## 2. Decisions (owner, 2026-12-24)

| Question | Answer |
|---|---|
| Code only the integration tests reach | Move the real logic out into pure functions with unit tests, then exclude the wiring that's left by name. |
| Metric, span and tag names | Assert them in unit tests, through `FakeTelemetry` and a `MeterListener`. |
| Log message templates | Not mutated: Stryker's `ignore-methods` skips the logging calls. |
| Mappers from DSharpPlus event args and entities | Split each one into a thin read of the args and a pure function over plain values. The pure function stays in the feature file. |
| User-facing text (titles, labels, field names) | Assert it. |
| Spec | This short spec: the config changes, each refactor, and a table of files that only need tests. |
| Enforcement | A check that fails when any mutated file is under 60%. |

## 3. Stryker configuration

### 3.1 Excluding the wiring

**Issue.** Files that hold nothing but DSharpPlus, Npgsql, host or DI calls can't run in a unit test, so every
mutant in them is uncovered and the file sits at 0%.

**Example.** `LiveDiscordIO.cs`: 175 mutants, none covered. `GrimoireServiceRegistration.cs`: 57, none covered.

**Fix.** Exclude each of these files by path in `mutate`. The integration tests still run their code. The list is
closed: a file goes on it only when it holds nothing but wiring once section 4 is done, and a new wiring file is
added to it in the same change that creates it.

**Fixed config.**

```json
"mutate": [
    "!**/Migrations/**", "!**/Configuration/**", "!**/*.Designer.cs",
    "!Grimoire/Program.cs",
    "!Grimoire/DiscordStartService.cs",
    "!Grimoire/GrimoireServiceRegistration.cs",
    "!Grimoire/Functional/FunctionalServiceRegistration.cs",
    "!Grimoire/Functional/PluralKit/PluralKitServiceRegistration.cs",
    "!Grimoire/Functional/Telemetry/TelemetryServiceRegistration.cs",
    "!Grimoire/Functional/Telemetry/TelemetryGauges.cs",
    "!Grimoire/Functional/Settings/SettingsCache.cs",
    "!Grimoire.Migrations/MigrationRunner.cs",
    "!Grimoire/Functional/Discord/LiveDiscordIO.cs",
    "!Grimoire/Functional/Discord/GuildDownload.cs",
    "!Grimoire/Functional/Capabilities/LiveCommandIO.cs",
    "!Grimoire/Functional/Capabilities/LiveInteractionIO.cs",
    "!Grimoire/Functional/PluralKit/LivePluralKitIO.cs",
    "!Grimoire/Functional/Data/NpgsqlDatabaseIO.cs",
    "!Grimoire/Functional/Boundary/CommandRunner.cs",
    "!Grimoire/Functional/Boundary/CommandEvents.cs",
    "!Grimoire/Functional/Boundary/ClientErrors.cs",
    "!Grimoire/Functional/Boundary/InteractionRunner.cs",
    "!Grimoire/Functional/Boundary/EventRunner.cs",
    "!Grimoire/Functional/Boundary/ModuleGateAttribute.cs",
    "!Grimoire/Functional/Telemetry/ExportHealth.cs",
    "!Grimoire/Features/Shared/Gateway/TimedTransport.cs",
    "!Grimoire/Features/Shared/GuildLog/GuildLogPublisher.cs",
    "!Grimoire/Features/Shared/Attributes/RequireUserGuildPermissionsAttribute.cs",
    "!Grimoire/Features/CustomCommands/BuiltInCommandNames.cs",
    "!Grimoire/Features/CustomCommands/CommandNameArgumentConverter.cs",
    "!Grimoire/Features/Logging/UserLogging/TrackInvites.cs",
    "!Grimoire/Extensions/CommandContextExtension.cs",
    "!Grimoire/Extensions/DiscordChannelExtensions.cs"
]
```

`CommandEvents.cs`, `ClientErrors.cs`, `ExportHealth.cs` and `InteractionRunner.cs` go on the list only after their
logic has moved out (section 4.4).

### 3.2 Not mutating log text

**Issue.** A log template that's replaced with `""` survives, since no test reads log wording. That's about 150
survivors spread over the boundaries, workers and handlers.

**Example.** `EffectBackgroundService.cs:155`: `"Exception was thrown when running background task {TaskName} …"`
→ `""` survives. So do the `WorkingSet / (1024 * 1024)` arithmetic mutants in the same call's arguments.

**Fix.** Add `ignore-methods` for the `Log<RT>` calls and the `[LoggerMessage]` partials. While implementing, I'll
check that the pattern matches the generic `Log<RT>.Error` call in a mutation run, and I'll list the methods named
`Log*` so the wildcard doesn't catch one that isn't logging. If the generic name doesn't match, the patterns become
`*.Debug` and the like, and that check is repeated.

**Fixed config.**

```json
"ignore-methods": [ "Log.Debug", "Log.Info", "Log.Warning", "Log.Error", "Log*" ]
```

### 3.3 A report the check can read

**Fix.** Add the `json` reporter, which writes `reports/mutation-report.json` next to the HTML report.

```json
"reporters": [ "html", "json", "progress", "cleartext" ]
```

## 4. Production refactors

The rule: **logic in a wiring file moves to a pure function in its own file, and the wiring file is excluded (3.1).
A feature file keeps its pure function, and only its args read stays thin.** Every new pure function gets unit tests in
the matching `Grimoire.UnitTests` folder.

### 4.1 Event-args mappers over plain values

**Issue.** The filters that decide whether an event is logged at all (no guild, our own message, another bot's
message, no edit time) are written against DSharpPlus event args, which a unit test can't build. Every mutant in them
is uncovered.

**Example.** `LogEdit.cs:52`, `EditedMessage.From(MessageUpdatedEventArgs args, ulong botId)`: the 11 mutants of the
condition (`args.Guild is null || args.Message.Author?.Id == botId || …`) are all uncovered.

**Fix.** `From(args, botId)` becomes a one-line read that passes plain values to a pure `Of`, which holds the filter
and builds the record. The same split applies to:

- `LogDelete` (`DeletedMessage.From`, and the cached-author choice at line 67);
- `ClearReactions` (both `args.Guild is null` mappers);
- `RecordReaction` (the guild and bot guard at line 29);
- `LogLeave` (joined-at `default` → `None`, roles without `@everyone`);
- `MemberProfiles` (the blank nickname filter);
- `ChannelDeleted` and `RoleDeleted` (no guild, a blank name, thread or channel);
- `ThreadLockEvents` (no guild, not a thread, our own reaction);
- `HandleMessage` (the gate's inputs at line 81, and the `MessageCopy` at lines 130–170: poster, content, kind,
  attachments, mention count; the parent-chain walk at line 195 becomes a function over a parent lookup);
- `Snapshots` (`TopPositionOf` over positions and an owner flag, the layout's role and channel order, the attachment
  URL filter, `GlobalName` blank → `None`, the overwrite target, the invite URL).

**Fixed code.**

```csharp
public static Option<EditedMessage> From(MessageUpdatedEventArgs args, ulong botId) =>
    Of(
        args.Guild?.Id,
        args.Message.Author is { } author ? new EditAuthor(author.Id, author.IsBot) : null,
        args.Message.WebhookId is not null,
        botId,
        args.Message.EditedTimestamp,
        args.MessageBefore?.Content,
        new EditTarget(args.Channel.GetChannelId(), args.Channel.Name, args.Message.GetMessageId()),
        args.Message.Content
    );

[Pure]
public static Option<EditedMessage> Of(
    ulong? guild,
    EditAuthor? author,
    bool fromWebhook,
    ulong botId,
    DateTimeOffset? editedAt,
    string? before,
    EditTarget target,
    string after
) =>
    guild is null
    || author?.Id == botId
    || (!fromWebhook && author is { IsBot: true })
    || editedAt is null
    || (before is not null && string.Equals(before, after, StringComparison.Ordinal))
        ? None
        : new EditedMessage(new GuildId(guild.Value), target.Channel, target.ChannelName, target.Message, after, editedAt.Value);
```

What `From` keeps (`?.`, `??`) is a handful of mutants per file, which the tested `Of` outweighs. The parameter
records (`EditAuthor`, `EditTarget`) are only there because the argument list would otherwise be too long. Where
three or four arguments are enough, they're passed bare.

### 4.2 Text-command argument readers

**Issue.** `DurationArgumentConverter.ReadLength` and `NextWord`, and the target-first reordering in
`LockArguments`, take a `TextConverterContext`, so the word-splitting logic can't be unit-tested.

**Example.** `DurationArgumentConverter.cs:60–65`: the end-of-input check and the split on whitespace are all
uncovered (13 mutants).

**Fix.** Move the word logic into a pure `TextArguments` in `Features/Moderation`, over the raw argument string and
the next index. The converters call it and advance the context. `ChannelPick`'s `int` → `ChannelOption` check
(line 46) becomes a pure `ChannelPick.OptionOf(int)` too.

As built: once the word logic moved out, the converter classes were only wiring, so they moved to their own files,
which are excluded (`DurationArgumentConverter.cs`, `Lock/LockArgumentConverters.cs`,
`Commands/ChannelPickConverter.cs`). `DurationText` moved to `DurationText.cs`. The same applies to
`DiscordEmojiExtensions.cs` after 4.3.

**Fixed code.**

```csharp
public static class TextArguments
{
    [Pure]
    public static Option<string> NextWord(string raw, int nextIndex) =>
        nextIndex >= raw.Length
            ? None
            : Optional(raw[nextIndex..].TrimStart().Split([' ', '\n', '\t'], 2)[0]).Filter(word => word.Length > 0);

    [Pure]
    public static bool TakesUnit(string word, Option<string> next) =>
        word.Length > 0 && word.All(char.IsAsciiDigit) && next.Exists(n => ModerationDuration.UnitOf(n).IsSome);
}

internal static string ReadLength(TextConverterContext text, string word) =>
    TextArguments.TakesUnit(word, TextArguments.NextWord(text.RawArguments, text.NextArgumentIndex))
    && text.NextArgument()
        ? $"{word} {text.Argument}"
        : word;
```

### 4.3 Emoji

**Issue.** `DiscordEmojiExtensions.ToReactionEmoji` decides between a standard and a custom emoji on a
`DiscordEmoji`, which can't be built in a test (6 mutants, all uncovered).

**Fix.** A pure `ReactionEmoji.Of(ulong id, string? name)` next to `ReactionEmoji` in `Grimoire.Domain/Reaction.cs`.
The extension becomes `ReactionEmoji.Of(emoji.Id, emoji.Name)`.

### 4.4 Boundary logic out of the DSharpPlus handlers

**Issue.** `CommandEvents`, `ClientErrors`, `InteractionRunner` and `ExportHealth` each hold a few decisions in
between their DSharpPlus or `EventListener` calls, so the whole file is uncovered.

**Example.** `CommandEvents.cs:185`, `if (durationMs > SlowCommandThresholdMs)`; `ClientErrors.cs:79`, the alert
severity from the exception type; `ExportHealth.cs:46–51`, the level filter and the once-a-minute throttle.

**Fix.** Each decision moves to a pure function in a new file beside it, and the handler file goes on the exclusion
list:

| From | New file | Pure functions |
|---|---|---|
| `CommandEvents.cs` | `Functional/Boundary/CommandEventRules.cs` | slow-command check; argument line (`AppendArguments`); `"slash"`/`"text"` kind; elapsed ms (`-1` when unknown); the error embed text |
| `ClientErrors.cs` | `Functional/Boundary/ClientErrorAlerts.cs` | severity from the exception; alert message with and without an error id |
| `InteractionRunner.cs` | `Functional/Boundary/InteractionFields.cs` | modal fields (`null` value → `""`), selected values (`null` → empty) |
| `ExportHealth.cs` | `Functional/Telemetry/ExportThrottle.cs` | which sources to listen to; whether to write (level, last written, now); the message fallback chain |

**Fixed code** (`ExportThrottle`):

```csharp
public static class ExportThrottle
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    [Pure]
    public static bool Listens(string sourceName) => sourceName.StartsWith("OpenTelemetry-", StringComparison.Ordinal);

    [Pure]
    public static bool Writes(EventLevel level, Option<DateTimeOffset> lastWritten, DateTimeOffset now) =>
        level <= EventLevel.Warning && !lastWritten.Exists(last => now - last < Every);

    [Pure]
    public static string MessageOf(string? message, string? eventName) => message ?? eventName ?? "an SDK warning";
}
```

`CommandRunner.cs`, `EventRunner.cs` and `ModuleGateAttribute.cs` hold no decisions beyond reading DSharpPlus
objects, so they're only excluded.

## 5. Files that only need tests

Grouped by area, with the mutants each file needs to reach 60% (after sections 3 and 4). For every row the method is
the same: a unit test against `TestEnv` and its fakes, or a pure call, that fails for each listed mutant.

### 5.1 Telemetry names

| File | Need | Tests |
|---|---|---|
| `Functional/Telemetry/GrimoireMetrics.cs` | ~56 | A `MeterListener` on a `GrimoireMetrics` with its own meter name records every instrument. Each instrument's name and unit is asserted, and one call per `Count…`/`Record…` checks its tags. |
| `Functional/Effects/Effects.cs` | ~8 | A theory over every `Discord<RT>` call, checking its span name (`Discord.GetGuild` …) in `FakeTelemetry`. The progress events' `ok` tag. |
| `Features/CustomCommands/CustomCommandTelemetry.cs` | 3 | Each `CommandSave` and `CommandTrigger` tag value. |
| `Features/Shared/SettingsCleanup/SettingsCleanupTelemetry.cs` | 3 | Target, scan outcome and existence tag values. |
| `Features/Shared/Editors/SettingsEditorTelemetry.cs` | 2 | `changed` with 0 and 1. |
| `Features/Leveling/Compaction/XpCompaction.cs`, `Leaderboard/LeaderboardRefresh.cs` | 2, 1 | The worker and item names on their spans and counters. |
| `Features/Moderation/StrandedItems.cs` | 1 | The transition tags (`expired`, `left_server`). |

### 5.2 Boundaries and workers

| File | Need | Tests |
|---|---|---|
| `Functional/Boundary/CommandBoundary.cs` | ~3 after 3.2 | The private reply's forbidden classification (line 233); the step names in the reply-failure alerts. |
| `Functional/Boundary/InteractionBoundary.cs` | ~5 after 3.2 | Alert discriminators and messages for `Unavailable` and other outcomes; the step names. |
| `Functional/Boundary/EventBoundary.cs`, `Interaction.cs`, `Reply.cs` | 1 each | `Interaction.Field` of a missing id is `""`; a reply without buttons has no action row. |
| `Functional/Workers/EffectBackgroundService.cs` | ~5 after 3.2 | A tick that fails during shutdown is not reported; one that fails otherwise is, classified as a defect. |
| `Functional/Data/DatabaseRetry.cs`, `Discord/DiscordRetry.cs`, `PluralKit/PluralKitRetry.cs` | 1–2 each | The schedule's delays, run as a sequence: exactly 3 (or 2) retries, exponential from 100 or 500 ms. |
| `Features/Moderation/OutboxSteps.cs` | 1 | A failure during shutdown fails the step. |

### 5.3 Data

| File | Need | Tests |
|---|---|---|
| `Grimoire.Data/Dapper/DapperTypeHandlers.cs` | ~20 | After `Register()`, `SqlMapper.HasTypeHandler` holds for each id and value type and its `Option<>`. Each handler's `SetValue` on an `NpgsqlParameter` and its `Parse`, including the bad-type errors and `Level`'s overflow. |
| `Features/CustomCommands/CustomCommandSql.cs` | ~10 | The parameters of `Save`, `Stats` (month and year cut-offs), `Leaderboard`'s `after` cursor (none → `""`, `-1`); row → `CommandFormat` mapping; `Existed`. |
| `Features/Moderation/Lock/LockSql.cs` | ~5 | The table name in each statement; the row → `ChannelLockRecord`/`ThreadLockRecord` mapping, including null previous permissions. |
| `Features/Moderation/ItemRecords.cs`, `Grimoire.Settings/.../SettingsJson.cs`, `LevelSettingChange.cs` | 1–2 each | The unknown-state and missing-field errors; a null reward message; writing `None`. |
| `Features/Shared/MemberNames/MemberNameSql.cs` | 1 | `Joins` names the user and guild columns it was given. |
| `Features/Shared/GuildIssues/IssueChecks.cs`, `RecordedIssues.cs` | ~2, 1 | A round trip of each `IssueCheck` and `RemovedSetting` through the JSON options, checking the `kind` names and that `NeedsSettingAgain` isn't written; the week cut-off. |

### 5.4 Custom commands

| File | Need | Tests |
|---|---|---|
| `CommandCatalog.cs` | ~8 | `Forget` bumps the generation and evicts; a read that finds an older generation re-reads at most `ReadAttempts` times; the newest version wins by `CreatedAt`. Uses FusionCache in memory, as the existing catalog tests do. |
| `CommandNameChoices.cs` | ~2 | The edit distance and suggestions: `%mention`/`%message` hints, order, and a name longer than the stack row. |
| `CustomCommandEmbeds.cs`, `CommandViewer.cs`, `UsageRequest.cs` | 3, 1, 1 | Leaderboard lines (1-based, member names, uses), not-found text, the manage-guild check, the outside-a-guild error. |
| `Forget/ForgetCommand.cs` | 5 | Already forgotten vs removed, and their replies and log text. |
| `History/HistoryCommand.cs`, `History/PickVersion.cs`, `History/VersionPicker.cs` | 2, 1, ~6 | The launcher text; older vs newer paging, empty page → gone, force vs restore; the picker's options (newer/older entries, default), its buttons and labels. |
| `Leaderboard/ShowCommandLeaderboard.cs`, `Stats/ShowStats.cs` | 9, 14 | The board (top N, totals, empty); stats fields, last used, popularity, top users. |
| `Learn/SaveDraft.cs`, `Use/RunSlashCommand.cs` | 2, 2 | Added/updated/forced save kinds and their log text; privacy under a channel lock; not allowed vs unknown. |

### 5.5 Logging, leveling, moderation, shared

| File | Need | Tests |
|---|---|---|
| `Logging/Attachments.cs` | ~6 | The configured extensions (missing → throws), blank URLs dropped, image vs other file, the CDN host check. Uses a fake `HttpMessageHandler`. |
| `Logging/MessageLogging/DeletedMessageLookup.cs`, `LogDelete.cs`, `LogEdit.cs`, `RecordReaction.cs`, `ClearReactions.cs` | after 4.1 | `Of` for each filter case; the bulk-dump file allowance (line 249); another bot's message isn't saved. |
| `Logging/Settings/LogKinds.cs`, `MessageLogChannels.cs` | 5, 4 | Each kind's name, setting label and colour; the editor's ids and texts. |
| `Logging/UserLogging/LogLeave.cs`, `LogProfileChange.cs` | after 4.1, ~1 | The leave embed's fields and footer; an unchanged profile writes nothing; field layout. |
| `Leveling/Ignores/IgnoreCommands.cs`, `XpIgnoreEditors.cs` | 2, 2 | The launcher; the editors' ids, texts and order. |
| `Moderation/Lock/LocksInForce.cs`, `ThreadLockEvents.cs` | 1, after 4.1 | Thread lock wins over channel lock; none. |
| `Moderation/SpamFilter/SpamFilterChannels.cs`, `ModSettings/ModSettingsCommands.cs`, `Shared/GeneralSettings/GeneralSettingsCommands.cs` | 8, 1, 1 | The editor's ids and texts; the log kinds' names. |
| `Moderation/StrandedItemsRejoin.cs` | 3 | The window both ways; one of mutes or locks empty. |
| `Shared/ChannelRules/*`, `Shared/ListEditor/*` | 1 each | Opening and the route's first page with no notice. |
| `Shared/Commands/ChannelPick.cs` | ~3 after 4.2 | `OptionOf`, the text forms (`off`, here, a channel), the span tag. |
| `Shared/Diagnostics/DiagnosticsIgnoreEditor.cs` | 7 | The editor's ids, texts and order. |
| `Shared/GuildLog/GuildLog.cs`, `LogChannels.cs` | ~8, 1 | `Enabled`: General always on, a disabled module or missing channel is off, a read failure is off, cancellation fails; the queue count. |
| `Shared/SettingsCleanup/SettingReferences.cs`, `ChannelDeleted.cs`, `RoleDeleted.cs` | 1, after 4.1 | Ordering of the references; thread vs channel trigger. |
| `Shared/SettingsHistory/ShowSettingsHistory.cs` | 4 | Each document's label in the history. |
| `Shared/Messages/HandleMessage.cs` | after 4.1 | The gate inputs and `MessageCopy` cases; the skipped-message counter. |
| `Grimoire.Domain/Attachment.cs` | 1 | The one surviving block. |

## 6. The per-file check

**Issue.** Stryker's `break` threshold looks at the overall score, so one file can fall back under 60% unnoticed.

**Fix.** A C# file-based app, `tools/MutationFloor.cs`, run as `dotnet run tools/MutationFloor.cs -- <report.json>
[floor]`. It reads the JSON report, computes each file's score as Stryker does, prints the files under the floor
(default 60) with their counts, and exits 1 if there are any. It follows the repo's code style (no comments, nesting
at most 3). `CLAUDE.md`'s mutation commands gain the line that runs it after `dotnet stryker`. With `--since:main`
it checks only the files that run mutated.

**Fixed code** (outline):

```csharp
var report = JsonNode.Parse(File.ReadAllText(args[0]))!;
var floor = args.Length > 1 ? double.Parse(args[1], CultureInfo.InvariantCulture) : 60;
var below = report["files"]!.AsObject()
    .Select(file => Score.Of(file.Key, file.Value!["mutants"]!.AsArray()))
    .Where(score => score.Valid > 0 && score.Percent < floor)
    .OrderBy(score => score.Percent)
    .ToList();
below.ForEach(score => Console.WriteLine(score));
return below.Count == 0 ? 0 : 1;
```

## 7. Order of work

One commit per step, each with unit and integration tests passing, CSharpier run, and a `--since` Stryker run
checked against the floor:

1. Stryker config (3.1 for the files that are pure wiring already, 3.2, 3.3) and `tools/MutationFloor.cs`.
2. Refactors 4.2, 4.3, 4.4 and their tests. The remaining files from 3.1 go on the list.
3. Refactor 4.1 and its tests, by area: logging, moderation, shared, `Snapshots`.
4. Section 5, by area: telemetry names, boundaries and workers, data, custom commands, the rest.
5. A full Stryker run. `MutationFloor` passes, and the new baseline goes in the commit message.

Done when the full run's report passes `tools/MutationFloor.cs` at 60. Then this spec is deleted; the exclusion rule
(3.1) and the log rule (3.2) go in `docs/code-notes.md`.
