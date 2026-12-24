# Architecture

The current description of how Grimoire's code is put together: the layers, effects and runtimes, the error model,
the boundaries, and how each is tested. Keep it up to date with the code. References such as `spec 3.4` name the
design specs of the language-ext migration, kept in the `docs-archive` tag (`git show docs-archive:docs/...`).

## 1. Layers

```
DSharpPlus ──► shell: [Command] method, IEventHandler, EffectBackgroundService
                 │ copies what the core needs into Grimoire records (Invocation, event records)
                 ▼
               core: records, smart constructors, pure decisions, embed builders
                 │
                 ▼
               Eff<RT, A> pipelines over the capabilities (built, not run)
                 │
                 ▼
               boundary: CommandRunner / EventRunner / the worker's schedule runs it with a runtime
                 │
                 ▼
               capabilities (IO<A>): the only code that touches DSharpPlus, the database, the cache
```

- **Shell.** Thin classes DSharpPlus calls. They copy the arguments into Grimoire records and hand an effect to a
  runner. Discord types a test can't construct (`DiscordMember`, `DiscordGuild`, `DiscordChannel`, `DiscordMessage`)
  stay here (plan C5).
- **Core.** Pure code: records, `Create` smart constructors returning `Validation<Error, T>` when they can fail (TD-5),
  decisions, and embeds. Builder types such as `DiscordEmbedBuilder` are allowed (C5).
- **Effects.** A feature's work is an `Eff<RT, A>`: a description that runs only when a boundary runs it.
- **Capabilities.** One interface per kind of side effect, each method returning `IO<A>`. Live implementations
  are the imperative shell; unit tests use recording fakes.

Code lives in `Grimoire/Functional/`: `Capabilities/`, `Runtime/`, `Effects/`, `Boundary/`, `Workers/` and
`Telemetry/`.

## 2. Effects and runtimes

| Capability         | Effect module           | What it does                                                                                                                                                                                                                                                                                                                   | Section          |
|--------------------|-------------------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|------------------|
| `ITimeIO`          | `Clock<RT>`             | Wall-clock time and monotonic timestamps                                                                                                                                                                                                                                                                                       | 1.2              |
| `ILogIO`           | `Log<RT>`               | Structured log lines (message templates, so Serilog keeps the properties)                                                                                                                                                                                                                                                      | 1.2              |
| `IAlertIO`         | `Alerts<RT>`            | Alerts: urgent ones queued for `UrgentAlertPoster`, warnings merged into the in-memory batch at once                                                                                                                                                                                                                           | 1.2, 3.20        |
| `IGuildLogIO`      | `GuildLogs<RT>`         | Guild log posts, through the `GuildLog` queue and its gate (1.4)                                                                                                                                                                                                                                                               | 1.2              |
| `ITelemetryIO`     | `Telemetry<RT>`         | Spans, span events and counters; the error id quoted in the generic reply is the trace id                                                                                                                                                                                                                                      | 1.2, 1.6         |
| `ICommandIO`       | `Command<RT>`           | Defer, reply, refuse and react, for one invocation                                                                                                                                                                                                                                                                             | 1.2              |
| `IDatabaseIO`      | `Db<RT>`                | Dapper over Npgsql                                                                                                                                                                                                                                                                                                             | 1.3              |
| `IDiscordIO`       | `Discord<RT>`           | Discord lookups and actions: ids in, snapshots out, the error cases on failure                                                                                                                                                                                                                                                 | 1.4              |
| `IGuildIssueIO`    | `GuildIssues<RT>`       | Setup problems: recorded, counted and posted to the guild's mod log once a day by `ReportIssue<RT>`, detached                                                                                                                                                                                                                  | 1.4, 3.20        |
| `IWarningsIO`      | `Warnings<RT>`          | In memory: the batched warnings, drained by `FlushWarnings<RT>` and put back when the write fails                                                                                                                                                                                                                              | 3.20             |
| `IIssueThrottleIO` | `IssueThrottles<RT>`    | In memory (an `Atom`): when each guild was last shown each issue, and the repeats since; claimed before a post, released when it fails                                                                                                                                                                                         | 3.20             |
| `IGatewayHealthIO` | `GatewayHealth<RT>`     | In memory: when the gateway last sent a frame (stamped by `TimedTransport`), the gap not yet reported, and whether a new session started                                                                                                                                                                                       | 3.20             |
| `IPluralKitIO`     | `PluralKit<RT>`         | PluralKit's message lookup, rate limited, with the error cases on failure                                                                                                                                                                                                                                                      | 1.5              |
| `ISettingsIO`      | `Settings<RT>`          | Guild settings documents, cached: read, write (a pure change), history                                                                                                                                                                                                                                                         | 3.1              |
| `IBanHandoffIO`    | `BanHandoff<RT>`        | In memory: what `/Ban` and `/Unban` know that the ban events don't (who, why, when, the DM), until the event takes it                                                                                                                                                                                                          | 3.3              |
| `IThreadLockIO`    | `ThreadLocks<RT>`       | In memory (C6): each guild's locked threads and when each lock ends, loaded from the database on a guild's first ask and updated by every writer                                                                                                                                                                               | 3.5              |
| `IBotDeletionIO`   | `BotDeletions<RT>`      | In memory: messages the bot is about to delete and why (a `BotDeletion`: thread locked, spam, or purged by whom), so the delete and bulk delete logs record the bot as the deleter without PluralKit or the audit log (Q15); and reactions the bot is about to remove (`ExpectReaction`), which the reaction removal log skips | 3.5, 3.18b, 3.12 |
| `IDeleteClaimIO`   | `DeleteAttribution<RT>` | In memory (an `Atom`): the units each message delete audit entry has given out, so one moderator's delete is credited to one message                                                                                                                                                                                           | 3.10             |
| `IAttachmentIO`    | `Attachments<RT>`       | Downloads a stored message's images, all at once, for a log that uploads them again; never fails                                                                                                                                                                                                                               | 3.10             |

Two runtimes hold the capabilities. **`GrimoireRuntime`** is for events and workers. **`CommandRuntime`** adds
`ICommandIO`, so only a command can reply: an event handler that tries doesn't compile. Each runtime implements
`Has<Eff<RT>, Capability>` once per capability, and a function's `where RT : Has<…>` clause lists exactly the effects
it can have. Both are built from one `GrimoireEnv`; `CommandRuntime` is built per invocation.

`ISettingsIO` is with the other capability interfaces in `Grimoire/Functional/Capabilities` (spec 5.3). Its live
implementation, `LiveSettingsIO`, and its cache's settings, `SettingsCache`, are in `Grimoire/Functional/Settings`.
`IBanHandoffIO` and `LiveBanHandoffIO` live with the feature that owns them, in `Features/Moderation/Ban/BanHandoff.cs`
(spec 3.3), as `IThreadLockIO` does in `Features/Moderation/Lock/ThreadLockIndex.cs` and `IBotDeletionIO` in
`Features/Shared/BotDeletions.cs` (spec 3.5). `IDeleteClaimIO` lives in
`Features/Logging/MessageLogging/DeleteClaims.cs` and `IAttachmentIO` in
`Features/Logging/Attachments.cs`
(spec 3.10).

Helpers in `Effect`: `Done`, `ForSome`, `Validated` (a `Validation` into an effect), `Require`, which turns an
absent `Option` into an error case, and `OrNone`, the reverse for a lookup: its `NotFound` becomes `None`, and every
other failure, an outage included, still fails (TD-12). `Discord<RT>.FindMember` is `GetMember` through it, for "is
this user in the server?" (spec 3.3). Never bind an `Option` directly in an `Eff` query: language-ext fails it with
`Errors.None`, which the boundary treats as a defect.

## 3. Error model

From spec 1.1, section 3.

- **Results** are `Fin<T>`. **Input checks** are `Validation<Error, T>`, which collects every failure; a command
  converts it once, before any I/O (Q2a). **Absent values** are `Option<T>`, never `null`.
- **An error is its case plus a message** (Q2b). Four cases, in `Grimoire.Domain/Errors.cs`, under the closed
  `GrimoireError` base, which derives from language-ext's `Expected` (C1, spec 4.1). A switch over `GrimoireError`
  needs no default arm, and a fifth case would stop the build at every one:

  | Case          | Means                                         | Shown to the user      | Colour           |
  |---------------|-----------------------------------------------|------------------------|------------------|
  | `Invalid`     | Bad input, or an action the rules don't allow | its message            | red              |
  | `NotFound`    | The thing asked for doesn't exist             | its message            | yellow           |
  | `Forbidden`   | Discord or a permission check refused         | its message            | red              |
  | `Unavailable` | A dependency is down (Q1)                     | the generic reply only | yellow (generic) |

- **Any other `Error` is a defect**: an exception, `Errors.None`, or a language-ext error that isn't one of the four.
  Timeouts and cancellations that aren't shutdown count as `Unavailable`.
- **Several errors** (a `ManyErrors`) take their worst case: defect, then `Unavailable`, `Forbidden`, `Invalid`,
  `NotFound`. A refusal shows each distinct message on its own line.
- **A settings write that changed nothing** is a success: `Write<T>.Unchanged`.
- **Exceptions** are only for defects and cancellation. An outage becomes `Unavailable` at the one IO edge that
  catches it.
- **Sum types are closed** (D-23, spec 4.1 Part B): a `closed record` base with `sealed` cases, usually nested in it.
  A switch over one names every case, with `A or B` where cases share an arm, never a `_` or catch-all `var` arm, so a
  new case fails the build (`CS8509` is an error) at every switch it must reach. Switches over enums, strings read
  from a row, and DSharpPlus types keep their `_` arm, since their input isn't closed.

## 4. Boundaries

The boundaries are the only places a failure turns into a reply, a log line or an alert. None of them throws to
DSharpPlus (plan C2): `CommandEvents` and `ClientErrors` (the `IClientErrorHandler`) only see failures that happen before our code runs
(checks, converters) and failures of code that hasn't been ported yet.

### 4.1 Commands

```csharp
[Command("Warn")]
public Task WarnAsync(CommandContext ctx, DiscordUser user, [RemainingText] string reason)
    => runner.Run(ctx,
        (invocation, call) => WarnRequest.Validate(invocation,
            new WarnInput(call, UserSnapshot.From(user), reason)),
        WarnUser<CommandRuntime>.Run);
```

**The command template** (spec 3.2). `/Warn` (`Grimoire/Features/Moderation/Warn`) is the shape the other moderation
commands follow as they're ported:

- **Files (spec 3.5c): one file per action, ordered as its call tree.** `WarnUser.cs` holds the trigger (the
  shell: the attributes, and a method that copies what the core needs into an input record and calls the runner; for
  an event, the handler class; for a worker, the service), then the bare input, then the request with its pure,
  applicative `Validate` (and any pure decision type the action switches on, where it's first used), then the action,
  `Run<RT>`, then the action's helpers. A worker and its core share one file, the worker on top
  (`Lock/LockProcessor.cs`). A feature's output is one file per kind, shared by its actions: `LockSql.cs`,
  `LockTelemetry.cs`, and `LockEmbeds.cs` for the wording two or more files use. Wording only one file uses is at
  its bottom, in the action's pure companion class (`WarnUser.Warned`, beside `WarnUser<RT>`; a worker's is named
  after its core, `LockProcessing.ExpiredLog`), so a feature whose wording isn't shared has no embeds file. Helpers live by how far they're shared: one feature's in its folder
  (`Lock/LockActions.cs`, `Lock/LockChecks.cs`), one module's at its top level (`Moderation/SinSql.cs`,
  `ModerationChecks.cs`, `OutboxBacklog.cs`), several modules' in `Features/Shared/`; a type `Functional/` needs lives
  there (`Functional/Boundary/ModeratorCall.cs`; a capability's payload beside its interface, `Functional/Capabilities/Alert.cs`),
  while a capability's live implementation stays beside the feature logic it wraps (`Shared/Alerts/LiveAlertIO.cs`).
  The one exception is `GuildIssue`, which stays in `Shared/GuildIssues` with its `IssueCheck` and
  `GuildIssueCatalog`: its check names settings-cleanup and lock state, which the runtime doesn't hold. A helper one file uses stays in it, marked `file`. `/Lock`
  (`Moderation/Lock`) shows every part: two commands, an event handler, a worker, feature helpers and all three output
  files.
- **Order inside a file: the call tree, flattened depth first in pre-order.** The entry point is the root; after each
  member come the members it calls, in the order it calls them, each followed by its own callees. A member called
  again stays under the first caller that reached it, and a type goes just before the first member that uses it. A
  file with several entry points (a capability, an SQL module) takes them in the order callers use them, each followed
  by its own tree; in a capability file the `X<RT>` entry point comes first, then the interface, the live
  implementation and the pure model. `MuteProcessing<RT>` (`Mute/MuteProcessor.cs`) reads `Process`, `AfterLift`,
  `Expire`, `AfterRevoke`, `Expired`, `GuildName`, `ReapplyNewer`, `NothingLifted`, `LiftFailed`, the outcomes it
  shares with `/Mute` coming from `MuteOutcomes<RT>`:

  ```
  Process
  └─ AfterLift
     ├─ Expire
     ├─ AfterRevoke
     │  ├─ Expired
     │  │  └─ GuildName
     │  └─ ReapplyNewer
     ├─ NothingLifted
     └─ LiftFailed         (calls Expire: already placed)
  ```
- **A feature that spans modules is a contract in Shared and a part in each module.** `/Diagnostics` and
  `/UserInfo` live in `Features/Shared`, which defines the part's shape and builds the reply from the parts; each
  module returns its part in that shape, and one static list per feature names them, the only place Shared names a
  module (`DiagnosticsParts.All`, `UserInfoParts<RT>.All`). A diagnostics part (`DiagnosticsPart`) opens the
  module's `ModuleRules` over the guild's settings: the overwrite changes Fix writes, a `ModuleScan` the shared
  `DiagnosticsScan<RT>` feeds in batches of channels, its `PartFindings` (problem counts, Check's section, Fix's
  "Still to do") and Fix's lines for its writes, tagged with its own `FixReason`s. Only a module with rules of its
  own has one (Moderation today); the generic settings check covers the rest. A `/UserInfo` part
  (`UserInfoPart<RT>`, e.g. `Moderation/Sins/SinInfo.cs`) returns its `InfoField`s, asked only while its module is
  on, and its queries stay in its module's SQL file.
- **A command group's subcommands each open their own action file.** DSharpPlus registers a group's subcommands as
  methods of one class, so the class is `partial`: the group's file holds only its attributes and constructor, and
  each `[Command]` method is a slice at the top of its action file (`Mute/CreateMuteRole.cs`). A partial class can't
  span namespaces, so an action file in a subfolder namespace puts the slice in a block-scoped namespace of the
  group's, followed by a block for its own namespace.
- **Lookups before writes.** `/Warn` looks the member up before it records the sin, so an outage refuses it with
  nothing recorded. Once something is recorded, nothing after it may fail the command except the reply itself.
- **Every moderator command starts from a `ModeratorCall`** (spec 3.5b, `Functional/Boundary/ModeratorCall.cs`): the
  shell calls the runner's moderator `Run`, whose input takes `(invocation, call)`. After the module gate the runner
  reads the `ModeratorCallInput` through `ModeratorCallRead<RT>` (spec 3.5d): the server's name and owner
  (`Discord<RT>.GetGuild`) and the bot (`Discord<RT>.GetBotMember`), cache first through DSharpPlus's API methods, and
  the invoker as the interaction or message carried them (fresher than the cache, which an interaction doesn't
  update), looked up with `GetMember` only when there's none. A failed read is answered like any failure: an outage
  is the outage reply. The request's `Validate` applies `ModeratorCall.Of(invocation, input.Call)` with its own
  checks. The call holds the
  guild, the guild's name, the acting members (the invoker, the bot and the owner; the moderator's `ModeratorId`,
  `Actor` and username are worked out from the invoker) and the time. Moderation, leveling, custom commands and the
  settings commands all start from it; a settings write passes it to `Settings<RT>.Update(call, change)`. **It doesn't
  authorize:** the check attributes decide who may run a command. Only DSharpPlus's
  `[RequirePermissions]` registers `default_member_permissions`, so Discord hides the command; Grimoire's
  `[RequireUserGuildPermissions]` is checked by the bot alone.
- **One time from the invocation.** `ModeratorCall.At`, the invocation's creation time to the microsecond, is the
  row's time, the embed's and the log's, so tests fix it without a clock. Discord's times count milliseconds, so the
  rounding only keeps a key equal to what Postgres stored.
- **The DM never fails the action.** `ModerationDirectMessages<RT>.Send` (shared) returns a `DirectMessageOutcome`
  (`Sent`, `NotInServer`, `Bot`, `Refused`, `Failed`), and the embed says how it went in a "Notified" field, which the
  mod log gets too. Closed DMs log only a debug line; an outage a warning; a defect an error and a Warning alert.
- **A free-text parameter that ends the command takes `[RemainingText]`**, or a text command keeps only its first
  word.
- **Text arguments DSharpPlus can't read in order are read by the first parameter's converter.** DSharpPlus's text
  processor stops at the first argument that fails to convert, so `Lock/LockArgumentConverters.cs`'s converters read the
  target first and reorder the rest. A command's converters live in a `<Feature>Arguments.cs` beside it
  (`Leaderboard/LeaderboardArguments.cs`).
- **A log channel is checked and set only through `LogChannelSetting<RT>`** (`Features/Shared/Commands`, spec 3.16):
  `LogChannelRequest.Validate` reads the option (off, this channel, a picked one), and `Set<T>` checks the channel
  (`LogChannelCheck.Of` over `PermissionsIn`: a channel that holds posts, View, Send, or Send in Threads for a thread,
  and the log's own needs such as Embed Links) before the settings write. The output pieces several modules share live
  beside it: `TextPages` for paged lists, and `Features/Shared/MentionText` for the mentions of typed ids.
- **Shared moderation pieces** (spec 3.3): `ModerationChecks` (not self, an optional reason where blank means none;
  the guild is the call's), the pure `ModerationRank.Check` over the call's `ActingMembers` (run in the act step,
  after reading the mute role; its refusals are `Forbidden` without a `BotRefusal`), `BotRank.CanGive` (a role below
  the bot's highest; spec 3.5b), and `ModerationEmbeds.Action`, the one action embed (User, Sin Id, Moderator, Reason,
  Notified; a part
  with no value is left out).
- **An action the gateway reports back** (`/Ban`, `/Unban`): the event is the only writer, since it also sees actions
  made from Discord's client. The command leaves a claim in `BanHandoff<RT>` just before the Discord call, cancels it
  on any failure of that call, and waits up to 5 s for the event to record the sin. The event takes the claim, or asks
  the audit log when there is none, and posts the mod log; the command's reply isn't logged.

1. **Privacy** (TD-11): `[PrivateReply]` on the method, `[PrivateReply(DirectMessageOnText = true)]`, or a privacy
   function passed to the runner when it depends on data. `/Level` and `/Leaderboard` pass
   `UserCommandPrivacy<RT>.Of` (spec 3.15): public for a moderator or in the server's user-command channel, otherwise
   private.
2. **Delivery**: slash public, slash ephemeral, or for text: public, DM, or a 🔒 reaction and nothing else (C11).
3. **Gate** (spec 3.1): `[ModuleGate(Module.X)]` on the method or its class. The runner reads
   `Settings<RT>.IsEnabled` inside the root span. Off: refused as `Forbidden` ("This module is disabled in this
   server."), red, before the defer. A failed lookup: the outage path below. It is the only module gate (spec 3.18
   removed `[RequireModuleEnabled]`), and it needs `[RequireGuild]` (a unit test checks).
4. **Read** (spec 3.5d): a moderator command's `ModeratorCallInput`, through `Discord<RT>`, inside the root span.
   Other commands read nothing. A failure takes the paths below, before the defer.
5. **Validate**: pure, over the invocation and what was read. A failure is refused at once, with no defer.
6. **Defer** with the delivery.
7. **Act**: the command's `Eff`, returning a `Reply` (an embed, follow-up pages, an optional guild log post, and
   since spec 3.8 an optional text file, `Reply.WithFile`). A long command shows its progress with
   `Command<RT>.Progress`: milestones at once, counted updates at most once a second; a failed edit never fails it.
   The gate has passed, so it reads its module's documents with `Settings<RT>.Read`.
8. **Render**: the reply, then the log post; or the refusal; or, for an outage or a defect, a log line and an
   Urgent alert first, then the generic "[ID …]" reply.

| Outcome                     | Slash                                                           | Text                      |
|-----------------------------|-----------------------------------------------------------------|---------------------------|
| Success                     | the deferred response is edited; follow-ups keep its visibility | public reply, or DM       |
| Refusal before the defer    | ephemeral initial response                                      | public reply, or DM       |
| Refusal after the defer     | deferred response deleted, ephemeral follow-up (KI-21)          | public reply, or DM       |
| Outage or defect            | Urgent alert, then the generic reply, ephemeral                 | the same, public or DM    |
| Private command run as text | —                                                               | 🔒 reaction, nothing runs |
| Module off (`[ModuleGate]`) | ephemeral initial response, red                                 | public reply, or DM       |
| DM-only command, DMs closed | —                                                               | 🔒 reaction               |

**A command that opens something** (spec 3.17) calls `runner.Open(ctx, input, open)` instead of `Run`: the same
privacy, gate, read and validation, then the act returns an `Opening` (a modal, or an ephemeral message with
components) that is sent as the interaction's first response, with no defer, since Discord accepts a modal only as the
first response. A refusal before the opening is the ephemeral initial response of the table below; a failed opening
is logged and alerted, never retried. Slash only: `/Commands Learn` (the editor) and `/Commands History` (the version
picker). What the opened message's buttons, menus and modal do is an interaction (section 4.5).

Text custom commands aren't commands to DSharpPlus. Their handler reacts ❓ for both "not found" and "not allowed",
so a restricted command's existence isn't revealed (Q44, section 3.17).

The runner records each run's outcome, and `CommandEvents`'s "Command … finished with {Outcome}" line reports it.

A `Forbidden` that carries a `BotRefusal` (Discord refused the bot a permission, section 6) also becomes a guild
issue for the moderators, in all three boundaries: one report per distinct issue, posted at most once a day by
`ReportIssue<RT>`. A refusal by our own rules, or a member's closed DMs, carries none.

### 4.2 Events

`EventRunner.Run(handlerName, guildId, () => effect)`. `NotFound` is a debug line (the thing was deleted while the
handler ran). `Invalid` and `Forbidden` are warnings and a Warning alert. `Unavailable` and defects are errors and an
Urgent alert.

A handler's in-memory state is a capability over an `Atom` or `AtomHashMap`, updated with a pure function (C6), never
a cache: the spam tracker (`ISpamTrackerIO`, spec 3.7) keeps each member's immutable `SpamState` in one `Atom`, scored
by the pure `SpamScore.Next` inside `Swap`, which retries on a race, so concurrent messages from one member get one
verdict. A setup problem a handler meets (a missing role, a refused delete) is a guild issue and an outcome, not a
failure; only outages and defects fail the handler. Nothing after a handler's write fails it before its last step: a
guild log post is only queued (`GuildLogs<RT>.Post` into `GuildLog`'s channel, posted by `GuildLogPublisher`), and a
failed enqueue is caught and logged.

**`MessageCreated` is one handler** (spec 3.9, Q14), `MessageEvents` in `Features/Shared/Messages/HandleMessage.cs`.
It copies the message once into a `MessageContext`, reads the `Modules` document once, and runs the features as
steps of `HandleMessage<RT>`, in order: the thread lock and the spam filter decide (nothing deleted yet), the message
log saves the message, then the lock or the spam filter removes it, or the custom command and then XP run. A message
the lock or the spam filter removes earns no XP and runs no custom command, and the delete log always finds its row.
Each step's gate is a pure function in `MessageGates`; each step is attempted on its own, and
`EventRunner.RunSteps` reports a failed one under `MessageCreated.<step>` (its own alert, a `step.failed` span event)
while the others go on. A feature adds a step and its gate there, never its own
`IEventHandler<MessageCreatedEventArgs>`.
The message log's step is `SaveMessage<RT>` (spec 3.10): it saves a member's message (not a bot's) or a webhook's.
The custom command is the `custom_commands` step, `RunTextCommand<RT>` (spec 3.17): the parse and the access check are
pure, the server's commands come from the cached `CommandCatalog<RT>`, and only a post and its use count reach Discord
and the database.
XP is the `xp` step, `EarnXp<RT>` (spec 3.14): it reads the XP exclusions and the leveling settings, claims the
member's cooldown in `IXpCooldownIO` (an `Atom` of `CoolingMembers`, claimed by the pure `Cooldown.Claim` inside
`Swap`, so of two messages from one member at once only one goes on), then writes the entry with `XpSql.Earn`, whose
insert repeats the cooldown against the stored entries, so a restart doesn't let a member earn twice. A level crossed
posts to the level-up log (`AnnounceLevel<RT>`); every gain then gives the member each reward due and not held
(`GrantRewards<RT>`), so a reward role removed by hand comes back. A reward Discord refuses is a guild issue
(`RewardRolesNotGrantable`), and one that can't be given never stops the others. The edit, delete and bulk delete logs
are their own handlers (`MessageEditEvents`, `MessageDeleteEvents`,
`BulkDeleteEvents`), since those events aren't `MessageCreated`.

**The user log** (spec 3.11, `Features/Logging/UserLogging`) compares a member's profile against what Grimoire
recorded, never against DSharpPlus's before values (DSP-1). `IKnownProfilesIO` holds each member's values as last
recorded (`StoredProfile`, an `AtomHashMap` keyed by guild and user): the startup sync and `GuildCreated` fill it
(`SyncProfiles<RT>`, which adds only missing entries), a join fills its member's entry, a leave forgets it and
`GuildDeleted` forgets the guild's. A member update (`LogProfileChange<RT>`) reads the entry, or the newest stored rows
on a miss, and diffs with the pure `ProfileDiff.Of`. A change is written under a per-user advisory lock by one
statement of conditional inserts (`UserLogSql.Record`: a row only when it differs from the newest one), then the entry
is moved with a compare-and-set `Claim`; only the event whose claim succeeds posts, so two events carrying one change
log it once per guild. History is always recorded; only the posts depend on User Log. Avatars compare by `AvatarKey`
(the image's hash or default number), never by URL, so a stored URL of another size or format is the same avatar.
The join's invite comes from `IInviteIO`, a bridge over `IInviteService` until 3.19.

### 4.3 Workers

A worker derives from `EffectBackgroundService` and returns one `Eff` tick, which runs on `Schedule.spaced`. Each
item goes through `Items.Item(key, work)`, with its own backoff (30 s doubling to 15 minutes). A failed item is
logged, alerted (except `Forbidden`) and backed off, and the next item still runs (F-9). An outage fails the tick
without using up the item's backoff (Q38). Three failed ticks in a row are Urgent, unless the cause is `NotFound`. A
summary line is logged every five minutes. All the state is one immutable `WorkerState` in an `Atom` (C6).

The workers: `MuteProcessor` and `LockProcessor` (outbox items, section 4.4), `SettingsScanService` (spec 3.8d),
`StrandedItemsService` (spec 3.8d) and `LogRetention` (spec 3.13), which deletes saved messages after 31 days, at
most 5,000 a tick, and trims profile history to the newest three once a day. `XpCompaction` (spec 3.14) starts a run
when a day has
passed since its last finished run (`IntervalSchedule.IsDue`, which `LogRetention` uses too), and folds each member's
earned XP older than 30 days into one `EarnedCompacted` entry, 200 members per transaction, one transaction a minute
until one folds nobody. `WarningReports` (spec 3.20) writes the batched warnings every 30 s, then posts the day's report
once its time has come, and writes the batch once more when the bot stops; `GatewayWatchdog` (spec 3.20) assesses the
gateway's silence every 30 s. All the database workers are registered after `DiscordStartService`, so they start
after migrations. Urgent alerts are posted by `UrgentAlertPoster`, a plain `BackgroundService` reading the alert
queue, which never alerts about its own failures. A worker's tick, which is one trace, must end well within the
collector's 30 s tail-sampling
wait, so long work goes one piece per tick with the worker's place kept between ticks (`UsernameBackfill` too). The bot
doesn't delete its own log posts.

### 4.4 Outbox items (spec 3.4)

Mutes and channel locks (spec 3.5) are outbox items: a row whose state moves one way (`Pending` → `Active` →
`Expired` or `Removed`, TD-1) and whose Discord work a worker retries (`MuteProcessor`, `LockProcessor`). A thread lock
changes nothing in Discord, so it's recorded `Active` and the worker only expires it. The rules, from `/Mute` and
`/Lock`:

- **Record first, then act** (KI-55's order). The command writes the sin and a `Pending` row in one transaction, then
  makes the first attempt itself, through the same act step the worker uses (`MuteActions<RT>`, `LockActions<RT>`). A
  role or an overwrite is never changed without a record, and a record never claims a change that isn't made. The
  predictable refusals (the rank, the role order, the bot's permissions in the channel) are checked before anything is
  recorded.
- **A lease, not a handshake.** The new row's `NextAttemptAt` is 30 seconds on, so the worker leaves the first try to
  the command; if the command dies, the worker picks the row up then. Both acting at once does no harm: the Discord
  call is idempotent and every transition is `UPDATE … WHERE "State" = <from>`.
- **Retries live on the row** (`Attempts`, `NextAttemptAt`, `LastFailure`), so a restart keeps them, and the due query
  skips a row until its time. The schedule is pure (`OutboxSchedule`): 1, 5 and 15 minutes, then give up for a
  lift (TD-4) or hourly for an apply.
- **Expected failures are stored, not raised.** A refusal or a vanished member or role is written to the row as an
  `ItemFailure` and reported to the guild, and the item succeeds. Only an outage (no try used, the tick fails) and a
  defect (stored, then alerted) reach the worker boundary.
- **Nothing to do is no request.** A lock that's already set, or a channel already as it was, sends nothing
  (`LockPermissions.IsLocked`, `IsRestored`), so a retry after a lost update costs one read.
- **A lost race is repaired after the fact.** When an expiry's update finds the item already ended (a newer mute or
  lock replaced it), the worker applies the newer one again.
- **A system mute never replaces one in force.** The spam filter records through `MuteActions<RT>.RecordUnlessMuted`
  (spec 3.7): a member with a mute in force keeps it, and nothing is written; the insert's `ON CONFLICT` on
  `IX_Mutes_InForce` closes the race with a `/Mute`. A mute's `SetBy` is a `ModerationActor`: `System` is a `NULL`
  `ModeratorId`, as on `Sins` (defect 28).
- **Leaving doesn't end a mute.** The member-joined handler gives the role back, and a check after each guild
  download gives it back to members who rejoined while the bot couldn't see the join (`MuteRestore`).
- **An item in a server the bot was removed from expires at its end** (spec 3.8d): the workers never act in a server
  the bot isn't in, so `StrandedItemsService` (`Features/Moderation/StrandedItems.cs`) expires each item past its end
  there, once Discord answers that the server is unknown, with `ItemFailure.BotRemoved` for a mute or channel lock (its
  role or overwrite was never undone; a thread lock has nothing to undo). If the bot is invited back, one guild
  issue lists them, `/Unmute` takes off the role such a mute gave, and `/Unlock` restores the overwrite such a lock
  saved, as for a lift that gave up.

### 4.5 Interactions (spec 3.17)

Buttons, menus and modal submits go through the third runner, `InteractionRunner` (`Functional/Boundary`), never
their own `IEventHandler` logic. A feature's handler (`CommandEditorEvents`) hands the event and its route table to
`runner.Run(args, routes)`; the runner copies the event into an `Interaction` (an `Invocation`, the parsed custom id,
the menu's values, the modal's text fields, the member as carried) and runs `InteractionBoundary<RT>` on
`GrimoireRuntime`, with the answer capability `IInteractionIO` for that one interaction (`LiveInteractionIO`).

- **Custom ids are `feature:action:token`** (`InteractionId`, at most 100 characters). The route table is a pure
  function from the id (and the menu's values) to an `InteractionRoute<RT>`: its name (the span's route tag, from a
  bounded set), its module, the permission it needs, and the act `(Interaction, ModeratorCall) => Eff<RT, Answer>`. An
  id that isn't the feature's gets no route, and the runner does nothing.
- **The token names state the feature keeps in memory**: for custom commands, one `EditorSession` per moderator per
  server (`ICommandDraftsIO`, an `Atom` updated with the pure `EditorSessions`; an editor's `CommandDraft` or a
  picker's `VersionPick`), 30 minutes after its last change, by the interaction's own time. A newer session replaces
  the older, whose token then finds nothing; a restart drops them all. A route that finds no session closes the
  message with a sentence ("This draft expired. …"), and a modal submitted too late shows the text typed.
- **The boundary**: the route's module gate (`Settings<RT>.IsEnabled`), then its permission against the presser's
  permissions at that press (Administrator holds all), then the `ModeratorCall` read as for a command (section 4.1),
  then the act, whose `Answer` is sent as the first response: `Update` redraws the message the component sits on
  when that message is ephemeral (a modal opened from a command, or a button on a public message, has none to redraw,
  so its answer is a new ephemeral message), `Private` sends a new ephemeral message, and `Modal` opens a modal. An
  answer's `Log` is posted after it is sent. Nothing defers; nothing is retried.
- **Shared editors** (spec 3.17c). A channel setting with a hierarchy (XP channels, the spam filter's and the message
  log's channels) is a map of channel rules, Always or Never, where the nearest rule up thread → channel → category
  wins; it is edited through the channel rules editor (`Features/Shared/ChannelRules`), described by a
  `ChannelRuleSet<TDoc>` (custom id prefix, wording, module, permission, and how to read and change the document). A
  list of members and roles (the XP ignore list, the diagnostics ignore list) goes through the list editor
  (`Features/Shared/ListEditor`), described by a `ListEditorSet<TDoc>`. Both show the whole setting as text, paged,
  and use select menus (25 at most) only to pick changes; each pick writes straight away through `Settings<RT>.Update`
  and is logged when it changed something. They keep no session: the token is the page.
- **Text launchers.** A text command that opens an editor (`CommandRunner.Open` with a launcher) posts a public
  message with one button (`EditorLauncher.Of`); the button's route opens the editor privately for whoever pressed
  it, after the same module and permission checks. The launcher is never edited.
- **Failures** end as for a command: a refusal is an ephemeral red reply and an information line; an outage or a
  defect an Urgent alert, then the generic "Something went wrong … quote ID" reply; a failed answer a Warning alert.
  The root span is `interaction {route}` (section 8), and the "finished" line is written inside it.

## 5. Data access

From spec 1.3. Runtime code reads and writes Postgres through Dapper; EF Core stays for migrations and the model
snapshot (plan C3). Since spec 2.0, one migrations-only context (`GrimoireMigrationsDbContext`, in
`Grimoire.Migrations`) migrates both schemas as one ordered chain, so a data copy always runs before the change that
depends on it. Since spec 5.4 it is the only EF context and holds all the EF code: its own entity classes (one per
table, never used outside the project), configurations, value converters and id conventions. It shares the one
`NpgsqlDataSource` with Dapper, so there is one connection pool.

- **A statement is a value.** `Sql.Read(name, text, parameters)` or `Sql.Write(…)`, built by pure functions in the
  feature's SQL module (`SinSql`, `SettingsSql`). The name ("Sins.Insert") is what the fake database answers by,
  what error logs show, and (from 1.6) the span name. Quote identifiers as EF created them (`"Sins"."GuildId"`).
- **`Db<RT>`** has `Query`, `QueryOptional`, `QuerySingle`, `Execute`, `WriteReturning`, `Transaction` and `Fold`.
  Bind an absent row through `Effect.Require(…, new NotFound(…))`; `QuerySingle` on zero rows is a defect. A write
  that returns a row (`INSERT … RETURNING`) runs through `WriteReturning` (spec 3.2), which says so at the call site,
  is never retried, and refuses a `Sql.Read` as a defect.
- **Only reads are retried**: three times, under a second, and only while the failure is transient. A write,
  including an `INSERT … RETURNING` run through `Query`, is never retried (Q25), nor is anything in a transaction.
- **A transaction's body is `IO`, not `Eff`**: only SQL (through the session) and pure code run inside, so nothing
  holds a transaction open across a Discord call. It commits on success and rolls back on failure, keeping the
  body's error case.
- **Streaming** (`Fold`) runs a pure step over an unbuffered reader. Work that calls Discord per row reads bounded
  pages with `Query` instead, so no reader stays open across it (P-15).
- **Never catch a constraint exception.** Write the race into the statement (`ON CONFLICT DO NOTHING`, a CTE,
  `INSERT … SELECT … WHERE EXISTS`). A violation that still happens is a defect.

**The XP ledger** (spec 3.14). `XpHistory` holds one row per entry; a member's XP is the sum of their rows, and
their level comes from it through `LevelCurve`. An entry is an `XpEntry` (`Earned`, `EarnedCompacted`, `Awarded`,
`Reclaimed`, `Migrated`), written through `XpSql`; its time column is `At`. Compaction (`CompactXp<RT>`) runs each
batch in one `RepeatableRead` transaction: it reads the members' totals, folds their old `Earned` and
`EarnedCompacted` rows into one row at the newest folded row's time, reads the totals again, and commits only when
every total matches (`CompactionCheck`). A mismatch rolls the batch back and is an Urgent `CompactionMismatch` alert.

**The public schema** (spec 2.3). Every id column of a live table is `bigint` (P-9), stored through `long`
converters by convention (`StronglyTypedIdConventions`). The legacy tables from `main` are outside the EF model and keep
`numeric(20,0)` until P-7 drops them; no foreign key joins them to a live table.

- **Pardons** (Q8): one `Pardons` row per sin, keyed by `SinId`, holding who first pardoned it and when. Neither
  changes. The reason is in `PardonReasonHistory` (`SinId`, `SetAt`, `Reason`, `ModeratorId`): a re-pardon adds a row,
  and the latest is the reason shown. `/Pardon` is one statement (a CTE that inserts the pardon only if it is missing,
  then the reason), so two at once leave one pardon and two reasons.
- **Discriminators are readable strings** (Q9): `XpHistory."Type"` (`Earned`, `Awarded`, `Reclaimed`, `Migrated`) and
  `MessageHistory."Discriminator"` (`Created`, `Edited`, `Deleted`, `DeletedByModerator`). **`Sins."SinType"` is the
  exception**, an `integer`, so `SinSql` sends `(int)SinType`.
- **Sins** (DD-4, spec 3.2): new code records a `NewSin` (no id) through `SinSql.Insert`, one statement that inserts the
  sin and its first reason and returns the id the database assigned. Only the database makes a `Sin`.
- **Reading sins** (spec 3.6): a sin is read as a `Sin` (`Grimoire.Domain`; `SinRecord` until spec 5.4): its newest
  reason and its pardon
  as one `Option<SinPardon>` (the first pardon's moderator and date, the newest pardon reason, Q8b). `SinSql.Find`
  gives one sin of a guild (with the newest username and whether its mute is in force), `SinSql.ForUser` a user's
  sins, `SinSql.CountsByModerator` a moderator's counts. **Where a sin stands comes only from `SinStanding.Of`**
  (DD-1): `Active`, `Lapsed(at)` or `Pardoned(by, at, reason)`, from the sin, its pardon, the guild's
  `AutoPardonWindow` (`ModerationConfig.AutoPardon`) and the time; never from SQL and never stored. A pardon wins
  over a lapse. `SinCounts` only counts; the caller picks the sins.
- **The message log** (spec 3.10): `MessageLogSql.Save` writes a message, its `Created` history row and its
  attachments in one statement (a CTE), so a replay conflicts and writes nothing. The reads return a message with its
  proxy link, the shown author's stored avatar and username, and its whole history as parallel arrays. **Whether a
  message is live or deleted, and its text, come only from `MessageState.Of`** over its history rows (DD-3): the first
  delete is final, and the newest `Created` or `Edited` row is the text. An edit's row is keyed by
  Discord's edit time, so a replayed edit writes nothing.
- **Reactions** (spec 3.12) are written only through `MessageLogSql.AddReaction`, `RemoveReaction` and
  `ClearReactions`, and read through `ReactionsOf`. The add is one upsert (Q16) that finds the saved message
  `FOR KEY SHARE`, revives a removed row with the new time and leaves a present one alone, so a replayed add can't
  make an old reaction look new. **A reaction's state comes only from `ReactionState.Of`** over `RemovedAt` (DD-3).
  Bots' reactions aren't recorded. A single removal returns when the reaction was added, and the removal log posts it
  when that was within the MessageLog document's window and the bot didn't announce it.
- **A write that must find its parent row** (`SinSql.Pardon`, `AddReason`, `PublishSql.Remember`, and the message
  log's `RecordEdit`, `RecordDelete`, `RecordDeletes`, `LinkProxy` and `AddReaction`) selects it in a
  CTE `FOR KEY SHARE` and inserts from that CTE. A concurrent delete then either waits for the write or has already
  removed the row, which the statement reports (`Found`) instead of failing on the foreign key.
- **`ServerDisplayNameHistory`** (TD-9; was `NicknameHistory`) holds a member's name on a server over time. Until 3.11
  it records nicknames, and `null` means the nickname was cleared.
- **`leaderboard_view`** is a materialized view refreshed every 15 minutes (Q12, the `LeaderboardRefresh` worker). It
  ranks members with more than 0 XP per guild (Q12b), breaks ties by `UserId` (defect 23, enforced by a unique
  `(GuildId, Rank)` index), and holds only `GuildId`, `UserId`, `TotalXp`, `Rank` and `RefreshedAt`, the time of the
  refresh, which the leaderboard shows (spec 3.15). The leaderboard
  reads each shown member's newest display name and username live from the history tables (`LeaderboardSql.Page`) and
  names them only through `MemberName.Of` (`Features/Shared/MemberNames`, whose `MemberNameSql` joins the custom
  command boards use too); `UsernameBackfill` records a username once for ranked users who have
  none.
- **A moderator changes a member's XP** only through `XpSql.Award` and `XpSql.Reclaim` (spec 3.15). A reclaim runs
  under `XpSql.ReclaimLock`, a transaction advisory lock per member in its own two-key space, and takes at most what
  the member has.

**The Settings schema** (specs 2.2 and 2.5). Its ids are `bigint` (P-9). It has four tables: `GuildSettings`,
`Mutes`, `ChannelLocks` and `ThreadLocks`.

- **Guild settings are versioned JSON documents** (TD-6, C13): `"Settings"."GuildSettings"` holds one row per
  `(GuildId, Document, Version)`, with a `jsonb` value and who/when. There are six documents: `Modules`, which holds
  all six on/off flags, and `General`, `Leveling`, `MessageLog`, `Moderation` and `UserLog`, which each hold only that
  module's settings. The latest version is in force. A missing document or field is the default, and the
  default isn't written. The records and their encoding are in `Grimoire.Settings/Domain/Documents`
  (`SettingsJson`): snowflakes are strings, durations whole seconds. A write applies a pure change to the latest
  version (`DocumentWrite.Plan`, pure) and inserts the next one only if that is still the latest
  (`SettingsSql.InsertNextVersion`, never retried). A writer that loses the race re-reads and re-applies, up to three
  times. A change that leaves the document equal stores nothing (`Write.Unchanged`, which carries no wording: each
  command words it, DD-10). A write reads the latest version from the database, never the cache.
- **The settings cache** (spec 3.1): one named FusionCache, `Settings` (`SettingsCache`), one entry per guild and
  document, 11 kinds, each the parsed record with its version (`StoredDocument<T>`). Entries last an hour (Q19).
  `LiveSettingsIO` remembers the newest version it wrote of each entry, and a read that finds an older one in the
  cache (a fill, or a load finished in the background, that overlapped a write: SET-9, KI-119) expires it and loads
  again, at most three times. Fail-safe (SET-10) serves the last good value for up to a day when a load fails, and
  when a load takes over 2 s; the database is tried again every 30 s. Only a guild not loaded since startup, or for a
  day, fails during an outage. A write stores what it wrote in the cache (write-through, OQ-1), and an unchanged
  write stores what it read, so a direct SQL edit is picked up (KI-103). The module gate reads only `Modules`; ported
  events and workers read a module's documents with `Settings<RT>.WhenEnabled<T>`, which never loads a disabled
  module's document (C13). The thread lock set (until 3.5) uses the same cache. The unnamed `HybridCache` is left to
  the spam tracker and the audit log parser until 3.7 and 3.10, which removed both users.
- **The custom commands cache** (spec 3.17): the named FusionCache `CustomCommands` holds each server's current
  commands as one `Catalog` (the newest version per name), read only through `CommandCatalog<RT>`. Entries last an
  hour, with fail-safe for a day. Every write (`CustomCommandSql.Save` from the editor or the picker, `Forget`) calls
  `CommandCatalog<RT>.Forget`, which drops the entry and counts the server's writes; a read that finds a catalog
  loaded before the newest write loads it again, at most three times.
- **What settings point at** (spec 3.8c): every setting that names a channel or role is declared once, in
  `Features/Shared/SettingsCleanup/SettingReferences.cs`: `SettingReferences.Of` lists them as `SettingReference`s,
  and `Cleanup.WithoutChannel`/`WithoutRole` take a deleted id off each document. A new setting that names a channel
  or role goes there; a reflection test fails until it does. When Discord deletes a channel, thread or role, the
  `ChannelDeleted`/`RoleDeleted` handlers clean every document of a module that's on, written as the bot, and tell
  the moderators: a guild issue when a log, the user command channel or the mute role must be set again, otherwise a
  line in the moderation log. A module that's off is left alone, as everywhere.
- **The weekly settings scan** (spec 3.8d): `SettingsScanService` scans each joined server once a week for settings
  naming channels and roles that are gone (deleted while the bot was offline or their module off). It asks Discord
  about each one the layout lacks (`Discord<RT>.Existence`), removes only what Discord says is deleted, through the
  same `Cleanup<RT>.Many` the delete handlers use, and writes only after `Discord<RT>.ConfirmJoined` says, past the
  cache, that the bot is in the server. A document that names a channel or role is declared in `SettingReferences`,
  `Cleanup` and `Cleanup<RT>.Many`.
- **Guild issues are kept per guild** (spec 3.8c, Part B): `ReportIssue<RT>` (spec 3.20) records each issue in
  `GuildIssues`
  (one row per guild and code, kept seven days, pruned by the daily warning report) before posting it to the mod log
  itself, at most once a day per guild and issue, taking the throttle only when the post went out, with an
  `IssueCheck` saying how to tell later whether it still holds and an `IssueFix` saying whether `/Diagnostics Fix` can
  likely fix it. `IssueChecks.StillHolds` rechecks one from the layout and the documents; `RecordedIssues<RT>` reads
  and clears them for Check and Fix. What a log channel needs is `LogChannelRules`.
- **Settings collections are documents too** (C14, spec 2.5): `Rewards`, `XpExclusions`, `MessageLogOverrides`,
  `SpamFilterOverrides` and `DiagnosticsIgnores` are five more kinds in `GuildSettings`, written the same way. Each
  collection is keyed in the JSON, a LanguageExt `Map` or `Set` keyed by snowflake, so a key can appear only once and
  "off" is a missing entry, not a row of its own. `Map` and `Set` compare by value and keep their keys sorted, so the
  same content always writes the same JSON. The snowflake ids implement `IComparable<T>` for this. A collection write
  uses `UpdateDocument<T, TResult>`, whose pure change also returns what it changed against the version it replaces (the
  targets newly excluded, or a reward's `RewardChange`), so the reply is right even after a lost race. The pure
  decisions live on the documents: `XpExclusions.ExcludesMessage`, `MessageLogOverrides.ShouldLog` (the walk up
  through a channel's parents).
- **Mutes, channel locks and thread locks are one row each** (TD-1, TD-2), whose `State` only moves forward:
  `Pending` → `Active`, and `Pending` or `Active` → `Expired` or `Removed`. A check constraint requires exactly the
  fields each state needs. A partial unique index allows one row in force per member or channel. The state is the
  `ItemState` union in C#, mapped from a flat row (`MuteSql.MuteRecord`, `LockSql`'s lock records). Each change is an `UPDATE … WHERE
  "State" IN (…)`, so a race with the expiry poll updates no row and reads as `NotFound`. Until 3.4 and 3.5 add the
  processors, the commands act first and record `Active`.

**Errors** (`DatabaseErrors.Classify`, the one place a database exception becomes a value):

| Failure                                                                                                             | Becomes                                   |
|---------------------------------------------------------------------------------------------------------------------|-------------------------------------------|
| The run's token cancelled (shutdown)                                                                                | `Errors.Cancelled`                        |
| Connection refused or lost, a timeout, the pool exhausted, Postgres classes `08` and `53`, `57P01`–`57P03`, `57014` | `Unavailable`, transient (a read retries) |
| `40001` serialization, `40P01` deadlock                                                                             | `Unavailable`, not retried                |
| Constraint (`23xxx`), syntax or unknown column (`42xxx`), data (`22xxx`), a mapping error, anything else            | defect                                    |

Either way the error keeps a `DatabaseException`. Its message, which the alert shows, names the statement, whether it
was a read or a write and in a transaction, the SQLSTATE and its name, Postgres's message, and the schema, table,
column, constraint and type. Its `ToString()`, which the log writes, adds the hint, position, context, routine and the
parameter names, then the Npgsql exception. Neither holds a parameter value or Postgres's `Detail`, which is why the
built connection string has no `Include Error Detail`. A connection failure names the host and port and the socket
error, never the connection string.

**Type handlers** (`Grimoire.Data/Dapper/DapperTypeHandlers.cs`, registered by `AddEffectRuntime`):

- Every id is sent and read as `bigint`, which every live column is since spec 2.3 (P-9). `ReadSnowflake` still
  accepts a `numeric` value, for a legacy table read by raw SQL; nothing does so today.
- The text value types go through their `FromDatabase` (or `Create`), `DateTimeOffset` is UTC, and `Option<T>` of
  each is `NULL` for `None`. A unit test checks by reflection that every stored domain type has a handler.
- `Jsonb<T>` documents use System.Text.Json (`RegisterDocument<T>(options)`): unknown fields are ignored, missing
  ones take the record's defaults, and one that doesn't parse is a defect.
- **Not through handlers.** Enums: pass `ToString()`. Dapper sends the number, which an insert into a `text` column
  stores without complaint and a comparison refuses. `ModerationActor`: read the column as `long?` and map it with
  `DatabaseColumns.Actor`. Arrays: `= ANY(@ids)` takes `DatabaseColumns.Ids(…)`. Rows: read into a private row
  record next to the SQL and map it to the domain type with a pure function.

**Tests.** Unit tests run pipelines against `FakeDatabase` (in `TestEnv`), which answers by statement name, records
every call in the `Journal` (with `begin`, `commit` and `rollback` around a transaction), and can fail a statement a
given number of times. SQL tests live in `Grimoire.IntegrationTests/Database/`, one class per SQL module (`WarnSqlTests`
for `WarnSql`). They build the production `Sql` value and run it through `DatabaseTestEnv`, the live
capability over the test container. `DatabaseTestEnv` sends every `Sql.Read` to a read-only connection, so a
statement marked as a read that writes fails its test.

## 6. Discord

From spec 1.4. Ported code calls Discord through `Discord<RT>`, never DSharpPlus directly.

- **Ids in, snapshots out.** `IDiscordIO` takes ids and returns Grimoire records (`ChannelSnapshot`,
  `UserSnapshot`, `MemberSnapshot`, `RoleSnapshot`, `MessageSnapshot`), because DSharpPlus's entities can't be built
  in a test (plan C5). Each snapshot's `From` is the one place its entity is read. The live capability resolves ids
  with DSharpPlus's own lookups, which return its cached entity and ask REST only on a miss; Grimoire keeps no cache of
  Discord entities.
- **The bot as a member** comes from `Discord<RT>.GetBotMember(guild)` (spec 3.5d), `GetMemberAsync` with the bot's
  id, never `DiscordGuild.CurrentMember`, which reads the cache alone and is `null` on a miss. `GetLayout` uses the
  same read.
- **Only lookups and idempotent calls are retried** (Q25): three times, under 4 s, while the failure is transient.
  New messages, follow-ups, DMs, log posts and initial interaction responses are never retried, because a 502 may
  come after Discord already did it. Nor are the moderation actions (ban, unban, kick), though Discord treats them as
  idempotent: a retry after a lost answer misleads the moderator, since a repeated unban gets a 404, "not banned"
  (spec 3.3). The ban events' lookups (`GetBan`, `FindAuditLogEntry`) and the delete log's `RecentDeletes` (the newest
  ten message or bulk delete entries, spec 3.10) are reads and are retried. Who deleted a message comes only from
  `DeleteAttribution<RT>`, which claims one unit of an entry's count per delete, so two deletes never take the same
  one (defect 13, KI-64). A delete that finds the message gone counts as done. `Discord<RT>` makes the
  choice per call. A command's replies go through `ICommandIO`, not `Discord<RT>`: `LiveCommandIO` retries only the
  edit of an existing response and the delete of a deferred one, on the same schedule and rule (spec 5.1).
- **Adding an operation:** a method on `IDiscordIO` taking ids; in `LiveDiscordIO`, a `DiscordOperation` (name,
  action, target, guild, channel, the permission it needs) and the call through `Call`/`Attempt`, with no
  try/catch; in `Discord<RT>`, retried or not; the same in `FakeDiscord`; integration tests for success, 404,
  403/50013 and 500.
- **A channel's messages** (spec 3.18b): `Discord<RT>.GetMessages(guild, channel, before, limit)` reads one page of up
  to 100, newest first, and is retried. `BulkDelete(guild, channel, ids, reason)` deletes 2 to 100 in one request and
  is never retried. It goes by id through the bot's own `DiscordRestApiClient` (from DSharpPlus's
  `DiscordRestApiClientFactory.GetCurrentApplicationClient()`, the instance `DiscordClient` uses), since
  `DiscordChannel.DeleteMessagesAsync` takes entities a snapshot can't give back: the one place Grimoire calls
  DSharpPlus's REST client directly. The 14-day limit is checked before the call (`PurgeWindow`).
- **A guild's invites** (spec 3.19): `Discord<RT>.GetInvites(guild)` returns an `InviteListing` (each invite as an
  `InviteSnapshot`, with its `InviteLimit` and `InviteExpiry`, and whether the guild has a vanity URL), and is
  retried. Without Manage Server in the bot's server permissions it is `Forbidden` before any request. Which invite a
  join used comes only from `InviteTracking.Listed`, through `Invites<RT>.Used`: the listing compared with the tracked
  state (`IInviteTrackerIO`, an `AtomHashMap` changed by pure transitions). Invite deletes never read the audit log;
  a deleted invite is `Gone(at)` and can explain a join for 30 seconds. `ShowStatus` sets the "Watching …" activity
  and is retried.
- **A whole guild** (spec 3.8): `Discord<RT>.GetLayout(guild)` returns a `GuildLayout` (every role, every channel with
  its overwrites, the bot as a member) through `GetGuildAsync` and `GetMemberAsync`, cache first. Its `Groups()`
  says which channels are synced with their category.

**Errors** (`DiscordErrors.Classify`, the one place a Discord exception becomes a value). `DiscordFailure.Read` reads
the exception once (the status, which DSharpPlus keeps on `UnauthorizedException` for both 401 and 403, and the JSON
`code` and top-level `message`); the decision is a pure function of that.

| Failure                                                                                                     | Becomes                                                                                                                                                           |
|-------------------------------------------------------------------------------------------------------------|-------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| The run's token cancelled                                                                                   | `Errors.Cancelled`                                                                                                                                                |
| 404                                                                                                         | `NotFound` ("That member no longer exists."). On the guild lookup itself, also 403 50001: "The server is no longer available to me." (provisional, spec 1.4 OQ-9) |
| 403 50013 Missing Permissions, 50001 Missing Access                                                         | `Forbidden` naming the permission (and the role order for member and role actions), with a `BotRefusal` when the call has a guild                                 |
| 403 50007                                                                                                   | `Forbidden`: closed DMs, no refusal                                                                                                                               |
| 401                                                                                                         | defect: the token is bad                                                                                                                                          |
| 400, 405, 413, a bulk delete of old messages                                                                | `Invalid`, quoting only Discord's top-level message, never its `errors` (which can echo content)                                                                  |
| 5xx, a timeout, a lost connection                                                                           | `Unavailable`, transient                                                                                                                                          |
| A rate limit DSharpPlus couldn't absorb; a `NullReferenceException` inside DSharpPlus's REST client (KI-54) | `Unavailable`, not retried                                                                                                                                        |
| Anything else                                                                                               | defect                                                                                                                                                            |

Each `Unavailable` keeps a `DiscordCallException` naming the operation and the status, for the log and the alert.

**What's retried** (Q25): reads, `DeleteMessage`, since spec 3.4 `GrantRole` and `RevokeRole`, and since spec 3.5
`SetEveryoneOverwrite`, since spec 3.8b `SetOverwrite` under it (the value is computed before the call, so a retry
sends the same one), `DeleteReaction`,
and since spec 3.6 `EditMessage` (it sets the whole content), which are idempotent and change nothing the moderator sees
on a second try. Never: anything that creates a message, and a
ban, unban or kick (spec 3.3), where a retry after a lost answer gives the wrong reply, `CreateRole` (spec 3.8b),
where a retry makes a second role, and `BulkDelete` (spec 3.18b), whose deletes the moderator sees. `GetInvites` and
`ShowStatus` (spec 3.19) are retried. `JoinedGuilds` reads
DSharpPlus's cache and makes no request; `GetGuild` gives a guild's name and owner.

**Permissions in a channel** come from `PermissionsIn(guild, channel, user)` (spec 3.5), never DSharpPlus's
`GetPermissionsForMemberAsync`, which `LiveDiscordIO` alone calls (calculated from the cache, no request).
`GetOverwrites` gives a channel's overwrites as `OverwriteSnapshot`s. Discord lets a bot allow or deny only what it
holds in the server or through its role's allow on the channel's category, unless a person granted it Manage
Permissions (a Manage Roles allow) in the channel; a bot can't give itself that allow, and it can't edit a voice or
stage channel at all without Connect there (spec 3.8b section 0). `BotWrites.CanWrite` is that rule; `FixPlan.Of`
trims each edit to it and the diagnostics ask for the rest as server permissions. A write replaces the overwrite
whole, so `BotOverwrite.Merge` keeps every bit it allowed, a person's Manage Roles grant included. A log channel's check
(`LogChannelCheck.Of`, spec 3.16) reads the bot's permissions there through `PermissionsIn` too.
`/Diagnostics Fix` writes the plan; `/Diagnostics` doesn't count the bot's own overwrite as escaping a mute. The plan
is built from `ChannelChange`s (Moderation's from `ModerationChanges.Of`, the log and issue repairs from
`Repairs.Of`), merged into one edit per overwrite, so Fix runs whatever modules are on.

**Guild logs.** A post is one `GuildLogMessage` record (Q26): guild, type, `At` (when the event happened, never when
it's posted) and the message, built by `Text`, `Embed` or `Of`, which stamp any embed without a timestamp with `At`.
`GuildLogs<RT>.Post(guild, type, build)` is the only way ported code posts one: it asks the gate in `GuildLog`
(module on and a channel set, both cache hits) and runs `build` only then, on the caller, never in the publisher's
single reader (Q26b). The publisher checks the setting again, posts once through the Discord edge, and reports a
deleted channel or a refused post as a guild issue.

**The gateway's health** (spec 3.20) comes from the transport, not from DSharpPlus's events, which nightly-02624
still never raises for a disconnect or a resume (DSP-2). `TimedTransport` decorates DSharpPlus's `ITransportService`
(`AddTimedTransport`, registered last) and stamps every frame it reads into `IGatewayHealthIO`. Heartbeat acks come at
least every ~41 s, so a minute without a frame is a gap (reported as a warning once it ends, "resumed" or "new
session" by whether `SessionCreated` followed) and two minutes is an urgent `GatewayDisconnected`.

Problems found in DSharpPlus itself go in [`upstream/dsharpplus.md`](upstream/dsharpplus.md), for the owner to report
or fix. Grimoire contains them at this edge and never reaches into DSharpPlus's internals.

**Tests.** `FakeDiscord` (in `TestEnv`) is a small in-memory guild: a lookup of something it doesn't hold is
`NotFound`, every call is in the `Journal` as `discord Name`, and an operation can be told to fail by name
(`FakeDiscord.Outage()` for a transient one, `FakeDiscord.MissingPermission(…)` for a refusal). `FakeGuildIssues`
records reports. The live edge's tests (`Grimoire.IntegrationTests/Shared/Discord/`) run it against the fake REST.

## 7. PluralKit

From spec 1.5. Ported code asks PluralKit about a deleted message through `PluralKit<RT>.Lookup(message, createdAt)`.

- **What it answers** is a `ProxyLookup`: `NotAsked` (PluralKit is off, or the message is over 60 s old),
  `NotProxied` (PluralKit's 404 with code 20006), `ReplacedByProxy(link)` (PluralKit deleted this original; the
  `ProxiedMessageLink` is already built), `ReplacedByProxyOfDeletedMember` (the same, but PluralKit sent no system or
  member because the member was deleted: nothing is logged or linked, Q37) and `IsTheProxy`. PluralKit's strings are
  parsed once, in `PluralKitMessage.Classify`.
- **The rate limit.** PluralKit publishes 10 lookups a second; the live capability keeps to 5 with a token bucket (one
  token every 200 ms, a burst of 2, so never more than 7 in a second) and queues up to 50 lookups, about 10 s, instead
  of refusing them (Q24). Past that the lookup fails at once.
- **Retry and cap.** `PluralKit<RT>` retries an outage or a 429 twice (about 0.5 and 1 s), each attempt waiting its
  turn in the bucket, and gives up after 15 s in all. Each HTTP attempt has 5 s.
- **Errors** (`PluralKitErrors`, the one place an answer or exception becomes a value). Every failure is
  `Unavailable` carrying a `PluralKitCallException` with its `PluralKitProblem`, except a defect:

| Answer                                                     | Problem                 | Retried | The delete log's fallback logs it as |
|------------------------------------------------------------|-------------------------|---------|--------------------------------------|
| 5xx, a timeout, a lost connection                          | `Outage`                | yes     | Information                          |
| 429                                                        | `RateLimited`           | yes     | Warning                              |
| The bucket's queue is full                                 | `QueueFull`             | no      | Warning                              |
| Past the 15 s cap                                          | `TooSlow`               | no      | Information                          |
| 401, 403, 400, a 404 without code 20006                    | `Refused`               | no      | Warning, and a Warning alert         |
| A body that isn't the message, or is about another message | `Unreadable`            | no      | Warning                              |
| Anything else                                              | `Unexpected` (a defect) | no      | Error, and a Warning alert           |

- **The delete log never loses a delete to PluralKit** (I-3): `DeletedMessageLookup<RT>.Run` logs a failure as above
  and answers `NotProxied`. Only cancellation gets through.
- **Configuration.** `PluralKitOptions.From` reads `pluralkitApiEndpoint`, `pluralkitUserAgent` and `pluralkitToken`
  when the capability is first resolved. With any missing, the capability is `DisabledPluralKitIO` and one warning
  names them (KI-101).

**Tests.** `FakePluralKitIO` (in `TestEnv`) answers for the messages it `Knows` and can fail. The live capability's
tests (`Grimoire.IntegrationTests/Shared/PluralKit/`) run it, with its HttpClient and bucket, against `FakePluralKit`.

## 8. Telemetry

From spec 1.6. OpenTelemetry traces, metrics and logs, exported over OTLP/HTTP from the bot's own process to
`otel-lgtm` on the owner's home server. Setup and use: [`operations/telemetry.md`](operations/telemetry.md).

- **One capability, `ITelemetryIO`.** `Telemetry<RT>.Span(operation, effect)` runs the whole effect, with its
  runtime, inside a span (`MapIO`), so the span is `Activity.Current` for everything the effect awaits: retries,
  timeouts and forks included. Npgsql's and `HttpClient`'s own spans nest under it. A span can't be started by one
  `IO` and stopped by another, because `Activity.Current` is an `AsyncLocal`.
- **Where spans open.** Root spans: `CommandBoundary.Run` (`command {name}`), `InteractionBoundary.Run`
  (`interaction {route}`, tagged `grimoire.interaction.route`; spec 3.17), `EventBoundary.Run` (`event {handler}`), each
  worker tick (`worker {task}`), each guild log post (`guildlog post`, linked to the span that queued it), each urgent
  alert post (`alert post`) and each guild issue
  report (`guild issue`, linked to the span that raised it; spec 3.20). Children: every `Db<RT>` call (`db {Sql.Name}`,
  `db transaction`), every `Discord<RT>` call (`discord Discord.{Method}`), `PluralKit<RT>.Lookup` when it asks
  (`pluralkit PluralKit.GetMessage`), every `Settings<RT>` call (`settings {Kind}.Read`, `.Write`, `.History`, with
  `grimoire.settings.cache` = `hit`, `miss` or `stale` on a read, and the write's outcome and attempts; a lost write
  race is a `conflict` event, a fail-safe read a `fail-safe` event) and each worker item (`worker.item`). Features get
  these for free; a feature adds
  only counters of its own events, with bounded tags.
- **Names.** `Counter` and `GrimoireMetrics` (`Functional/Telemetry`) are the meter registry: a new counter is a
  `Counter` case and an instrument there. A tag name belongs to the code that writes it: the runtime's in
  `TelemetryNames`, a feature's in its `<Feature>Telemetry.cs`.
- **Retries** are `retry` events on the call's one span, one per retry, and `grimoire.call.retries`.
- **Outcome and status** (`SpanResult`, pure): `grimoire.outcome` is the `CommandOutcome` name (or a value's own
  label, such as the `ProxyLookup` case). Only `Unavailable` and defects set status error; a refusal is not a fault.
- **Tags** (`TelemetryTags`, pure) come from typed fields only: the SQLSTATE, table and constraint of a
  `DatabaseException`; the status and code of a `DiscordCallException`; the problem and status of a
  `PluralKitCallException`; the permission of a `BotRefusal`. **Never** a message, SQL text built by us, a parameter
  value, message content, a name or a user id (defect 9). Guild ids go on spans, never on metrics.
- **Command options** (spec 1.6b): a command's root span carries its arguments as
  `grimoire.command.option.{name}[.{suffix}]`, by type (`CommandOptions.TagsOf`, pure): enums, booleans, numbers,
  lengths of time (`.seconds`), sin, channel, role and message ids; a user only as `given`; a collection as its
  `.count`; a string or an unknown type never. An argument type of our own opts in through `ISpanOption`
  (`DurationText`: its parsed seconds or `invalid`, never the text; `LockLead`, `ChannelArgument`). The runner copies
  them into `Invocation.Options`, which also holds the "finished" line's text.
- **Sampling** (`GrimoireSampler`): a span with no parent is kept only if it's one of our roots (`grimoire.root`).
  So unported EF queries and DSharpPlus's own REST calls don't become one-span traces. Tail sampling at home drops
  successful worker ticks that did nothing.
- **Redaction**: Discord puts the interaction token in the URL path; `RedactingProcessor` replaces it with
  `{token}` on every `HttpClient` span before export.
- **The error id** is the root's trace id (32 hex characters), in the generic reply, the log line and the alert.
  Outside any span it's 10 random hex characters, as before.
- **Metrics** (meter `Grimoire`, seconds): `grimoire.command.duration` (recorded by `CommandEvents` for every
  command, ported or not, from Discord's timestamp), `grimoire.interaction.duration` (by route, from Discord's
  timestamp), `grimoire.event.duration`, `grimoire.worker.tick.duration`,
  `grimoire.call.duration` (by dependency, operation and outcome), and counters for retries, worker items, guild log
  posts and skips, guild issues and their posts (`grimoire.guild_issues.posts`), alerts and urgent posts
  (`grimoire.alerts.posts`), gateway gaps (`grimoire.gateway.gaps`, by `grimoire.gateway.reconnection`), PluralKit's
  full queue, settings reads served by fail-safe (`grimoire.settings.stale`, by document and `error.type`) and
  moderation actions (`grimoire.moderation.actions`, by
  `grimoire.moderation.action` and `grimoire.moderation.dm`, spec 3.2, which also tags the command's root span with the
  DM's outcome); gauges for the guild log queue, the PluralKit
  queue and the gateway's silence (seconds since its last frame, once that's a minute). Built in: `System.Runtime`,
  `Npgsql` (pool named `grimoire`), `System.Net.Http`,
  FusionCache.
- **Logs** carry the trace and span ids of the span current when they're written (Serilog reads
  `Activity.Current`), on the console and over OTLP. A ported command's "finished" and "Slow command" lines (with the
  `SlowCommand` alert, which quotes the trace id) are its boundary's last step inside the root span (spec 1.6b);
  `CommandEvents` writes them only for unported commands, or a run whose boundary itself failed, and records
  `grimoire.command.duration` for every command. Unported commands and events, DSharpPlus's own logs and startup
  have no span, so their lines have no trace id.
- **Export** is on only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. The exporters send from background threads with
  bounded queues and drop the newest data when full; they never block the bot. `ExportHealth` logs the SDK's
  export problems at most once a minute.

**Tests.** `FakeTelemetry` (in `TestEnv`) records spans, their parents, events, late tags and counters in its own
lists, not the `Journal`. `LiveTelemetryIOTests` run the live capability against a real `ActivityListener` and
`MeterListener` on a source named for the test. `TelemetryWiringTests` (integration) export the real host's spans and
metrics to in-memory exporters and pick their spans by trace id, since other hosts share the `Grimoire` source.

## 9. Tests

| Project                     | Holds                                                                                                                                                                 | May touch                        |
|-----------------------------|-----------------------------------------------------------------------------------------------------------------------------------------------------------------------|----------------------------------|
| `Grimoire.UnitTests`        | Smart constructors, pure decisions, embed builders, and whole `Eff` pipelines run against the fake runtime (`Functional/Fakes`): outages, refusals, defects, ordering | Nothing outside the process      |
| `Grimoire.IntegrationTests` | SQL against Postgres, migrations, DSharpPlus wiring, event dispatch, PluralKit/HTTP, and one end-to-end smoke test per command and handler (C7)                       | Docker, the fake Discord harness |

The fake runtime is the production `GrimoireRuntime` and `CommandRuntime` built from recording fakes (`TestEnv`),
`FakeTelemetry` among them. `FakeSettings` holds guild settings as records, with versions and who/when, so a feature
test seeds settings with `Has(guild, document)` instead of SQL rows; `LiveSettingsIOTests` cover what the cache does.
Each fake can be told to fail with a given error, and a shared `Journal` records the order of calls across them.
Stryker runs against the unit tests only.

Integration tests seed and check rows as production writes and reads them: with the feature's own statements first,
then settings through `ISettingsIO` (`GrimoireTestBot`'s settings helpers in harness tests), and only for what no
statement does, the test area's rows file (`Moderation/ModerationRows`, `Logging/LoggingRows`, …), whose `Sql` values
run through the fixture's `DatabaseTestEnv`. No integration test uses EF, except the migration tests.
