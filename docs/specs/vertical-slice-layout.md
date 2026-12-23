# Vertical-slice layout and reading order

A review of every `.cs` file in `Grimoire`, `Grimoire.Settings`, `Grimoire.Domain` and `Grimoire.Data` found places
where code sits in the wrong slice or reads out of order. This spec groups them by problem. Every fix is a move,
a split or a reorder: no behavior, SQL, metric name, span name or reply text changes. Usages were checked with grep
at `257669e4`. The owner's answers to the questions are under Decisions at the end; where they differ from
the body, Decisions wins.

## The two rules

**Placement.** One file per action (a command, an event handler or a worker, with its core). A feature's output is one
file per kind (`<Feature>Embeds.cs`, `<Feature>Sql.cs`, `<Feature>Telemetry.cs`). A helper lives as close to its users
as it can: in the one file that uses it (marked `file`), else the feature folder, else the module's top level, else
`Features/Shared`. A type `Functional/` needs lives in `Functional/`.

**Order: the call tree, flattened depth-first in pre-order (node, then its children left to right).** The entry point
is the root. Each member's children are the members it calls, in the order it calls them. A member that is reached
again later stays where it was first reached. For an action file the root is the trigger, so the file reads trigger,
input, request with `Validate`, action `Run<RT>`, then the action's helpers.

Example, `Moderation/Mute/MuteProcessor.cs` (`MuteProcessing<RT>`):

```
Process
├─ Configured
├─ AfterApply
│  ├─ Log
│  ├─ Failed
│  └─ ReportRefusal
│     └─ Report
└─ AfterLift
   ├─ Expire
   ├─ AfterRevoke
   │  ├─ Expired
   │  │  ├─ Log          (already placed)
   │  │  └─ GuildName
   │  └─ ReapplyNewer
   ├─ NothingLifted      (calls Report, Log: already placed)
   └─ LiftFailed         (calls Failed, Expire: already placed)
```

Flattened: `Process, Configured, AfterApply, Log, Failed, ReportRefusal, Report, AfterLift, Expire, AfterRevoke,
Expired, GuildName, ReapplyNewer, NothingLifted, LiftFailed`.

Today the file reads `Process, Configured, AfterApply, ReportRefusal, AfterRevoke, AfterLift, Expired,
NothingLifted, LiftFailed, ReapplyNewer, Expire, Failed, Report, Log, GuildName`: the small helpers sit at the bottom,
and `AfterRevoke` sits above the `AfterLift` that calls it.

Types follow the same rule: a record or union goes just before the first member that uses it. A file with several
public entry points (a capability, an SQL module) takes them in the order callers use them, each followed by its own
subtree.

**Q1.** Small helpers that many branches call (`Log`, `Report`, `Failed` above) land high up, under the first branch
that calls them. Is that what you want, or should a helper called from two or more branches go to the bottom of the
file instead?

**Q2.** Should this rule, with the example, replace the "read top to bottom" line in `docs/architecture.md` 4.1?

---

## 1. Command shells sit apart from their actions

**Problem.** Ten command groups put every subcommand's `[Command]` method in one `*Commands.cs` file, so the action
files they call open on a bare input record and never show their trigger:

- `CustomCommands/CustomCommandSettings.cs`: Learn, History, Forget, Stats, Leaderboard
- `Leveling/Rewards/RewardCommands.cs`, `Leveling/Settings/LevelSettingsCommands.cs`, `Leveling/Ignores/IgnoreCommands.cs`
- `Moderation/ModSettings/ModSettingsCommands.cs`, `Moderation/Mute/MuteAdminCommands.cs` (View, Set)
- `Logging/Settings/LogSettingsCommands.cs` (`SetReactionWindow`, `ViewLogSettings`)
- `Moderation/SpamFilter/SpamFilterChannels.cs` (View)
- `Shared/GeneralSettings/GeneralSettingsCommands.cs`, `Shared/Modules/ModuleCommands.cs`

Other groups already do it the template way: `Mute/CreateMuteRole.cs`, `Logging/Settings/MessageLogChannels.cs` and
`Shared/Diagnostics/*` each open with their own `partial` slice of the group class.

**Suggestion.** Make every group class `partial`. The group file keeps only the class attributes and the constructor.
Each `[Command]` method moves to the top of its action file.

```csharp
// Mute/MuteAdminCommands.cs: only the group
[RequireGuild]
[RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
[RequirePermissions([DiscordPermission.ManageRoles], [])]
[ModuleGate(Module.Moderation)]
[Command("Mutes")]
[Description("Manages the mute role settings.")]
public sealed partial class MuteAdminCommands(CommandRunner runner);

// Mute/ViewMutes.cs: the trigger, then the rest of the file as today
public partial class MuteAdminCommands
{
    [UsedImplicitly]
    [Command("View")]
    [Description("View the current configured mute role and any active mutes.")]
    [PrivateReply]
    public Task ViewMutesAsync(CommandContext ctx)
        => runner.Run(ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            ViewMutes<CommandRuntime>.Run);
}

public sealed record MuteListing(…);
…
```

A partial class can't span namespaces, which matters where actions sit in subfolders (`CustomCommands/Learn`,
`Leveling/Rewards`). Two ways round it:

- (a) The subfolder file holds two block-scoped namespaces: the group's namespace for the shell slice, then the
  feature's for the rest. Folder and namespace still match for the action code.
- (b) The subfolders share the group's namespace (folders stay, namespaces flatten). One file-scoped namespace per
  file, but it no longer matches the folder.

Smaller pieces this also fixes: `Leveling/Settings/SetLevelLog.cs` holds only `LevelLogs` while its two shells live
in the group file; `LevelSettingsOptions` and `ModuleChoice` open their group files although only one subcommand uses
each; `ModerationLogs` and `GeneralLogs` are one-property classes for a single shell (they become `file` classes there).

**Q3.** Shells in action files, (a) or (b)? Or keep one group file per command group and write that down as the rule?
I'd go with (a).

---

## 2. Code several modules use lives inside one feature

**Problem.** These sit in one feature's folder (or in an action file), but another feature or module uses them, so
`Features/Shared` ends up depending on a feature, or one sibling slice imports another.

| Code | Lives in | Also used by |
|---|---|---|
| `LockPermissions` (`SetFor`, `Locked`, `BotLacks`, `RemedyFor`, `NameOf`), `LockTarget` | `Moderation/Lock/LockTarget.cs` | Moderation/Diagnostics (3 files), Shared/GuildIssues, Shared/Diagnostics/Remedies |
| `Overwrites` (`Everyone`, `BotAllows`) | `Moderation/Lock/LockActions.cs` | Diagnostics, Shared/GuildIssues, Shared/Diagnostics |
| `BotOverwrite` | `Moderation/Lock/LockTarget.cs` | Diagnostics, Shared/Diagnostics; nothing in Lock |
| `ThreadLockRules.Exempt`, `LockSql.ChannelInForce`, `ThreadLocks<RT>.Enforces` | Lock (the first in the action file `ThreadLockEvents.cs`) | `CustomCommands/Use/RunSlashCommand.cs` |
| `MuteRoleState` | `Moderation/Diagnostics/DiagnosticsFindings.cs` | `MuteRoleLookup`, Mute, ModSettings, Shared/Diagnostics |
| `BotNeeds.CanWrite`/`CanWriteAll`/`Trim`/`Changed`, `ModerationDiagnostics.BotIn` | `Moderation/Diagnostics` | Shared/Diagnostics/FixPlan; `IssueChecks` has a private copy of `BotIn` |
| `ModerationDiagnosticsTelemetry`, `ModerationDiagnosticsEmbeds.Purpose`/`Named` | `Moderation/Diagnostics` | only Shared/Diagnostics (they word all of Fix, not moderation) |
| `Remedies`, `TextStyle`; `EffectivePermissions` | `Shared/Diagnostics` | Moderation/Lock; Shared/GuildLog, Shared/GuildIssues, Moderation/Diagnostics |
| `ChannelRuleIds`, `SettingsEditorTelemetry<RT>` | `Shared/ChannelRules` | Shared/ListEditor, Leveling/Ignores |
| `EditorLauncher`; `BotRank` | `Functional/Boundary` | 6 feature files; Mute, SpamFilter, Shared (no Functional code uses either) |
| `SyncGroups` and three `GuildLayout` members | `Functional/Discord/Snapshots.cs` | only diagnostics (Moderation and Shared) |
| `SinEmbeds.AddCounts` | `Moderation/Sins` | Shared/UserInfo |
| `XpMember` | `Leveling/Gain/XpCooldowns.cs` | `Leveling/XpSql.cs`, `Leveling/Compaction` |
| `EditDraft<RT>.Cancel`/`TokenOf`/`Close` | `CustomCommands/Learn/EditDraft.cs` | `CustomCommands/History/PickVersion.cs` |
| `Versions<RT>` | `CustomCommands/History/HistoryCommand.cs` (an action file) | `History/PickVersion.cs` |
| `MuteProcessing<RT>.Configured`/`AfterApply` | `Mute/MuteProcessor.cs` (the worker's file) | `Mute/MuteEvents.cs` (rejoin) |
| `AutoPardonText`; `ModuleEmbeds` | `ViewModSettings.cs`; `SetModule.cs` (action files) | `SetAutoPardon.cs`; `ViewModules.cs` |
| `SettingsHistoryView.Duration` | `Shared/Commands` | Logging/Settings (2 files) |

The Diagnostics and UserInfo rows (`MuteRoleState`, `BotNeeds`, `BotIn`, `BotOverwrite`, the Fix telemetry and
wording, `SyncGroups`, `AddCounts`) are better solved by section 12, which changes how those two features are split
between Shared and the modules. The moves below are only for what section 12 doesn't cover.

**Suggestion.** Move each one up to the closest home all its users share. Most land in a few new places:

```
Features/Shared/
  ChannelLocks/        LockPermissions.cs (the shared members), Overwrites.cs, LocksInForce.cs
  Editors/             EditorIds.cs, EditorTelemetry.cs, EditorLauncher.cs
  Diagnostics/         BotWrites.cs (from BotNeeds), SyncGroups.cs, BotOverwrite, Fix telemetry and wording
  EffectivePermissions.cs   (+ OfBot, replacing both BotIn copies)
  Remedies.cs, BotRank.cs
Features/Moderation/
  MuteRoleLookup.cs    (+ MuteRoleState)
  ModerationEmbeds.cs  (+ AddCounts)
  Mute/MuteActions.cs  (+ Configured, AfterApply)
  ModSettings/ModSettingsEmbeds.cs  (AutoPardonText and the two renders)
Features/Leveling/XpMember.cs
Features/CustomCommands/CommandDrafts.cs (+ Cancel, TokenOf, Close), History/Versions.cs
Features/Shared/Modules/ModuleEmbeds.cs
Grimoire/Utilities/DurationText.cs
```

The lock-only members (`Capture`, `Restored`, `IsLocked`, `ModeratorCan`, `CapturedOverwrite`, `TargetInput`…) stay
in Lock.

For custom commands, one entry replaces the three Lock internals they reach into:

```csharp
// Features/Shared/ChannelLocks/LocksInForce.cs
public closed record LockHere { sealed record None; sealed record Channel; sealed record Thread(bool Exempt); }

public static class LocksInForce<RT> where RT : …
{
    public static Eff<RT, LockHere> At(GuildId guild, ChannelId channel, DiscordPermissions member, DateTimeOffset now) => …
}
```

**Q4.** Should the "lock in force here" check go in `Features/Shared/ChannelLocks` with the other shared lock pieces,
or at the Moderation top level? Or only move `ThreadLockRules` out of the action file and accept the reads?

**Q5.** `EffectivePermissions` is pure math over `GuildLayout`, which Functional defines, but nothing in Functional
uses it. Should it go in `Features/Shared` (I'd go with this) or `Functional/Discord`?

---

## 3. Code with one user sits in a shared place

**Problem.** These are in `Shared`, a module's top level or a general folder, but only one feature or layer uses them.

| Code | Only user | Move to |
|---|---|---|
| `/Mutes Create` text in `Shared/Diagnostics/FixEmbeds.cs` (`CreateTitle`, `MuteRoleName`, `Creating`, `Created`, …) | `Mute/CreateMuteRole.cs` | `Mute/MuteEmbeds.cs` |
| `Shared/Attachments/` | Logging (`LogDelete`, `LogProfileChange`) | `Logging/Attachments.cs` and `Logging/AttachmentEmbeds.cs` |
| `Shared/PluralKit/` types (`PluralKitOptions`, `PluralKitMessage`, `ProxyLookup`) | Functional's PluralKit capability | `Functional/PluralKit/` |
| `Shared/PluralKit/DeletedMessageLookup.cs` | `LogDelete.cs` | `Logging/MessageLogging/` |
| `Shared/CommandHandler.cs` (outcome line, `IClientErrorHandler`) | the host | `Functional/Boundary/CommandEvents.cs`, `ClientErrors.cs` |
| `Shared/Purge/` | nothing else; a moderator command | `Moderation/Purge/` |
| `LevelingEmbeds` settings, ignores and reward-list members | one Leveling feature each | that feature's folder; `LevelingEmbeds` keeps `LevelUp`, `Earned`, `RewardDm` |
| `Enums/Duration.cs` (+ a global alias for the language-ext clash) | ModSettings | `SetAutoPardon.cs` as `PardonUnit`; the alias goes |
| `Enums/ChannelOption.cs` | `Shared/Commands/ChannelPick.cs` | there; `Grimoire/Enums` goes |
| `Structs/PermissionValues.cs` | `Lock/LockTarget.cs` | there |
| `Extensions/PagedReplyExtensions.cs` (a third paginator) | `DiagnosticsEmbeds.cs` | folded into `TextPages` |
| `Extensions/ChannelExtensions`, `RoleExtensions`, `UserExtensions` (static `Mention`, not extensions) | everywhere, beside `Shared/MentionText` (34 files) | one `MentionText` with role and optional-id overloads |
| `GrimoireColor.FromCustomCommandEmbedColor` | CustomCommands | `CustomCommandEmbeds.cs` |
| `BuildChannelTree`, `GetRecentAuditLogAsync` (Extensions) | `HandleMessage.cs`; `LiveDiscordIO.cs` | `file`/private helpers there |
| `Utilities/DiscordStartService.cs` (host startup) | `GrimoireServiceRegistration.cs` | the project root |
| `Invites<RT>` (own file `JoinInvite.cs`) | `RecordJoin.cs` | `file` class in `RecordJoin.cs` |
| `MuteWork`, `LockWork` (shared helper files) | one processor each | that processor's file, above its core |
| `ExistingRoles<RT>` (in the session store) | drafting (`LearnCommand`, `PickVersion`) | `CommandDraft.cs` |
| `LogChannelLookup` (repeats `LogChannels<RT>`'s switch) | `GuildLog.cs` | goes; `IsLogged` uses the one switch |
| `RewardRefusals` (in `IssueChecks.cs`) | mostly Leveling | its own file, `Shared/GuildIssues/RewardRefusals.cs` |

**Suggestion.** Move each as listed. Example, the mute text:

```csharp
// before: Shared/Diagnostics/FixEmbeds.cs
public static string CreateTitle => "Create Mute Role";
public static string Creating(…) => …;

// after: Moderation/Mute/MuteEmbeds.cs, beside the other /Mutes replies
public static string CreateTitle => "Create Mute Role";
public static string Creating(…) => …;      // still builds its body with FixEmbeds.Text
```

**Q6.** Move `/Purge` to `Moderation/Purge` without adding a module gate (it stays ungated, like `/ModSettings View`)?

---

## 4. Several actions or concerns in one file

**Problem.** These files hold two actions, or an action plus a separate helper, so whatever comes second is out of
reach of the "one file per action, entry first" reading.

| File | Holds | Split into |
|---|---|---|
| `Moderation/Ban/BanEvents.cs` | `BanAdded`, `BanRemoved` | `BanAdded.cs`, `BanRemoved.cs` |
| `Moderation/Mute/MuteEvents.cs` | `MuteRejoined`, `MuteRestore` | `MuteRejoined.cs`, `MuteRestore.cs` |
| `Moderation/StrandedItems.cs` | a worker and a rejoin handler | `StrandedItems.cs`, `StrandedItemsRejoin.cs` |
| `Logging/MessageLogging/DeleteAttribution.cs` | ~130 lines of claim store above the entry point | `DeleteClaims.cs`, `DeleteAttribution.cs` |
| `Shared/GuildIssues/ReportIssue.cs` | the action, a throttle with its own capability, `IssueTelemetry` | `ReportIssue.cs`, `IssueThrottle.cs`, `GuildIssueTelemetry.cs` |
| `Shared/ListEditor/ListEditor.cs` | open, apply and routes (routes last) | `OpenListEditor.cs`, `ApplyListChange.cs`, `ListEditorRoutes.cs`, like ChannelRules |
| `Shared/SettingsCleanup/SettingReferences.cs` + `CleanupSteps.cs` | the pure `Cleanup` in one, `Cleanup<RT>` and `ConfiguredSettings<RT>` in the other | `Cleanup.cs`, `ConfiguredSettings.cs`, `SettingReferences.cs` |
| `Shared/Commands/SettingsCommands.cs` | a whole feature (`/Settings History`) in a helper folder; its `SettingsHistory` clashes with `Grimoire.Settings` | `Shared/SettingsHistory/ShowSettingsHistory.cs` |
| `Shared/GuildStatus.cs` | an event action loose at the Shared top level | `Shared/GuildStatus/ShowGuildStatus.cs` |
| `Logging/UserLogging/ProfileDiff.cs` | the user log's model types, then the diff | `MemberProfiles.cs`, `ProfileDiff.cs` |
| `Leveling/Awards/ReclaimXp.cs` | 64 lines of converters before the shell | `ReclaimArguments.cs`, like `LeaderboardArguments.cs` |
| `Shared/Alerts/WarningBatch.cs` | mostly `LiveAlertIO` | `LiveAlertIO.cs`, `WarningBatch.cs` |
| `Functional`: `LivePluralKitIO.cs`, `LiveTelemetryIO.cs`, `TelemetryServiceRegistration.cs`, `SpanResult.cs`, `Invocation.cs`, `EventBoundary.cs`; `Grimoire.Data/Dapper/DapperTypeHandlers.cs` | a second public type each (`PluralKitServiceRegistration`, `GrimoireMetrics`, `TelemetryGauges`, `TelemetryTags`, `PrivateReplyAttribute`, `EventRunner`, `DatabaseColumns`) | one file per type |

**Suggestion.** Split as listed, so each file has one root. Example, `DeleteAttribution.cs`:

```
before                                   after
DeleteAttribution.cs                     DeleteAttribution.cs
  Deleter                                  Deleter
  ClaimRule                                DeleteAttribution<RT>   (Claim → AbsorbUnsaved → ClaimBulk → …)
  DeleteClaimState                       DeleteClaims.cs
  DeleteClaims                             DeleteClaims<RT>/IDeleteClaimIO/LiveDeleteClaimIO (order per Q8)
  IDeleteClaimIO                           DeleteClaims, DeleteClaimState, ClaimRule
  LiveDeleteClaimIO
  DeleteAttribution<RT>   ← entry point, line 151
```

**Q7.** `docs/architecture.md` names `StrandedItems.cs` as one file. OK to split it like the ban and mute events?

---

## 5. A worker split from its core

**Problem.** `Lock/LockProcessor.cs` keeps the worker and its core in one file, worker first. Three workers keep the
core, which nothing else calls, in another file: `Leveling/Compaction` (`XpCompaction.cs` + `CompactXp.cs`),
`CustomCommands/Compaction` (`UsageCompaction.cs` + `CompactUsage.cs`), and `Logging/Retention` (`LogRetention.cs` +
`PurgeSavedMessages.cs` + `TrimUserHistory.cs`).

**Suggestion.** One file, worker on top, as `LockProcessor.cs`:

```
Leveling/Compaction/XpCompaction.cs
  XpCompaction        (EffectBackgroundService)
  CompactXp<RT>       (Batch, then its helpers in pre-order)
```

**Q8 is with section 6.**

---

## 6. Capability files read bottom-up

**Problem.** About ten capability files are laid out interface, live implementation, state, then the `X<RT>` entry
point features call, last. Two telemetry files put the pure tag builder above the `X<RT>` that calls it. Under the
pre-order rule, the entry point is the root. Files: `CommandDrafts.cs`, `CommandCatalog.cs`, `KnownProfiles.cs`,
`InviteTracker.cs`, `XpCooldowns.cs`, `SpamTracker.cs`, `BanHandoff.cs`, `ThreadLockIndex.cs`, `BotDeletions.cs`,
`GatewayHealth.cs`, plus the new `IssueThrottle.cs` and `DeleteClaims.cs`; `ChannelRuleTelemetry.cs`,
`DiagnosticsTelemetry.cs`.

**Suggestion.** Example, `Shared/Gateway/GatewayHealth.cs`, which today is exactly reversed:

```
before                    after
Reconnection              GatewayHealth<RT>.Assess      ← what callers use
GatewayGap                IGatewayHealthIO
GatewayVerdict            LiveGatewayHealthIO
GatewayState              GatewayState (.Assess)
IGatewayHealthIO          GatewayVerdict
LiveGatewayHealthIO       GatewayGap
GatewayHealth<RT>         Reconnection
```

**Q8.** Apply the pre-order rule to capability files too (entry point first), or keep today's layout as a written
exception? And for workers, one file per worker and core (section 5)?

---

## 7. Replies built in action files

**Problem.** 4.1 puts a feature's output in `<Feature>Embeds.cs`, but 16 action files build their reply in a `Render`
beside the action (`AwardXp`, `ReclaimXp`, `AddReward`, `RemoveReward`, `ShowLevel`, `ShowLeaderboard`, `ViewMutes`,
`ViewModSettings`, `SetAutoPardon`, `ViewGeneralSettings`, `ViewSpamFilterOverrides`, …). `ViewRewards` splits one reply
across its action file and `LevelingEmbeds`. Two telemetry calls are also inline in action files (`RemoveReaction`'s
`QuickRemovals`, `UsernameBackfill`'s tag).

**Suggestions.**

- (a) A reply one action uses stays at the bottom of that action file (the last node of its tree); an embeds file holds
  only what two or more actions share. Only split replies, and replies in a feature that already has an embeds file
  (`ViewMutes`, ModSettings), move.
- (b) Every reply goes in `<Feature>Embeds.cs`. Uniform, but several new small files.

Either way the two inline telemetry calls move to their feature's telemetry file.

**Q9.** (a) or (b)? I'd go with (a): it is what most of the code already does, and it's the placement rule applied to
output.

---

## 8. Out of order inside a file

**Problem.** These files break the pre-order rule beyond the capability files above. The exact order is worked out
from the call tree when each file is changed, as in the `MuteProcessor` example.

- **Moderation:**
  - `Diagnostics/ModerationDiagnostics.cs`: the entry point `ModerationDiagnostics<RT>` is last; `Locked` is the
    last member though `LockLeaks` calls it early; a telemetry `Tags` builder sits mid-analysis.
  - `Diagnostics/ModerationDiagnosticsEmbeds.cs`: Summary's helpers come before `ServerSection`, and `Excluded` (the
    first callee) after `Changes`.
  - `Mute/MuteProcessor.cs` and `Lock/LockProcessor.cs`: small helpers at the bottom, and `AfterRevoke`/`AfterRestore`
    above their caller.
  - `Lock/UnlockChannel.cs`: `Unlock` before `Find`.
  - `Lock/LockChannel.cs`: `Order` after `LockTheThread`.
  - `Lock/ThreadLockEvents.cs`: the reaction trigger after the message steps.
  - `Lock/LockTarget.cs`: `TargetInput`, the first type met, near the bottom.
  - `Ban/BanEvents.cs`: `Attribute`, the first helper called, defined last.
  - `Mute/MuteActions.cs`: `Activate` after `Lift`.
  - `Mute/SetMuteRole.cs`: `MuteRoleCheck` above the request.
  - `DurationSuggestions.cs`: the provider below the pure suggestions.
  - `Sins/SinLog.cs`: enums above the shell, view types above the action.
  - `SpamFilter/CatchSpam.cs`: `NotMutedBecause` before `SpamOutcome`.
  - `ModSettings/SetAutoPardon.cs`: `AutoPardonChange` before the request.
  - `Warn/WarnEmbeds.cs`, `Ban/BanEmbeds.cs`: the reply before the DM, which is built first.
- **Logging:**
  - `MessageLogging/MessageLogEmbeds.cs`: `QuickRemoval` in the middle of `Deleted`'s chain; `Lead`, `DeletedBy` and
    `FitLine` far from first use; `BulkDump` helpers out of order; `ProxyAuthor` belongs beside `StoredMessage` in
    `MessageLogSql.cs`.
  - `LogDelete.cs`: `CachedAuthor` before `DeletedMessage`, `Unsaved` above `Decide`.
  - `MessageLogSql.cs`, `MessageLogTelemetry.cs`: row records and `TagOf`s out of use order.
  - `UserLogSql.cs` (`RecordMany` after the backfill statements), `TrackInvites.cs` (`Synced` after `Deleted`),
    `ProfileDiff.cs` (public `SameAvatar` mid-file).
- **Leveling:**
  - `GrantRewards.cs`: three types before the entry point.
  - `LevelingTelemetry.cs`, `LevelingEmbeds.cs`: members not in use order.
  - `Rewards/AddReward.cs`: `AddReply` after its user.
- **CustomCommands:**
  - `CommandDraft.cs`: validators before factories; `SameAccess` 95 lines below `Changed`.
  - `Use/RunSlashCommand.cs`: privacy after `Validate`, though the runner reads privacy first.
  - `Use/RunTextCommand.cs`: `Unanswered` before `Allowed`.
  - `History/PickVersion.cs`: `Picking`, the first call of every route, at the bottom.
  - `Learn/LearnCommand.cs`, `Learn/EditDraft.cs`, `EditorView.cs`, `History/VersionPicker.cs`: helpers not in call
    order; `EditorIds` at the bottom of the view.
  - `CustomCommandSql.cs`: `SaveBasis` after the class.
- **Shared:**
  - `CommandHandler.cs`: the `CommandExecuted` handler, run for every command, is at line ~168 among private helpers;
    `BuildCommandLogAsync` isn't async.
  - `Diagnostics/GuildDiagnostics.cs`, `SettingsDiagnostics.cs`, `ApplyFix.cs`: records bunched above the action.
  - `DiagnosticsEmbeds.cs`: `View` among the report helpers.
  - `GuildIssues/ReportIssue.cs`, `GuildIssueEmbeds.cs`.
  - `SettingsCleanup/CleanupSteps.cs`: the entry `Many` after its helpers.
  - `Messages/HandleMessage.cs`: input parts split around `MessageContext`.
  - `UserInfo/ShowUserInfo.cs`, `Purge/PurgeMessages.cs`, `Alerts/PostUrgentAlerts.cs`, the three `ChannelRules`
    route, apply and tree files, `Commands/LogChannelSetting.cs`.
  - `Alerts/AlertSql.cs` holds domain types (`AlertState`, `WarningOccurrence`).
- **Functional:**
  - `CommandBoundary.cs`, `InteractionBoundary.cs`: helpers above or mid-chain.
  - `EffectBackgroundService.cs`: `ExecuteAsync` after helpers.
  - `WorkerState.cs`, `Reply.cs`, `Invocation.cs`, `DiscordErrors.cs`, `PluralKitErrors.cs`, `Sampling.cs`: parts
    before the primary type.
  - `LiveSettingsIO.cs`: read helpers after write helpers.
  - `LiveDiscordIO.cs`: the helpers most methods use at the very end.
  - `Effects.cs`: `GuildLogs<RT>.Post` overloads split.
- **Layers:**
  - `Domain/SinStanding.cs` (`AutoPardonWindow` first; `SinCounts` unrelated), `XpEntry.cs` (opens with `Level`,
    `XpTotal`), `Reaction.cs`, `CustomCommand.cs`, `MessageState.cs`.
  - `Settings/LevelCurve.cs`, `Documents/DocumentWrite.cs`, `Documents/SettingsVersion.cs`: the primary type is last.
  - `Data/DapperTypeHandlers.cs`.

**Suggestion.** Reorder each file by its call tree. Example, `Leveling/GrantRewards.cs`:

```
before                       after
RewardStep                   GrantRewards<RT>     (Give → Each → …)
RewardPlan                   RewardPlan           (first used: RewardPlan.Due in Give)
RewardGiven                  RewardStep           (made by RewardPlan.Of)
GrantRewards<RT>             RewardGiven          (made in Give(step))
```

---

## 9. The runtime layer and features depend on each other

**Problem.**

- `Functional/Telemetry/Operations.cs` holds about 60 tag names and a `Counter` case for every feature metric, and
  `GrimoireMetrics` holds an instrument field for each. Adding a feature metric edits three Functional files instead of
  the feature's telemetry file.
- Functional's `IAlertIO`, `IGuildLogIO`, `IGuildIssueIO` and `Reply` carry `Alert`, `GuildLogMessage` and `GuildIssue`,
  which live in `Features/Shared`; `BotRefusals<RT>` calls `GuildIssueCatalog`. The `Live*IO` classes are split
  between the two trees too.

**Suggestions.**

- Telemetry: (a) move each feature's tag-name constants to its `<Feature>Telemetry.cs` and keep `Counter` and
  `GrimoireMetrics` as the meter registry, written down in the docs; or (b) also let each feature declare its own
  instruments, with `GrimoireMetrics` creating them by name (a bigger change, better as its own spec). The string
  values don't change either way, so dashboards keep working.
- Payloads: move `Alert` (and its enums), `GuildLogMessage` and `GuildIssue` beside their interfaces in
  `Functional/Capabilities`, and pass `BotRefusals` the issue builder. Keep each `Live*IO` beside the feature logic it
  wraps, and say so in 4.1.

**Q10.** Telemetry names, (a), (b), or leave `Operations.cs` as the registry?

**Q11.** Move the payload types into Functional, or write down that a feature may own a type the runtime carries?

---

## 10. Types in the layers used by one feature

**Problem.** These layer types have one user and no Dapper handler or Migrations use: `MessageState`,
`MessageHistoryRow`, `MessageHistoryKind` (MessageLogging); `LearnedCommand`, `CommandFormat`, `CommandAccess`
(CustomCommands); `AvatarKey`, `ReactionState` (Logging); `LevelSettings`, `LevelSettingChange` (Leveling);
`ItemFailures`, `OutboxSchedule` (Moderation); `InviteLimit`, `InviteExpiry` (Functional); `OptionExtensions.OrNull`
(DSharpPlus interop, used by Functional and moderation).

**Suggestion.** The domain pass (257669e4) put domain types in `Grimoire.Domain` on purpose, and CLAUDE.md names
`MessageState.Of` and `ReactionState.Of` as domain rules, so I'd leave the domain types where they are. I'd move only
the two that aren't domain: `OrNull` to `Grimoire/Extensions`, and `InviteLimit`/`InviteExpiry` to
`Functional/Discord` beside the snapshots. Smaller fixes in the same files: Domain file names left over from removed
entities (`UsernameHistory.cs`, `ServerDisplayNameHistory.cs`, `MessageHistory.cs`, `Attachment.cs`); `Level`/`XpTotal`
into `Level.cs`; `SinCounts` into its own file; the two `GuildLogType` switches into one block.

**Q12.** Leave the domain types in the layers, or move single-feature ones into their feature?

---

## 11. Dead code and stale text

No callers, so delete:
- `Shared/SharedDtos/DurationType.cs`, the folder, and its global using
- `Extensions/MessageCreatedEventArgsExtensions.cs`
- `CommandContextExtension.RequiredMember`
- `DiscordChannelExtensions.GetMessageAsync(MessageId)`
- `WarnEmbeds.Notified`

Other fixes:
- `ModerationTags` becomes `file`.
- `GlobalSuppressions.cs` has five entries for `~N:Grimoire.Migrations`, which is no longer in this project, and
  `IDE0053` twice.
- `docs/architecture.md` 4.1 cites `IgnoreLeadConverter` in `Ignores/IgnoreArguments.cs`; neither exists.
- `SpamMessage`'s summary calls it a shell.
- `Logging/Settings` `LogEntry` clashes with `Functional.Capabilities.LogEntry`; rename it to `LogListing`.
- `RecentIssues.cs` holds `RecordedIssues<RT>`; rename the file.
- `Shared/Channels/GuildLog/` is the only folder in `Channels/`; flatten it to `Shared/GuildLog/`.

---

## 12. Features that span modules: Shared defines the contract, each module fills in its part

**Problem.** `/Diagnostics` and `/UserInfo` look across every module. The ideal split is that the shared feature owns
what is the same for every module (the command, reading the guild, the shape of a finding and a fix, the plan, the
report, the reply), and each module owns its rules and hands back results in the shape Shared defined. Today Shared
does both, and names Moderation directly:

- **Diagnostics.**
  - `GuildState.Moderation` and the `ModerationFix` record read Moderation's settings.
  - `FixChanges.Of` calls `ModerationChanges.Of`; `ApplyFix` calls `ModerationDiagnostics.Analyze`/`Check` and
    `ModerationDiagnosticsTelemetry`.
  - `GuildDiagnostics.Diagnosed` and `FixDiagnostics` special-case `Module.Moderation`.
  - The shared `FixPurpose` enum has two moderation cases (`MuteRoleDeny`, `BotOverwrite`), and `FixEmbeds` and
    `FixPlan` switch on them. `FixPlan` also calls `ModerationDiagnostics.IsMuteChecked` and `BotIn`.
  - Shared's embeds call `ModerationDiagnosticsEmbeds.Purpose`, `Named` and `Section`.
  - Meanwhile Moderation/Diagnostics uses `FixPlan`, `DiagnosticsEmbeds`, `FixChanges` and `Remedies`. The two folders
    depend on each other, and adding a check for another module means editing Shared in five places.
- **UserInfo.**
  - `ShowUserInfo` reads every module's data itself: the user log tables, the XP ledger with the leveling documents,
    and the sins with `SinStanding`.
  - `UserInfoSql` holds the other modules' queries, and `UserInfoEmbeds` calls `SinEmbeds.AddCounts`.
  - A module's piece of the user info can only be changed by editing Shared.

**Suggestion.** Shared defines a small contract: a *part* is a value a module provides. Shared runs the parts whose
module is on, and composes what they give back. Each module's part lives in that module, next to the rules it uses.

Diagnostics, roughly:

```csharp
// Features/Shared/Diagnostics/DiagnosticsPart.cs: the contract
/// <summary>One module's checks: what it found and the overwrite changes that fix them.</summary>
public sealed record ModuleCheck(Seq<Finding> Findings, Seq<ChannelChange> Changes);

/// <summary>A problem a module found, in the report's terms.</summary>
public sealed record Finding(string Kind, bool FixedByFix, string Summary, string Details);

/// <summary>Why Fix changes an overwrite, worded by the module that asked for it.</summary>
public sealed record FixReason(Module Module, string Code, string Wording);

public sealed record DiagnosticsPart<RT>(Module Module, Func<GuildState, Eff<RT, ModuleCheck>> Check);

// Features/Shared/Diagnostics/DiagnosticsParts.cs: the one place Shared names the modules, in report order
public static class DiagnosticsParts<RT> where RT : …
{
    public static Seq<DiagnosticsPart<RT>> All =>
        [ModerationDiagnostics<RT>.Part, LoggingDiagnostics<RT>.Part, LevelingDiagnostics<RT>.Part, …];
}

// Features/Moderation/Diagnostics/ModerationDiagnostics.cs: Moderation's rules, in Shared's shape
public static class ModerationDiagnostics<RT> where RT : …
{
    public static DiagnosticsPart<RT> Part { get; } = new(Module.Moderation, Check);

    private static Eff<RT, ModuleCheck> Check(GuildState state) =>
        from config in Settings<RT>.Read<ModerationConfig>(state.Guild)
        let muteRole = MuteRoleState.Of(Optional(config.MuteRole), state.Layout)
        select new ModuleCheck(Findings(state, muteRole), ModerationChanges.Of(state.Layout, muteRole));
    …
}
```

The flow becomes:

1. `GuildDiagnostics` reads the guild.
2. It runs `DiagnosticsParts<RT>.All` for the modules that are on.
3. It builds one `FixPlan` from every part's `Changes`, plus the shared repairs (log channels, refused permissions).
4. It renders each part's `Findings` as that module's section.

`ApplyFix` runs the same parts again after writing, to report what's left. `FixPurpose` becomes `FixReason`, so
Shared never needs a moderation case. What Moderation keeps in its folder: its findings, `ModerationChanges`,
`MuteRoleState`, the lock and mute permission sets, `BotNeeds.Server`, and its section wording. What Shared keeps:
`FixPlan` (grouping, sync groups, trimming the bits the bot can't write), `ApplyFix`, the generic settings check, the
repairs, `Remedies`, `EffectivePermissions`, the Fix telemetry and the report shell.

UserInfo works the same way, with less to it:

```csharp
// Features/Shared/UserInfo/UserInfoPart.cs
public sealed record InfoField(string Name, string Value, bool Inline = true);

public sealed record UserInfoPart<RT>(Module Module,
    Func<GuildId, UserSnapshot, Option<MemberSnapshot>, DateTimeOffset, Eff<RT, Seq<InfoField>>> Fields);

// Features/Shared/UserInfo/UserInfoParts.cs, in embed order
public static Seq<UserInfoPart<RT>> All => [UserLogInfo<RT>.Part, LevelInfo<RT>.Part, SinInfo<RT>.Part];

// Features/Leveling/MemberLevel/LevelInfo.cs: the level, can gain XP, earned rewards
// Features/Logging/UserLogging/NamesInfo.cs: the usernames and display names
// Features/Moderation/Sins/SinInfo.cs: the active sin counts (AddCounts stays in Sins)
```

`ShowUserInfo` keeps the profile (joined, avatar, colour), runs the parts whose module is on, and adds their fields
in order. The XP, sins and name queries move out of `UserInfoSql` into each module's SQL file.

The dependency left from Shared to the modules is a single list per feature (`DiagnosticsParts`, `UserInfoParts`),
which is also where the order of the sections is set.

**Q13.** Does this match what you have in mind? In particular, should the parts list live in the shared feature (a
static list, simplest, and it sets the report order), or should modules register their parts through DI so Shared
names no module at all?

**Q14.** The settings check (log channels, roles and channels the settings point at) is driven today by one catalog
of every module's settings, `SettingReferences.Of` in `Shared/SettingsCleanup`, which Cleanup and the weekly scan use
too. Should each module also declare its own setting references through a part, or does the catalog stay in Shared
for now? I'd leave it for a follow-up: it touches Cleanup and the scan, not only Diagnostics.

**Q15.** Today only Moderation has its own diagnostics rules; the other modules get the generic settings check. Should
every module get a part from the start (most just return their settings findings), or only modules with rules of
their own, with Shared adding the generic check for the rest?

---

## Doing the work

Status: step 1 (section 11 and the conventions) is committed (8d60aa0a), step 2 (sections 2 and 3, less what section
12 covers) too (16834d82), and step 3 (section 12) as 3dc85ee8 (Diagnostics) and 178b2d02 (UserInfo). Step 4
(sections 1 and 4 to 7) is committed (d307f372). Step 5 (section 8) is committed (68df5e67). Step 6 (the moves deferred from
sections 9 and 10) is written, waiting for review. As built in step 6:

- Decision 10: 130 feature tag names moved from `TelemetryNames` to the feature telemetry file their users share
  (the non-generic `<Feature>Telemetry` class). `TelemetryNames` keeps the 100 or so runtime names and
  `GatewayReconnection` (the Gateway folder has no telemetry file). A tag name that matched an enum's name in the same
  class (`IssuePost`, `SpamOutcome`, `XpOutcome` and ten more) is `…Tag` (`GuildIssueTelemetry.IssuePostTag`). No
  string value changed.
- Decision 11: `Alert` (with `AlertKey`, `AlertType`, `AlertSeverity`, `ExceptionTypeName`, `OccurrenceCount`) and
  `GuildLogMessage` are in `Functional/Capabilities`. `GuildIssue` stays in
  `Shared/GuildIssues` with `IssueCheck` and the catalog, written down in 4.1 as the one exception (owner, 2026-12-23):
  `IssueCheck.SetAgain` holds a settings-cleanup `RemovedSetting`. `BotRefusals` still calls `GuildIssueCatalog`.
- Decision 12: `InviteLimit` and `InviteExpiry` are in `Functional/Discord/Snapshots.cs`; `OrNull` was already in
  `Grimoire/Extensions`.
- `docs/architecture.md` 4.1's `MuteProcessing<RT>` example now shows what the file holds after step 2.

As built in step 5:

- Every file in `Grimoire`, `Grimoire.Domain`, `Grimoire.Settings` and `Grimoire.Data` is ordered by the same walk,
  not only the files listed: top-level types depth first from the types nothing in the file uses, each followed by
  what it uses in order of first use (a member access, `new` or call before a mere type mention); an interface comes
  just before its implementation, and an input record just before its request. Inside each class the members follow
  the same walk from the entry members. Fields, initialized properties, constructors and nested types keep their
  places (static initialization runs in text order), and members with no blank line between them move together. In
  the shell files with two namespaces, only the feature's namespace is reordered.
- Section 8's other items: `BuildCommandLogAsync` is `AppendArguments`; `WarningOccurrence` has its own file in
  `Shared/Alerts`; `ProxyAuthor` is beside `StoredMessage` in `MessageLogSql.cs`.
- Types no one in the file uses but other files do (`StoredReactor` in `MessageLogSql.cs`) stay where they were, as
  roots in their original order.

As built in step 4:

- Each event in `BanEvents.cs` and `MuteEvents.cs` has its own handler class in its own file (`BanAddedHandler`,
  `BanRemovedHandler`, `MuteRejoinedHandler`, `MuteRestoreHandler`), registered one by one; the handlers are listed
  explicitly, so a partial class over two files bought nothing.
- `ListEditor<RT>` is `OpenListEditor<RT>` (`Run`, `View`) and `ApplyListChange<RT>.Run`, with the pure helpers in
  `ApplyListChange`. `IssueTelemetry` is `GuildIssueTelemetry`. `/Settings History`'s action is
  `ShowSettingsHistory`, and `GuildStatus` is `ShowGuildStatus`, since a class can't share its folder's namespace
  name. `DeletedTargets` and `RemovedSetting` went to `Cleanup.cs` with the code that takes and returns them.
- Section 6 also covers the telemetry files whose pure tag builder came first (CustomCommand, Leveling, Spam, Lock,
  Mute, SettingsCleanup, Fix).
- Section 7: the two inline telemetry calls are `MessageLogTelemetry<RT>.QuickRemoval` and
  `UserLogTelemetry<RT>.Backfilled` (the tag builder is `UserLogTelemetry.TagOf(BackfillOutcome)`). Decision 9 is
  followed literally (owner, 2026-12-23): every embeds member one file uses, with the private helpers only it calls,
  is in that file's pure companion class (`WarnUser.Warned`; a worker's is named after its core,
  `MuteProcessing.ExpiredLog`). The Kick, Warn, Spam, Purge, Publish, Leveling, GuildIssue and UserInfo embeds files
  are gone. For the companion's name, the Sins shells are `ForgetSinCommand`, `PardonSinCommand`, `SinLogCommand`
  and `UpdateSinReasonCommand`, and the moved `ModerationDiagnosticsEmbeds.Module` is
  `ModerationDiagnostics.ModuleSection` (a `Module` method hid the enum). The test files keep their names.
- Section 1: shells that call a shared action (`LogChannelSetting`, `OpenChannelRules`) stay in the group file, as
  `/ModSettings PublicBanLog` and `/GeneralSettings ModLogChannel` do with their one-property log classes as `file`
  classes. The two LevelSettings log shells and their helper are in `SetLevelLog.cs`.

As built in step 3:

- The diagnostics contract is `DiagnosticsPart(Module, Func<GuildState, Option<ModuleRules>>)`, not the sketch's
  generic `ModuleCheck`/`Finding`. `ModuleRules` holds the module's `Changes` and `Scan` over any layout, and Fix's
  `Done` lines and `NothingToChange` wording; a `ModuleScan` takes channel batches and ends in `PartFindings`
  (problem counts, Check's `Section`, Fix's `Still`). The batching and progress moved to Shared
  (`DiagnosticsScan<RT>`), so the part isn't generic and the list is `DiagnosticsParts.All`.
- `/Mutes Create` calls `ModerationDiagnostics.Rules(Some(role), ignores)` directly; `ModerationFix`,
  `GuildState.Moderation` and `FixExtras.ModerationOn` are gone.
- `FixReason` is a record with a code (telemetry), an order, a heading, the audit-log reason and what it keeps
  working; Shared's are `FixReasons.LogChannel`/`RefusedPermission`, Moderation's `ModerationFixReasons`.
- Moved to Shared: `BotWrites` (out of `BotNeeds`), `SyncGroups` and the `LayoutSync` extensions (out of
  `GuildLayout`), Fix's telemetry (`FixTelemetry`), `DiagnosticsEmbeds.Named`. Moved to Moderation: `MuteRoleState`
  (to `MuteRoleLookup.cs`), `Preventive`/`PreventiveChannels`, the mute and lock "done" lines.
- `/UserInfo` parts are `NamesInfo<RT>` (`Logging/UserLogging`), `LevelInfo<RT>` (`Leveling/MemberLevel`) and
  `SinInfo<RT>` (`Moderation/Sins`); Shared checks each part's module before asking it. `UserInfoSql` is gone: the
  name queries are `UserLogSql.Usernames`/`DisplayNames` (statements renamed `UserLog.*`), and the XP total was the
  same statement as `XpSql.Total`, which it now uses. `SinEmbeds.Plural` is public for the sin fields.

As built in step 2:

- `LocksInForce<RT>` is in `Moderation/Lock`, not `Shared/ChannelLocks`: it reads `LockSql` and `ThreadLocks<RT>`, so
  in Shared it would make Shared depend on Lock. Only the pure rules moved: `LockTarget`, `LockPermissions` (`SetFor`,
  `Locked`, `BotLacks`, `TextSet`, `VoiceSet`) and `Overwrites` in `Shared/ChannelLocks`; `PermissionNames.Of` in
  Shared. The lock-only members are `LockRules` in `Lock/LockRules.cs`, with `CapturedOverwrite`.
- `Invites<RT>` is a public class in `RecordJoin.cs`, not `file`: a unit test calls `Used`.
- `EditDraft`'s shared members are `SessionAnswers<RT>` in `CommandDrafts.cs`, with `Redraw` too (the picker's Edit).
- `MuteProcessing`'s shared members are `MuteOutcomes<RT>` in `MuteActions.cs`, with the `Log`, `Failed` and `Report`
  they call.
- The shared editor id grammar is `SettingsEditorIds` (`CustomCommands` has its own `EditorIds`); `ChannelRuleIds`
  keeps the rule editor's three actions.
- `/Mutes Create`'s reply builds on a new `FixEmbeds.After(title, intro, outcome)`.
- `LogChannelLookup` is gone; `LogChannels<RT>` and `GuildLog.IsLogged` share the document switch through
  `LogChannelDocument.Read` and an `ILogChannelReader<R>`.
- `PagedReplyExtensions.Paginate` is `TextPages.Joined`; the mention helpers are `MentionText.Of` (the "Unknown"
  overloads had no null callers).
- `CommandHandler` is `CommandEvents` and `ClientErrors` (+ `ErrorAlerts`) in `Functional/Boundary`.

- One commit per section, after your answers. Section 11 and the rule text in 4.1 go first, then 2 and 3 (moves),
  then 12 (Diagnostics and UserInfo parts, one commit each), then 1 and 4 to 7 (splits), then 8 (reorders, done last
  so the trees are final).
- `git mv` for whole-file moves so history follows. Tests move to the mirrored folder and namespace with their subject.
- After each commit: build, unit tests, integration tests, and a grep for the old namespaces and names in code and
  `docs/`.
- Your uncommitted ChannelRules changes touch `ChannelRuleSet.cs`; the `ChannelRuleIds` move waits until they're in.
- Docs to update as things move: `docs/architecture.md` 4.1 (the rule, Q3/Q8/Q9 answers, `StrandedItems`,
  `IgnoreLeadConverter`), 7 and 8 (PluralKit, telemetry), `docs/code-notes.md` (`/Purge`, PluralKit, the ignore-list
  partial-class note), and `CLAUDE.md` (`EditorLauncher`, `BotRank`, `MentionText`, `Invites<RT>` locations).

Out of scope, noted for the backlog if wanted: `MessageLogSql.ForEdit` and `ForDelete` are one statement under two
names; `ReportWarnings` also prunes guild issues; `PublishSin.Target` repeats `SinLookup.Find`; `CommandNameChoices`
repeats `CommandViewer.Of`.

## Decisions

1. Helpers called from several branches stay under the first branch that calls them.
2. The pre-order rule, with the example, replaces the "read top to bottom" line in `docs/architecture.md` 4.1.
3. Shells go at the top of their action files as `partial` slices. A subfolder file uses two block-scoped namespaces
   (option a).
4. `LocksInForce<RT>.At(guild, channel, member, now)` goes in `Features/Shared/ChannelLocks`, with `ThreadLockRules`
   moved out of the action file beside it. Custom commands use it instead of Lock's internals.
5. `EffectivePermissions` goes in `Features/Shared`.
6. `/Purge` moves to `Moderation/Purge` with no gate change.
7. `StrandedItems.cs` is split, and the line in architecture.md is updated.
8. Capability files put the entry point first. A worker and its core share one file, with the worker on top.
9. A reply one action uses stays at the bottom of its action file. An embeds file holds only shared output (option a).
10. Feature tag names move to each `<Feature>Telemetry.cs`. `Counter` and `GrimoireMetrics` stay as the meter
    registry, which is written down (option a).
11. `Alert`, `GuildLogMessage` and `GuildIssue` move beside their interfaces in `Functional/Capabilities`, and
    `BotRefusals` takes the issue builder. The `Live*IO` classes stay beside the feature logic they wrap, which 4.1
    now says.
12. Domain types stay in the layers. Only `OrNull` moves (to `Grimoire/Extensions`), and `InviteLimit`/`InviteExpiry`
    (to `Functional/Discord`).
13. The parts design stands. Each shared feature has a static parts list (`DiagnosticsParts<RT>.All`,
    `UserInfoParts<RT>.All`), which also sets the order of the sections. No DI.
14. The settings-reference catalog (`SettingReferences.Of`) stays in Shared for now. Whether modules declare their
    own references is a follow-up, since Cleanup and the weekly scan use the catalog too.
15. Only modules with rules of their own get a diagnostics part (Moderation today). Shared runs the generic settings
    check for every module that's on and adds its findings to that module's section.
