# 02 - Moderation Actions

Scope: `/Ban`, `/Unban`, `/Kick`, `/Warn`, `/Mute`, `/Unmute`, `/Lock`, `/Unlock`; `/Mutes` (Create, Set, View,
Refresh); the ban added/removed events; the mute rejoin handler and startup check (`MuteEvents`); `MuteProcessor` and `LockProcessor`
expiry; `ThreadLockEvents`.

Source: `Grimoire/Features/Moderation/{Ban,Kick,Warn,Mute,Lock}/`,
`Grimoire/Utilities/GenericBackgroundService.cs`, `Grimoire.Settings/Services/SettingsModule.Moderation.Mutes.cs`.
Sins admin (`/SinLog`, `/Pardon`, ...) is area 03; the `/Diagnostics` commands are area 04.

Do the standard preflight from `00-environment.md` first. Also:

- `/GeneralSettings ModLogChannel` set to `#modlog` (most cases assert a mod-log entry).
- Accounts: `owner`, `admin`, `mod`, `user1`, `user2`, `higher`. Give `user1` a spare "Perm" role you can edit to
  get exact-permission cases.
- Bot role sits above `admin`, `mod` and the Muted role (see role hierarchy in `00`). The bot needs Ban, Kick,
  ManageRoles, ManageChannels, ManageMessages and View Audit Log for the happy paths; remove one at a time for the
  bot-lacks-permission cases and restore it afterwards.
- "Sins" = `Sins` and `SinReasonHistory` in `GrimoireDbContext`. "Mutes", "ChannelLocks" and "ThreadLocks" are in
  `GrimoireSettingsDbContext` (one row per mute or lock, spec 2.2: its `State` moves from `Active` to `Expired`, or to
  `Removed` when a moderator ends it or a newer mute or lock replaces it; nothing is deleted). Table names assume EF defaults; adjust to your schema.
- Have a disposable account (`user2`) you can ban, kick and re-invite repeatedly. Keep an invite link handy.

## Behaviour summary (what the code does)

| Command | User gate | Bot gate | Records | Reply | Mod log |
|---------|-----------|----------|---------|-------|---------|
| `/Ban user [reason] [delete_messages] [delete_days]` | **ManageMessages** | BanMembers | Sin (Ban) + reason | public embed | via `BanAddedEvent` |
| `/Unban user` | **ManageMessages** | BanMembers | nothing | public embed | via `BanRemovedEvent` |
| `/Kick member [reason]` | KickMembers | KickMembers | Sin (Kick) + reason | public embed | yes (same embed) |
| `/Warn user reason` | ManageMessages (`RequirePermissions`) | none | Sin (Warn) + reason | public embed, then DM | yes |
| `/Mute user duration [reason]` (duration: `5m`, `2h`, `7d`, `5 minutes`) | ManageMessages | ManageRoles | Sin (Mute) + `Mutes` row | DM, then the public embed | yes |
| `/Unmute user` | ManageMessages | ManageRoles | mute row moves to `Removed` | public embed, then DM | yes |
| `/Lock duration [channel] [reason]` (text: `!lock [#channel] 2h [reason]`) | ManageMessages (`RequirePermissions`) | ManageChannels, ManageRoles | `ChannelLocks` / `ThreadLocks` row | public embed | yes (same embed) |
| `/Unlock [channel] [reason]` | ManageMessages | ManageChannels, ManageRoles | the row moves to `Removed` | public embed | yes (same embed) |
| `/Mutes Create` | ManageGuild | ManageRoles | mute role setting | one private reply with progress and `diagnostics-fix.md` (runs `/Diagnostics Fix`) | yes |
| `/Mutes Set role` | ManageGuild | ManageRoles | mute role setting | public text | yes |
| `/Mutes View` | ManageGuild | ManageRoles | none | ephemeral embed | no |

All of these are `RequireGuild` and gated on Moderation. `/Mute` and `/Lock` take one `duration` option (`10m`, `2h`,
`7d`), checked by validation from 1 to 36,500 of a unit. Ban, Kick, Warn and Mute all `DeferResponseAsync` first, so a check
failure shows as the yellow embed rather than an interaction error.

Background tasks: `MuteProcessor` and `LockProcessor` tick every 5 s (plus a random start-up delay of up
to 5 s). Both keep their retries on the row (specs 3.4 and 3.5); for `MuteProcessor`: an expiry is retried at about 1, 5 and 15 minutes and then given up,
a mute that couldn't be applied at 1, 5 and 15 minutes and then hourly until its end. Use 1-minute durations and allow
about 10 s after expiry before asserting.

---

## A. `/Ban`

### A1. Happy path and options

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| MOD-01 | `user2` in guild, has DMs open | `admin` runs `/Ban user:user2 reason:"spam"` **[auto]** `BanTests.Ban_BansRecordsTheSinRepliesAndLogsOnce` | `user2` receives the DM "You have been banned from **Test-A** for spam" (author "Banned") **before** the ban. Public red embed "Banned" with User, Sin Id, Moderator, Reason "spam" and Notified "By DM" (spec 3.3) | One `Sins` row (type Ban, actor admin) written by the ban event; the mod log gets the same embed once |
| MOD-02 | Re-invite and unban `user2` first (MOD-33) | `/Ban user:user2` with no reason, or a blank one (Q30) | The embed has **no** Reason field (spec 3.3, OQ-3); the DM has no "for ..." text | `Sins` row, **no** `SinReasonHistory` row. Mod log: no Reason field either |
| MOD-03 | — | **Retired (spec 3.3, owner 2026-11-20):** `/Ban` no longer has `delete_messages` or `delete_days`. A ban deletes none of the user's messages, which was the default | — |
| MOD-04 | — | Retired with MOD-03 | — |
| MOD-05 | — | Retired with MOD-03 | — |
| MOD-06 | — | Retired with MOD-03 | — |
| MOD-07 | none | Look at `/Ban`'s options in the client **[auto]** `BanTests.Ban_IsRegisteredWithOnlyTheUserAndTheReason` | Only `user` and `reason` | none |
| MOD-08 | none | `/Ban ... reason:` with 1001 characters | Discord client rejects (max 1000) | none |
| MOD-09 | Ban a user who is **not** in the guild (pick from the user picker, e.g. a user who left) | `/Ban user:<non-member>` | Banned, no DM attempted, embed shown | Sin row; mod-log entry |
| MOD-10 | User already banned | `/Ban` the same user again **[auto]** `BanTests.Ban_OfSomeoneAlreadyBanned_RecordsOneSin_AndLogsOnce` | Discord treats it as success and sends no event, so after about 5 s the reply's Sin Id says "Not recorded yet: it will appear in the mod log." (UX 3) | No second Sin row; no second mod-log entry |
| MOD-11 | `user2` has DMs closed / has blocked the bot | `/Ban user:user2` **[auto]** `BanUserTests` (unit) | Banned; the reply and the mod log say "Notified: No: their DMs are closed". No separate red line (spec 3.2, OQ-2) | Sin row |
| MOD-198 | none | `admin` types `!ban @user2 spamming links` **[auto]** `BanTests.Ban_AsText_RepliesPublicly_WithTheWholeReason` | Public "Banned" reply (C11) with Reason "spamming links" (KI-117; before spec 3.3 nobody was banned: "Failed to parse delete_messages.") | Sin row with the whole reason |

### A2. Permission and target checks

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| MOD-12 | none | `user1` (no permissions) runs `/Ban user:user2` | Error "You do not have the required permissions to use this command." | No Sin; not banned |
| MOD-13 | Give `user1` **only** BanMembers | `user1` runs `/Ban user:user2` | Denied: the user gate is ManageMessages, not BanMembers (legacy compatibility, intentional) | none |
| MOD-14 | Give `user1` **only** ManageMessages (no BanMembers) | `user1` runs `/Ban user:user2` | Allowed (legacy ManageMessages gate, intentional) | Sin row |
| MOD-15 | `mod` has Ban + ManageMessages | `mod` runs `/Ban user:user2` | Allowed | Sin actor = mod |
| MOD-16 | `owner` and `admin` | Each runs `/Ban` on `user2` (re-invite between) | Both allowed via bypass | Sin row each |
| MOD-17 | none | `admin` runs `/Ban user:admin` (self) | Red, private "You can't ban yourself." before anything happens (Q32) | No Sin |
| MOD-18 | none | `admin` bans `higher` (above the bot) **[auto]** `BanTests.Ban_OfSomeoneAboveTheBot_IsRefusedPrivately_WithNoSin` | Red, private "I do not have permissions to ban that user." (`Forbidden`, spec 3.3 OQ-4) | No Sin; not banned |
| MOD-19 | none | `admin` bans `owner` | Same message, red and private | No Sin |
| MOD-20 | none | `admin` bans the bot itself | Same message, red and private | No Sin |
| MOD-21 | `mod` sits **below** `admin`, bot above both | `mod` runs `/Ban user:admin` | Red, private "You can't ban someone ranked at or above you." (KI-01). The mute role doesn't count towards the target's rank | No Sin |
| MOD-22 | Remove BanMembers from the bot role | `admin` runs `/Ban user:user2` | Check fails with the bot-permission message; nobody banned | No Sin |
| MOD-23 | Bot has BanMembers but bot role is **below** `user2`'s top role | Move `user2` above the bot, run `/Ban user:user2` | "I do not have permissions..." (same as MOD-18) | No Sin |
| MOD-24 | Moderation disabled | `admin` runs `/Ban` | Red, private "This module is disabled in this server." (spec 3.1) | No Sin |
| MOD-25 | none | Ban `user2` in Test-A; run `/UserInfo` / check Test-B | `user2` is **not** banned in Test-B (guild isolation) | Sin row has Test-A guild id only |
| MOD-26 | Bot has BanMembers, Discord returns an error (hard to force) | Run `/Ban` | Generic error embed with an error id (the trace id); for a 403, the missing-permission message and a guild issue | **No** Sin row: the event never comes, and the command's claim is cancelled (MOD-11). The DM has already gone |

### A3. `BanAddedEvent` (bans not made through the bot)

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| MOD-27 | Bot has View Audit Log | Ban `user2` from the **Discord client** (member context menu, reason "manual") **[auto]** `BanTests.ClientBan_IsRecordedFromTheAuditLog` | `#modlog` "Banned" embed with Moderator = the acting moderator and Reason "manual", no Notified field | New Sin row with that moderator and reason |
| MOD-28 | Bot has View Audit Log | Ban from the client with no reason | No Reason field | Sin row, no reason history |
| MOD-29 | Remove View Audit Log from the bot | Ban from the client **[auto]** `BanTests.ClientBan_WithoutViewAuditLog_ReportsAnIssue_AndRecordsItAsSystem` | `#modlog` gets the `CannotReadAuditLog` guild issue, then a "Banned" embed with no Moderator field and the ban's own reason | Sin row, actor System |
| MOD-30 | Bot ban, unban, then a client re-ban of the same user | Do it quickly **[auto]** `BanTests.ClientBan_SoonAfterTheLastBan_GetsItsOwnSin` | Two "Banned" embeds; the second names the client's moderator | Two Sin rows |
| MOD-31 | Moderation disabled | Ban from the client | No mod-log entry | No Sin |
| MOD-32 | Bot ban of a user with a very recent Sin from `/Ban` | `/Ban` (MOD-01) | Only **one** mod-log embed, not two | One Sin row |

---

## B. `/Unban` and `BanRemovedEvent`

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| MOD-33 | `user2` banned via `/Ban` | `mod` runs `/Unban user:user2` **[auto]** `BanTests.Unban_LiftsTheBan_AndLogsTheBansSin` | Green embed "Unbanned" with User and Moderator. `user2` removed from the ban list | No new Sin. `#modlog` "Unbanned" embed with the ban's Sin Id, "Banned by" admin and "Unbanned by" mod |
| MOD-34 | `user2` banned from the client only (Sin created by MOD-27) | Unban from the client | `#modlog` "Unbanned" embed with the Sin id from MOD-27 | none |
| MOD-35 | `user2` banned before the bot existed (delete their Sin rows first) | Unban | No mod-log embed (no ban sin to attach) | none |
| MOD-36 | `user2` **not** banned | `/Unban user:user2` **[auto]** `BanTests.Unban_OfSomeoneNotBanned_SaysSoPrivately` | Yellow, **private** "user2 was not unbanned because user is not banned." (public before spec 3.3) | none; nothing is credited to the moderator later (MOD-11) |
| MOD-37 | none | `user1` (no perms) runs `/Unban` | Permission error | none |
| MOD-38 | `user1` has only ManageMessages | `/Unban user:user2` | Allowed (legacy ManageMessages gate, as MOD-14) | none |
| MOD-39 | Bot lacks BanMembers | `/Unban` | Bot-permission check message | none |
| MOD-40 | Moderation disabled | `/Unban` | Red, private "This module is disabled in this server." | none |
| MOD-41 | Moderation disabled | Unban from the client | No mod-log entry | none |
| MOD-42 | `user2` banned, unbanned, banned again (two Ban sins) | Unban | Embed uses the **newest** Ban sin id | none |

---

## C. `/Kick`

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| MOD-43 | `user2` in guild | `admin` runs `/Kick member:user2 reason:"rude"` **[auto]** `KickTests.Kick_KicksRecordsTheSinRepliesAndLogs` | `user2` gets the DM "You have been kicked from **Test-A** for rude" first, then is removed (audit log reason "rude"). Yellow embed "Kick" with User, Sin Id, Moderator, Reason and Notified "By DM" | Sin row; the same embed in `#modlog` |
| MOD-44 | `user2` re-invited | `/Kick member:user2` without reason | Embed has no Reason field | Sin row, no reason history |
| MOD-45 | none | `/Kick` with 1001-character reason | Client rejects | none |
| MOD-46 | none | `user1` (no perms) runs `/Kick` | Permission error | No Sin; still in guild |
| MOD-47 | `user1` has only ManageMessages | `/Kick member:user2` | Denied (gate is KickMembers) | none |
| MOD-48 | `user1` has only KickMembers | `/Kick member:user2` | Allowed | Sin row |
| MOD-49 | `mod` has KickMembers | `mod` kicks `user2` | Allowed | Sin actor = mod |
| MOD-50 | none | `admin` runs `/Kick member:admin` | Red, private "You can't kick yourself." (Q32) | No Sin |
| MOD-51 | none | `admin` kicks `higher` (above the bot) **[auto]** `KickTests.Kick_OfSomeoneAboveTheBot_IsRefusedPrivately_AndLeavesNoSin` | Red, private "I do not have permissions to kick that user." (KI-02) | No Sin; still in guild |
| MOD-52 | none | `admin` kicks `owner` and the bot | Same as MOD-51 | No Sin |
| MOD-53 | `mod` below `admin` | `mod` kicks `admin` | Red, private "You can't kick someone ranked at or above you." (KI-01) | No Sin |
| MOD-54 | Remove KickMembers from the bot | `/Kick member:user2` | Bot-permission check message | No Sin |
| MOD-55 | Moderation disabled | `/Kick` | Red, private "This module is disabled in this server." | none |
| MOD-199 | none | `admin` types `!kick @user2 spamming links` **[auto]** `KickTests.Kick_AsText_RepliesPublicly_WithTheWholeReason` | Public "Kick" reply (C11) with Reason "spamming links" (KI-117) | Sin row with the whole reason |
| MOD-56 | `user2` kicked | `user2` rejoins via invite | Rejoins normally (no ban) | none |

---

## D. `/Warn`

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| MOD-57 | `user1` has DMs open | `mod` runs `/Warn user:user1 reason:"be nice"` | Yellow embed "Warn" with User, Sin Id, Moderator, Reason and "Notified: By DM". `user1` gets a DM "You have been warned in **{server}** by @mod for be nice" (author "Warning Id n"). The DM is sent **before** the reply (Q3b, spec 3.2) | `Sins` row type Warn + reason. `#modlog` gets the same embed |
| MOD-58 | `user1` has DMs closed | `/Warn user:user1 reason:"x"` | Embed shown with "Notified: No: their DMs are closed"; no DM | `#modlog` gets the warn embed with the same field, and no separate red line (spec 3.2, OQ-2) |
| MOD-59 | User is not in the guild | `/Warn user:<non-member> reason:"x"` | Embed shown with "Notified: No: they aren't in the server", no DM attempted | Sin row; mod-log embed |
| MOD-60 | none | `mod` warns themself | Error "You can't warn yourself." (spec 3.5b, UX 1) | No Sin |
| MOD-61 | none | `/Warn` with a 1001-character reason | Client rejects | none |
| MOD-62 | none | `/Warn` with reason omitted | Client requires it | none |
| MOD-63 | none | `user1` (no perms) runs `/Warn` | Permission error | No Sin |
| MOD-64 | `user1` has ManageMessages only | `/Warn user:user2 reason:"x"` | Allowed | Sin row. **[auto]** `ChannelPermissionTests.Warn_ByAMemberWithOnlyManageMessages_IsAllowed` |
| MOD-65 | `owner` (no role) and `admin` | Each warns `user1` | Allowed (`RequirePermissions` honours owner/Administrator) | Sin row each |
| MOD-66 | none | `mod` warns `admin`, `higher`, and the bot | Allowed: warn has no hierarchy or bot checks. Confirm intent | Sin rows |
| MOD-67 | Moderation disabled | `/Warn` | "This module is disabled in this server.", red (spec 3.1, OQ-6) | No Sin |
| MOD-68 | Use bold, backticks and `@everyone` in the reason | `/Warn ... reason:"@everyone **hi**"` | Embed field renders text; **no** mass ping (embed content does not ping). The DM shows the reason too, in an embed | Reason stored verbatim |
| MOD-197 | none | `mod` sends `!warn @user1 be nice to everyone` | Public reply with the warn embed, reason "be nice to everyone" (C11; `[RemainingText]`, spec 3.2: before it, text kept only "be") | Sin row with the whole reason |

---

## E. `/Mutes` mute-role admin

Run these first: `/Mute` cases depend on a configured role. Start with no mute role configured.

### E1. `/Mutes View`, `Set`, `Create`, `Refresh`

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| MOD-69 | No mute role configured, nobody muted | `admin` runs `/Mutes View` | Ephemeral embed: Mute Role "None", Muted Users "None" | none |
| MOD-70 | none | `mod` (no ManageGuild) runs `/Mutes View` | Permission error | none |
| MOD-71 | none | `owner` and `admin` run `/Mutes View` | Allowed | none |
| MOD-72 | Moderation disabled | `/Mutes View` | "This module is disabled in this server." | none |
| MOD-73 | none | `admin` runs `/Mutes Set role:@Muted` (pre-created role) | Public "Will now use role @Muted for muting users." | Mute-role guild setting saved; `#modlog` "admin updated the mute role to @Muted" |
| MOD-74 | MOD-73 done | `/Mutes View` | Mute Role shows `@Muted` | none |
| MOD-75 | none | `/Mutes Set role:@everyone`; then a bot-managed role; then a role **above** the bot | Accepted with no validation. Record what happens; then reset to `@Muted`. Later `/Mute` will fail (403) for the above-bot role | Setting saved |
| MOD-76 | `mod` | `mod` runs `/Mutes Set` | Permission error | Setting unchanged |
| MOD-77 | Bot lacks ManageRoles | `/Mutes Set role:@Muted` | Bot-permission check message | Setting unchanged |
| MOD-78 | Delete the configured role in Discord | `/Mutes View` | Mute Role "None" (role lookup returns null) even though the setting still holds the old id | none |
| MOD-79 | Test-A with a mix of text, voice, stage, announcement, forum channels, a category, and a thread | `admin` runs `/Mutes Create` **[auto]** `MuteAdminTests.Create_MakesTheRole_SavesIt_DeniesEachChannel_AndReplies` | One private reply titled "Mute role": "Step 1 of 3: creating the mute role…", Fix's steps 2 and 3, then "Created @Muted and saved it as the mute role." with Fix's summary and `diagnostics-fix.md`. New role "Muted" with no permissions. No follow-up | Mute-role setting = new role; `#modlog` "admin created @Muted to use as the mute role.", then Fix's line |
| MOD-80 | after MOD-79 | Inspect channel overwrites for the new role | Text, category, forum and media channels: **deny** Send Messages, Send in Threads, TTS, Add Reactions. Voice and stage: deny Connect, Speak, Send Messages, TTS, Add Reactions (their text chat, KI-56). **Announcement channels and threads are untouched** | none |
| MOD-81 | `#private` hidden from the bot (bot has no View Channel there) | `/Mutes Create` **[auto]** `MuteAdminTests.Create_ListsAChannelTheBotCannotSee_AsAHandFix` | Yellow reply; `#private` isn't written and the file lists it as a fix by hand | Setting still saved |
| MOD-82 | A channel where the Muted role already has an explicit overwrite (e.g. allow Attach Files, deny Send Messages) | `/Diagnostics Fix` **[auto]** `DiagnosticsFixTests.Fix_FixesExistingOverwrites_AndKeepsUnrelatedBits` | The missing deny bits are added; unrelated overwrite bits are preserved | none |
| MOD-83 | Run `/Mutes Create` twice | Second run **[auto]** `MuteAdminTests.Create_WithARoleAlreadyConfigured_KeepsItAndPointsAtFix` | Red "@Muted is already the mute role. Run `/Diagnostics Fix` to update its permissions, or `/Mutes Set` to choose another." No role created (KI-15) | Setting unchanged |
| MOD-84 | No mute role set | `/Diagnostics Fix` **[auto]** `FixDiagnosticsTests.Without_a_mute_role_only_the_bots_overwrite_is_written_and_the_setup_is_left_by_hand` | Only the bot's own overwrites are written; the file says no mute role is set | none |
| MOD-85 | Configured role deleted in Discord | `/Mutes Create` | Creates a new role and saves it, as with none set | Setting = new role |
| MOD-86 | Valid role, new channel added since | `/Diagnostics Fix` | The new channel gets the deny overwrite; the reply says what changed | `#modlog` "admin ran `/Diagnostics Fix`: updated 1 channel…" |
| MOD-87 | A role higher than `@Muted` grants Send Messages in a channel (so the mute would not hold) | `/Diagnostics Fix` **[auto]** `DiagnosticsFixTests.Fix_LeavesARoleAllowInPlace_AndListsItByHand` | The allow is left alone; the file lists it under "Still to do" (details in area 04) | none |
| MOD-88 | Bot lacks ManageRoles / ManageChannels | `/Mutes Create` | Permission check message, no role created (Create requires bot ManageRoles) | Setting unchanged |
| MOD-89 | Test-B | Run `/Mutes View` in Test-B | Shows Test-B's own setting (isolation) | none |

---

## F. `/Mute`

Precondition unless stated: mute role configured (MOD-73 or MOD-79), `user2` in guild with no Muted role.

### F1. Happy path and options

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| MOD-90 | `user2` DMs open | `mod` runs `/Mute user:user2 duration:2m reason:"cooldown"` | DM first (Q3b): "You have been muted in **Server** for 2 Minutes by @mod for cooldown". Then the red "Mute" embed: User, Sin Id and Moderator on one row, Length "2 Minutes" and Notified "By DM" on the next, then Reason. `user2` receives `@Muted` (audit reason "cooldown"); cannot send, react or speak **[auto]** `MuteTests.Mute_GrantsTheRole_RecordsIt_DmsRepliesAndLogs` | `Sins` row type Mute + reason. `Mutes`: recorded `Pending`, then `Active` once the role is on, `MuteRoleId` the configured role, `EndTime` = the command's time + 2 min. `#modlog` the same embed |
| MOD-91 | none | Mute with `duration:1h`, `1d`, `1m`, `90 minutes`, `2 hrs` | Length "1 Hour", "1 Day", "1 Minute", "90 Minutes", "2 Hours" (singular for one, spec 3.4 UX 3) | `Mutes.EndTime` = set time + the duration (Q31) |
| MOD-92 | none | Mute without a reason | No Reason field; no audit reason; the DM has no "for" | Sin row, no reason history |
| MOD-93 | none | `/Mute duration:0m`, `duration:5` (no unit), `duration:5 weeks`, `duration:36501d` | Refused before anything, red: "Give the length as a number and a unit, such as 10m, 2h or 7d." or, for 0 and 36501, "A mute or lock lasts from 1 to 36500 minutes, hours or days." | none |
| MOD-94 | none | `duration:-1m` | Refused: "Give the length as a number and a unit…" (slash has no client-side minimum since the option became text) | none |
| MOD-95 | `user2` DMs closed | `/Mute user:user2 ...` | Mute works; the embed's Notified says "No: their DMs are closed" (no separate red line since spec 3.2) | rows as MOD-90 |
| MOD-96 | `user2` already muted (MOD-90 active) | Mute again with a different duration | Role is already present; second embed shown | In one transaction the first mute row moves to `Removed` (by `mod`, at the new mute's time) and the new one is recorded with the **new** end time, which expiry follows. Two Sin rows |
| MOD-97 | 1001-character reason | Run `/Mute` | Client rejects | none |
| MOD-99 | Moderation enabled, bot restarted during an active mute | Restart the bot, then wait for expiry | Mute expires on schedule after restart (persisted) | The mute row moves to `Expired` |

### F2. Permission and target checks

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| MOD-100 | none | `user1` (no perms) runs `/Mute user:user2 ...` | Permission error | No Sin, no Mutes row, no role |
| MOD-101 | `user1` has ManageMessages only | `/Mute user:user2 ...` | Allowed (gate is ManageMessages) | Sin + Mutes rows |
| MOD-102 | none | `owner`, `admin` | Allowed | rows |
| MOD-103 | No mute role configured | `/Mute user:user2 ...` | Yellow, ephemeral: "The mute role is not configured. Please configure it before using this command." | No Sin, no Mutes row |
| MOD-104 | Moderation disabled | `/Mute` | "This module is disabled in this server." | none |
| MOD-105 | Bot lacks ManageRoles | `/Mute` | Bot-permission check message | none |
| MOD-106 | Configured role id exists in settings but the role was deleted in Discord | `/Mute user:user2 ...` | Yellow, ephemeral: "The configured mute role does not exist. Please configure it again before using this command." | **Nothing recorded** (checked before the record, spec 3.4) |
| MOD-107 | Mute role at or above the bot role | `/Mute user:user2 ...` **[auto]** `MuteTests.Mute_WithTheRoleAboveTheBot_IsRefused_AndRecordsNothing` | Red: "I can't give the mute role: it's at or above my highest role…"; a guild issue | Nothing recorded |
| MOD-108 | none | `mod` mutes `higher` | "You can't mute someone ranked at or above you.", red, ephemeral (MOD-2) | none |
| MOD-109 | none | `mod` mutes `admin` (below bot, above `mod`) | Refused: "You can't mute someone ranked at or above you." | none |
| MOD-110 | none | `mod` mutes themself, then the bot | "You can't mute yourself." before anything (Q32); the bot: "I do not have permissions to mute that user." | none |
| MOD-111 | Test-B has no mute role | Mute in Test-B | "mute role is not configured" (Test-A's role does not leak) | none |
| MOD-200 | none | `mod` types `!mute @user2 5 minutes spamming links`, then `!mute @user2 5m spamming links`, `!mute @user2 2h` **[auto]** `MuteTests.Mute_AsText_ReadsTheLength_AndKeepsTheWholeReason` | Public "Mute" reply (C11), Length "5 Minutes" / "2 Hours", Reason "spamming links" (KI-117). `!mute @user2 5 spamming links` is refused with the length message, and the reason isn't eaten | Sin row with the whole reason |
| MOD-201 | `user2` has left the server | `/Mute user:user2 duration:1h` (paste the id), then `user2` rejoins **[auto]** `MuteTests.Mute_OfAUserWhoLeft_WaitsForThemToRejoin` | Reply Status "Applies if they rejoin before it ends.", Notified "No: they aren't in the server". On rejoin: the role, and `#modlog` "Mute on @user2 is now in force." (TD-4) | `Pending`, then `Active` on rejoin |
| MOD-202 | `user2` muted 1 h | Stop the bot; `user2` leaves and rejoins; start the bot **[auto]** `MuteExpiryTests.TheStartupCheck_GivesTheRoleBack_AfterARestart` | After the guild download: the role is back (audit reason "Mute restored: rejoined while I was offline"), `#modlog` "@user2 rejoined while I was offline; the mute role is back on." | The row stays `Active` |
| MOD-203 | `user2` muted 1 h; a moderator takes the role off by hand (no `/Unmute`) | Restart the bot | The startup check gives the role back and logs it: the mute is in force until `/Unmute` or its end | none |
| MOD-204 | Bot lacks Manage Roles at the moment of the grant (remove it right after `/Mute` passes its checks, or block the PUT) | `/Mute user:user2 ...` **[auto]** `MuteTests.Mute_ThatDiscordRefusesToGive_IsQueued` | Reply Status "Queued: I'm not allowed to change the mute role. I'll keep trying until the mute ends."; guild issue `mute.cannot-mute` on the processor's retries | `Pending` with `Attempts` counting up; applied once the permission is back |
| MOD-205 | none | Type `/mute`, pick `user2`, then type into `duration`: nothing, `5`, `5h` **[auto]** `MuteTests.TheDurationBox_SuggestsLengths` | Empty: 10 Minutes, 30 Minutes, 1 Hour, 6 Hours, 1 Day, 7 Days. `5`: 5 Minutes, 5 Hours, 5 Days. `5h`: 5 Hours. Picking one fills a length the bot accepts; anything else can still be typed | none |

---

## G. `/Unmute`

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| MOD-112 | `user2` muted by MOD-90 | `mod` runs `/Unmute user:user2` **[auto]** `MuteTests.Unmute_RemovesTheRole_RecordsIt_RepliesDmsAndLogs` | DM "You have been unmuted in **Server** by @mod", then the green "Unmute" embed: User, Moderator, Notified. Role removed (audit reason "Unmuted by mod", the username) | The mute row moves to `Removed`, with `RemovedBy` = `mod` and `EndedAt` set. `#modlog` embed |
| MOD-113 | `user2` DMs closed | Unmute | Works; Notified "No: their DMs are closed" | as MOD-112 |
| MOD-114 | `user2` **not** muted, no role | `/Unmute user:user2` | Yellow, ephemeral: "@user2 is not muted." (KI-11) | none |
| MOD-115 | `user2` has the Muted role added by hand, no DB record | `/Unmute user:user2` | Role is removed (fallback to configured role) | none |
| MOD-116 | `user2` muted; then run `/Mutes Set` to point at a different role B; the recorded role is still A | `/Unmute user:user2` | Role **A** (recorded) is removed, not B | Mute row `Removed` |
| MOD-117 | `user2` muted with role A, then A deleted in Discord; configured role B exists | `/Unmute` | Falls back to B; B removal is a no-op; embed shown | Mute row `Removed` |
| MOD-118 | Muted with role A; A deleted; **no** configured role | `/Unmute` | Yellow embed: "The role this member was muted with no longer exists and no mute role is set… Their mute is cleared" | Mute row `Removed`; the embed is logged |
| MOD-119 | Bot role below the mute role | `/Unmute user:user2` **[auto]** `MuteTests.Unmute_ThatDiscordRefuses_KeepsTheMuteRecorded` | Red: "I don't have permission to take the role off that member. I need **Manage Roles**, and my role must be above theirs." | The mute row stays `Active`. Fix the hierarchy and run it again |
| MOD-120 | none | `user1` (no perms) | Permission error | none |
| MOD-121 | Bot lacks ManageRoles | `/Unmute` | Bot-permission check message | none |
| MOD-122 | Moderation disabled | `/Unmute` | "This module is disabled in this server." | none |
| MOD-123 | After an unmute | Wait past the original `EndTime` | Nothing more happens: no "Mute expired" DM or log (the mute row is `Removed` already) | no new rows |

---

## H. Mute expiry (`MuteProcessor`), rejoin (`MuteRejoined`) and the startup check (`MuteRestore`)

Use 1-minute mutes. Console at Debug for `Grimoire.Features.Moderation.Mute`.

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| MOD-124 | `user2` muted 1 min, DMs open | Wait for expiry plus about 10 s **[auto]** `MuteExpiryTests.ExpiredMute_RemovesTheRole_TellsEveryone_AndRecordsIt` | Role removed (audit reason "Mute expired"). DM "Your mute in **Server** has ended." `#modlog` "Mute on @user2 has expired." | The mute row moves to `Expired` |
| MOD-125 | `user2` muted 1 min, DMs closed | Wait | Role removed; DM failure ignored; mod-log line still posted | Mute row `Expired` |
| MOD-126 | Muted 1 min; remove the role by hand before expiry | Wait | No role revoke attempted; DM and mod-log still sent | Mute row `Expired` |
| MOD-127 | Muted 1 min; `user2` **leaves** and is still gone at the end | Wait | Nothing sent, nothing to remove | Mute row `Expired`, `LastFailure` `TargetGone` (OQ-2). Rejoining after this gives nothing |
| MOD-128 | Muted 5 min; `user2` leaves then rejoins **before** expiry | Rejoin **[auto]** `MuteExpiryTests.LeavingAndRejoining_DuringAMute_GivesTheRoleBack` | `user2` receives the mute role again (audit reason "Rejoined while muted"); `#modlog` "@user2 rejoined while muted; the mute role is back on." Leaving never ends a mute early (owner, 2026-11-21) | The row stays `Active` throughout |
| MOD-129 | Same as MOD-128 but rejoin **after** the `EndTime` and after the task ran | Rejoin | No role given | none |
| MOD-130 | Same as MOD-128 but rejoin after `EndTime` **while** the bot is down (stop the bot, wait, rejoin, start the bot) | Rejoin then start | On start: the processor finds the mute past its end, takes the role off if they hold it, records it, sends the DM and log | Mute row `Expired` |
| MOD-131 | `user2` was muted then unmuted (MOD-112) | Leave and rejoin | No role given (the mute row is `Removed`) | none |
| MOD-132 | Muted with role A, A deleted, configured role B is set; `user2` leaves and rejoins before expiry | Rejoin | Role **B** is granted (fallback) | none |
| MOD-133 | Moderation disabled while the member is muted and leaves/rejoins | Rejoin | No role granted | none |
| MOD-134 | Bot role dropped **below** the mute role before expiry | Wait for expiry **[auto]** `MuteExpiryTests.ARefusedRevoke_IsRecordedOnTheRow_AndWaitsItsTurn` | Revoke fails; a `CannotUnmuteMember` guild issue. Retried at about 1, 5 and 15 minutes; then the mute closes and `#modlog` says in red that the role couldn't be taken off and must be removed by hand (TD-4) | `Attempts`, `NextAttemptAt`, `LastFailure` `Refused` on the row; finally `Expired` with `LastFailure` `Refused` |
| MOD-135 | Continue MOD-134 and restore the hierarchy within 15 minutes | Wait for the next try (1, 5 or 15 min) | Role removed, DM and log sent | Mute row `Expired` |
| MOD-136 | Muted 1 min; delete the mute role in Discord; the configured setting still points to it | Wait | `MuteRoleMissing` issue is reported; nothing to remove | Mute row `Expired`, `LastFailure` `RoleGone` |
| MOD-137 | Muted 1 min; delete the mute role and clear the setting | Wait | No issue reported (nothing configured to complain about) | Mute row `Expired` |
| MOD-138 | Muted with role A; set configured role to B via `/Mutes Set` | Wait for expiry | Role A (recorded) is removed | Mute row `Expired` |
| MOD-139 | A mute row for a guild the bot is no longer in | Wait **[auto]** `MuteExpiryTests.ExpiredMute_InAGuildTheBotLeft_IsKept` | Nothing happens: the processor only reads the bot's guilds (MOD-6) | The row stays `Active` |
| MOD-140 | Two users muted with expiries within the same tick | Wait | Each is its own item; a refusal on one (MOD-134) waits for its next try while the other expires | the refused one stays `Active` with its try counted |
| MOD-141 | `/Mutes View` while a mute has expired but the processor has not yet run, or a mute is waiting for a rejoin | View | Both are listed: every mute in force, `Pending` or `Active` | none |
| MOD-142 | Muted user leaves | `/Mutes View` | Leaver is **not** listed even though the mute is active | none |
| MOD-143 | 30+ muted members | `/Mutes View` | The list is paged: every muted member is listed, with Page N of M in the footer and buttons for the invoker | none. **[auto]** `PaginationTests.MutesView_EphemeralList_PagesForTheInvoker`, `Buttons_WorkForTheInvokerOnly` |

---

## I. `/Lock` and `/Unlock`

Use `#locktest` unless stated. Verify the lock by having `user1` try to send a message and add a reaction. Since spec
3.5 the replies are embeds ("Lock": Channel, Moderator, Length, then Reason and, when the lock isn't on yet, Status;
"Unlock": Channel, Moderator, Reason), posted to the mod log too. Refusals are ephemeral. The length is one
`duration` option (`10m`, `2h`, `7d`, `5 minutes`) with suggestions, as for `/Mute`. As text the target comes first:
`!lock [#channel] 2h [reason]` and `!unlock [#channel] [reason]`; a channel is a mention, link or id, never a name.

### I1. Text channel locks

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| MOD-144 | `#locktest` has **no** `@everyone` overwrite | `mod` runs `/Lock duration:2m` in `#locktest` (no channel option) **[auto]** `LockCommandTests.Lock_DeniesTheLockPermissions_RecordsAndLogsIt` | "Lock" embed: Channel #locktest, Length 2 Minutes. `@everyone` overwrite now denies Send Messages, Send in Threads, TTS, Add Reactions. `user1` cannot post or react. Admin/mod still can | `ChannelLocks`: an `Active` row, `EndTime` its `SetAt` + 2 min, previous allowed/denied = 0. The same embed in `#modlog` |
| MOD-145 | Same, with `reason:"raid"` | Lock | Reason field "raid"; the overwrite's audit-log reason "Locked by mod: raid" | `ChannelLocks` row has the reason |
| MOD-146 | none | Lock with `channel:#locktest` while running in `#general` | Locks `#locktest` | row for `#locktest` |
| MOD-147 | `#locktest` has an `@everyone` overwrite **allowing** Send Messages and denying Attach Files | Lock | Send Messages flips to deny; **Attach Files stays denied** | Previous allowed has Send Messages bit recorded |
| MOD-148 | `#locktest` has `@everyone` deny Add Reactions already | Lock then Unlock | After unlock the deny on Add Reactions is still there (restored to previous state, not cleared) | Recorded previous denied contains the bit |
| MOD-149 | Locked (MOD-144) | `/Unlock channel:#locktest reason:all clear` **[auto]** `LockCommandTests.Unlock_RestoresThePreLockState_AndKeepsLaterUnrelatedChanges` | "Unlock" embed with the reason. Overwrite restored exactly to its pre-lock state. `user1` can post again | The lock row moves to `Removed` with the moderator and the reason. The same embed in `#modlog` |
| MOD-150 | `#locktest` not locked | `/Unlock` | "#locktest is not locked.", yellow, ephemeral | none |
| MOD-151 | Locked; run `/Lock` again with a longer duration **[auto]** `LockCommandTests.LockingTwice_KeepsTheOriginalState_ForTheUnlock` | Second lock | Reply with the new Length. Overwrite still locked, no overwrite request sent. **Original previous permissions are preserved** | The first lock row moves to `Removed`; a new row has the **first** row's previous allowed/denied values and the new `EndTime` |
| MOD-152 | Continue MOD-151 | `/Unlock` | Overwrite equals the original pre-lock state | unlock row |
| MOD-153 | Locked | Manually change the `@everyone` overwrite for an unrelated bit (e.g. deny Embed Links), then `/Unlock` | Embed Links deny stays; only lock bits revert | unlock row |
| MOD-154 | none | `/Lock ... channel:` a **category** | Category overwrite denies the text lock set and the voice set (Connect, Speak, Send Messages, Send TTS Messages, Add Reactions); channels that sync with the category, text and voice alike, become locked; channels with their own `@everyone` overwrite do not. Note which | `ChannelLocks` row for the category |
| MOD-155 | none | `/Lock ... channel:` a **forum** channel | Lock recorded; verify whether users can still create posts (lock permissions are SendMessages / SendThreadMessages / TTS / AddReactions, not Create Posts). Record | row |
| MOD-156 | none | `/Lock` with a voice or stage channel **[auto]** `LockCommandTests.Lock_OfAVoiceChannel_DeniesTheVoiceSet` | Locked: `@everyone` is denied Connect, Speak, Send Messages, Send TTS Messages and Add Reactions. `/Unlock` puts those bits back as they were | `ChannelLocks` row |
| MOD-157 | none | `/Lock duration:0m`, `duration:5` (no unit), `duration:36501d` **[auto]** `LockRequestTests.ABadLength_IsRefused` | Refused before anything, red: "Give the length as a number and a unit, such as 10m, 2h or 7d." or "A mute or lock lasts from 1 to 36500 minutes, hours or days." | none |
| MOD-158 | none | `/Lock` on an announcement channel by id as text (`!lock <id> 2h`) | "I can't lock announcement channels.", red | none |

### I2. Thread locks

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| MOD-159 | A public thread in `#general` with `user1` and `mod` in it | `mod` runs `/Lock ... channel:<thread>` (2 min) **[auto]** `LockCommandTests.ThreadLockAndUnlock_ReplyAndRecord` | "Lock" embed. Thread is **not** archived or locked in Discord; the bot enforces it: a message from `user1` is deleted right after posting (audit reason "Thread is locked.") | `ThreadLocks` row, `Active` at once (spec 3.5, OQ-1). Mod-log embed |
| MOD-160 | as MOD-159 | `user1` adds a reaction in the locked thread | Reaction is removed | none |
| MOD-161 | as MOD-159 | `mod` (ManageMessages) and `admin` post and react | Messages and reactions stay | none |
| MOD-162 | as MOD-159 | Bot's own message in the thread (e.g. another command reply, the expiry notice) | Stays: the bot is exempt. Another bot without Manage Messages is not (KI-12) | none |
| MOD-163 | as MOD-159 | `/Unlock channel:<thread>` (or run inside the thread) | "Unlock" embed. `user1` can post again | Thread lock row `Removed`. Mod-log embed |
| MOD-164 | Thread not locked | `/Unlock channel:<thread>` | "<thread> is not locked.", yellow, ephemeral | none |
| MOD-165 | Private thread | Repeat MOD-159..163 | Same behaviour | rows |
| MOD-166 | A thread in a forum channel | Lock and post as `user1` | Same behaviour | row |
| MOD-167 | Thread locked twice | Lock again with a different duration | The first row `Removed`, the second `Active`; the later end applies | two `ThreadLocks` rows |
| MOD-168 | Moderation disabled while a thread is locked | `user1` posts in the thread **[auto]** `ThreadLockTests.WithModerationDisabled_MessagesInALockedThreadStay` | The message stays (KI-12) | none |

### I3. Permission checks

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| MOD-169 | none | `user1` (no perms) runs `/Lock` and `/Unlock` | Permission error each | No rows; overwrite unchanged |
| MOD-170 | `user1` has ManageMessages only | `/Lock ...` | Allowed (gate is ManageMessages) | row |
| MOD-171 | none | `owner` / `admin` | Allowed | row |
| MOD-172 | Bot lacks ManageChannels | `/Lock` and `/Unlock` | Bot-permission check message | No rows |
| MOD-173 | Bot has ManageChannels but **not** ManageRoles | `/Lock` and `/Unlock` on `#locktest` **[auto]** `LockCommandTests.WithoutManageRoles_IsRefused` | Bot-permission check message, for both commands (KI-102) | No rows; overwrite unchanged |
| MOD-174 | Channel where the bot has no access (`#private`) | `/Lock channel:#private` **[auto]** `LockCommandTests.Lock_OfAChannelTheBotCantSee_IsRefusedBeforeAnythingIsRecorded` | "I can't lock or unlock #private: I need **View Channel** there. Fix: give my role **View Channel** in this channel's permissions, or remove the deny that takes it away." (the fix follows the remedy since spec 3.8: "Fix: run `/Diagnostics Fix`." when the bot can see the channel and has Manage Roles there), red, ephemeral; a guild issue | **No** row, no overwrite request |
| MOD-175 | Moderation disabled | `/Lock` and `/Unlock` | "This module is disabled in this server." | none |
| MOD-176 | none | Lock in Test-A, check `#general` in Test-B | Test-B unaffected | Row has Test-A guild id |
| MOD-177 | Bot lacks Manage Messages in a thread's channel | `/Lock channel:<thread>` **[auto]** `LockCommandTests.Lock_OfAThread_WithoutManageMessages_IsRefused` | "I can't lock or unlock <thread>: I need **Manage Messages** there. …", red, ephemeral | No row |

### I4. Lock expiry (`LockProcessor`)

`LockProcessor` ticks every 5 s. A refused restore is retried at about 1, 5 and 15 minutes, then given up; a lock that
couldn't be applied at 1, 5 and 15 minutes, then hourly until its end. The tries are on the row (`Attempts`,
`NextAttemptAt`, `LastFailure`), so a restart keeps them.

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| MOD-178 | `#locktest` locked for 1 minute | Wait about 1 min 10 s **[auto]** `LockExpiryTests.ExpiredChannelLock_IsReverted_Announced_AndClosed` | Overwrite restored to the pre-lock state. Embed "Lock on #locktest has expired." is posted **in `#locktest`** and in `#modlog` | The lock row moves to `Expired` |
| MOD-179 | Thread locked for 1 minute | Wait **[auto]** `LockExpiryTests.ExpiredThreadLock_IsLifted_AndAnnounced` | "Lock on <thread> has expired." posted in the thread and mod log. `user1` can post again (already at the end time, before the tick) | The thread lock row moves to `Expired` |
| MOD-180 | Locked; `mod` runs `/Unlock` before expiry | Wait past `EndTime` | No expiry message | no new rows |
| MOD-181 | Locked twice (MOD-151), first end time passes, second later | Wait through the first `EndTime` | Channel stays locked (the first was `Removed` by the second). Unlocks at the second end | `Expired` after the second `EndTime` |
| MOD-182 | Locked 1 min; delete `#locktest` in Discord | Wait **[auto]** `LockExpiryTests.ExpiredLockOnADeletedChannel_IsClosedQuietly` | Nothing to unlock; no messages sent | Lock row `Expired`, `LastFailure` `TargetGone` |
| MOD-183 | Thread locked 1 min; delete the thread | Wait | Same | Thread lock row `Expired`, `TargetGone` |
| MOD-184 | Locked 1 min; remove the bot's Manage Roles | Wait **[auto]** `LockExpiryTests.ExpiredLock_ThatCannotBeReverted_ReportsAnIssue_AndBacksOffOnTheRow` | Overwrite change refused; `lock.cannot-unlock` guild issue; channel stays locked. After about 15 minutes: the red "Lock ended … Run `/Unlock` on it once I have **Manage Roles** there." log | `Attempts` counting up, then `Expired` with `Refused` |
| MOD-185 | Continue MOD-184, restore the permission before the give-up | Wait for the next try | Overwrite reverted, messages sent | Lock row `Expired` |
| MOD-186 | Locked channel where the `@everyone` overwrite was deleted by hand | Wait for expiry | The captured bits come back on a new overwrite; no exception | `Expired` |
| MOD-187 | Bot stopped during lock and expiry | Start the bot after `EndTime` | Lock lifted on the first ticks | `Expired` |
| MOD-188 | Lock row for a guild the bot left **[auto]** `LockExpiryTests.ExpiredLock_InAGuildTheBotLeft_IsKept` | Wait | Untouched, no Discord calls | row remains |
| MOD-189 | A lock queued (MOD-207) whose end passes before it could be applied | Wait | "Lock on #x ended before it could be applied." in the mod log; nothing in the channel | `Expired` |

### I5. Added in spec 3.5

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| MOD-206 | none | Text in `#locktest`: `!lock 2h raid in progress`, `!lock #general 2h raid`, `!lock 1h general bad behaviour` **[auto]** `LockCommandTests.Lock_AsText_ReadsTheTargetFirst_AndKeepsTheWholeReason` | Public replies. The first locks `#locktest` ("raid in progress"); the second `#general` ("raid"); the third `#locktest`, reason "general bad behaviour" (a name is never a target) | rows |
| MOD-207 | Remove the bot's Manage Roles right after `/Lock` passes its checks, or block the PUT | `/Lock` **[auto]** `LockCommandTests.Lock_ThatDiscordRefusesAnyway_IsQueued` | Status "Queued: I'm not allowed to change this channel's permissions. I'll keep trying until the lock ends."; `lock.cannot-lock` on the processor's retries; applied once the permission is back ("Lock on #x is now in force.") | `Pending` with `Attempts` counting up, then `Active` |
| MOD-208 | MOD-184 gave up (the row is `Expired` with `Refused`), the permission restored | `/Unlock channel:#locktest` **[auto]** `UnlockChannelTests.AGaveUpExpiry_IsRestored_WithoutARowChange` | "Unlock" embed; the overwrite is restored from the row (OQ-7) | no row changes |
| MOD-209 | The bot has no Connect or Speak in the server, and no overwrite of its own in `voice` | `/Lock channel:voice` **[auto]** `LockCommandTests.Lock_OfAVoiceChannel_WithoutConnect_IsRefused_UntilAPersonGrantsIt` | "I can't lock or unlock #voice: I need **Connect** there. …" (OQ-6) | none |
| MOD-210 | Continue MOD-209: give the bot's role Connect in `voice`'s permissions | `/Lock channel:voice` | Refused again, asking for the missing bit in Server Settings > Roles, or **Manage Permissions** in the channel (spec 3.8b section 0: the bot may deny only what it holds in the server) | none |
| MOD-211a | Continue MOD-210: also give the bot's role Manage Permissions in `voice` | `/Lock channel:voice` | The lock works | none |
| MOD-211 | `pk` proxies a message in a locked thread | Post as `pk` **[auto]** `PluralKitAcrossFeaturesTests.InALockedThread_TheProxyIsDeletedToo` | The original and the proxy are both deleted (KI-112) | none |
| MOD-212 | Message Log on with a delete log | `user1` posts in a locked thread **[auto]** `ThreadLockTests.ADeleteByTheLock_IsLoggedWithTheBotAsTheDeleter` | The delete log shows "Deleted By @Grimoire (thread locked)" (Q15) | `MessageDeletedByModeratorEntry` with the bot; no audit-log read |
| MOD-212a | Leveling and Commands on, a custom command `hello`, `user1` with no XP | `user1` posts `!hello` in a locked thread **[auto]** `MessagePipelineTests.ACustomCommandInALockedThread_IsSavedThenDeleted_AndEarnsNothing` | Deleted; no reply (Q15, spec 3.9) | No Earned row; the message row saved before the delete |
| MOD-212b | As MOD-212a, `mod` has Manage Messages in the thread | `mod` posts `!hello` in the locked thread | The message stays and `hello` answers: staff are exempt from the lock, so every step runs | One Earned row for `mod` |
| MOD-213 | none | Text `!lock 2h` run in the channel it locks, with the bot lacking its own overwrite there | Check that the reply posts; record the result (spec 3.5, section 2.1) | row |

### I6. Mutes and locks in a server the bot left (spec 3.8d)

| ID | Precondition | Action | Expected | Expected DB / log |
|----|--------------|--------|----------|-------------------|
| MOD-214 | `/Mute user1 duration:2m`; `/Lock #general 2m` | Kick the bot from the server; wait past both ends and up to 5 minutes **[auto]** `MuteExpiryTests.AMuteInAServerTheBotLeft_ExpiresAtItsEnd` | Nothing is sent anywhere | Both rows `Expired`, `EndedAt` = `EndTime`, `LastFailure` = `BotRemoved`; an Information line per item under `Grimoire.Moderation.Outbox` |
| MOD-215 | Continue MOD-214 | Invite the bot back | One "Setup problem": "While I was away, 1 mute and 1 lock ended, but I couldn't lift them." with `/Unmute` on `user1` and `/Unlock` on `#general` | A `moderation.ended-while-away` guild issue |
| MOD-216 | Continue MOD-215; `user1` still has the mute role | `mod` runs `/Unmute user:user1` **[auto]** `MuteExpiryTests.Unmute_AfterAMuteExpiredWhileTheBotWasAway_TakesTheRoleOff` | The role comes off; an ordinary unmute reply and mod log line | The row stays `Expired` |
| MOD-217 | Continue MOD-215; `#general` still locked | `mod` runs `/Unlock channel:#general` **[auto]** `LockExpiryTests.ALockThatEndedWhileTheBotWasAway_ExpiresWithBotRemoved_AndUnlockRestoresTheSavedOverwrite` | The overwrites from before the lock are back | The row stays `Expired` |
| MOD-218 | Kick the bot, then invite it back before a mute's end | Wait past the end | The mute is lifted as usual (late by at most a tick) | `Expired`, no `BotRemoved` |

---

## J. Cross-checks for this area

| ID | Check | Expected |
|----|-------|----------|
| MOD-190 | Run `/Ban`, `/Kick`, `/Warn`, `/Mute` on the same user | Four Sin rows with distinct ids and the right types; ids appear in the embeds |
| MOD-191 | Cases where bot lacked a permission (MOD-22, 54, 105, 121, 172) | Each shows the bot-permission check message and, when a Discord call fails, a guild issue rather than an unhandled-exception alert. Check `#alerts` |
| MOD-192 | Search `#alerts` after the whole area | Only expected `UnauthorizedException`-derived issues and any real errors from MOD-26, 51, 106..108; nothing from `BanAddedEvent` beyond the audit-log case |
| MOD-193 | Set the mod-log channel to Off, then Ban, Kick, Warn, Mute, Lock | Commands still succeed; nothing posted to a mod log; no exceptions |
| MOD-194 | Point the mod log at a channel the bot cannot write to, run `/Kick` | Kick succeeds; failure is logged/reported by `GuildLog`, not shown as a command failure |
| MOD-195 | Restart the bot with an active mute and an active lock | Both expire correctly afterwards (MOD-99, MOD-187) |
| MOD-196 | Run `/Ban` and `/Mute` from Test-B for a user in both guilds | Only Test-B is affected |

## Code observations

These were written before the 2026-10-31 fixes. `known-issues.md` has the current state of each one, and cases that
describe old behaviour follow it, not this list.

Things noticed while reading the source. Each has cases above to confirm it. Everything except item 1 is tracked in
`known-issues.md`.

1. **Ban, Unban, Mute, Unmute and Lock are gated on ManageMessages**, not the permission named by the action. This is
   intentional, kept for legacy compatibility, so it is not an issue to fix (MOD-13, 14, 38, 101, 170). Kick alone
   uses KickMembers.
2. **No invoker hierarchy check anywhere.** Ban checks only that the *bot* outranks the target. A moderator can
   ban, kick, mute, warn or lock out anyone the bot outranks, including a role above their own (MOD-21, 53, 109).
3. **Kick and Mute have no bot hierarchy pre-check.** Ban has one ("I do not have permissions to ban that user");
   `/Kick` and `/Mute` let Discord return 403, which surfaces as a generic bot-missing-permissions message that
   blames permissions when the real cause is role order (MOD-51, 107, 108).
4. **Ban records the sin before calling Discord**, so a failed ban leaves a phantom Sin (MOD-26). `/Kick` documents
   doing the reverse on purpose. `/Mute` also saves the Sin and the `Mutes` row **before** checking that the role
   exists and before granting it, so a missing role or a 403 leaves a recorded mute with no role (MOD-106..108). The
   member is then reported as muted in `/Mutes View` and the expiry task will later "unmute" them.
5. **`/Mute` without a reason passes `null` as the audit reason** (`GrantRoleAsync(muteRole, reason!)`) and the DM
   reads "...by @mod for " with nothing after it (MOD-92). `/Ban`'s DM handles the empty case; `/Mute`'s does not.
6. **`/Lock` ignores the `Result`** from `ChannelLockAsync` and `ThreadLockAsync`, so it replies "has been locked"
   even if the lock could not be saved. For channels the row is saved **before** the overwrite is applied; if Discord
   refuses, the lock is recorded but not enforced (MOD-173, 174), and the expiry task later reverts something that
   was never changed. Changing overwrites also needs ManageRoles, but the bot gate only requires ManageChannels.
7. **`duration_amount` minimum is 0** for `/Lock` and `/Mute`, allowing a mute or lock that expires immediately
   (MOD-93, 157). The minimum should probably be 1.
8. **`BanAddedEvent`'s 30-second de-dup**: if the audit log cannot be read and an *older* ban exists for the user, the
   embed reuses that old ban's sin, actor and reason (only sins older than 30 s trigger a re-read; when the read fails
   `lastBan` keeps the stale value). A quick ban/unban/ban sequence within 30 s also loses the second ban's sin
   (MOD-29, 30).
9. **`BanRemovedEvent`'s `Mod` field is the original banner**, not the person who unbanned. `/Unban` records nothing,
   so nobody is attributed for the unban (MOD-33).
10. **`/Unban` error text**: a `NotFoundException` (user is not banned, or unknown) is reported as "user could not be
    found" (MOD-36).
11. **`/Unmute` on a member who is not muted still sends "Unmute", DMs the member and logs**, because the record lookup
    falls back to the configured role and `RemoveMute`'s NotFound is ignored (MOD-114).
12. **`LockedTreadEvents` (sic) does not check the Moderation module** and deletes messages from any member without
    ManageMessages in a locked thread, including bot members without that permission (MOD-162, 168). The class name
    is misspelled ("Tread").
13. **`/Mutes Set` accepts any role** (@everyone, managed roles, roles above the bot) with no validation (MOD-75).
14. **`/Mutes View` lists expired-but-unprocessed mutes, hides mutes for members who left, and builds one field with all
    mentions**, which can exceed Discord's 1024-character limit (MOD-141..143).
15. **`/Mutes Create` creates a new "Muted" role every run** without looking for an existing one (MOD-83). The success
    text in `Refresh` has a typo ("Succussfully").
16. **Warn is the only mod action without `RequireUserGuildPermissions`** and without any bot gate; it relies on
    `RequirePermissions`. Behaviour should be identical in practice (MOD-63..65); confirm owner bypass (MOD-65).
17. **DM failure handling is inconsistent**: `/Ban` swallows all exceptions (logs non-403 only), `/Warn` catches only
    BadRequest/Unauthorized and logs to the mod log, `/Mute` and `/Unmute` catch every `Exception`. `/Kick` never DMs
    (MOD-11, 43, 58, 95).

## Findings

Record failures here as `ID - observed - expected - severity`.

| ID | Observed | Expected | Severity | Follow-up |
|----|----------|----------|----------|-----------|
|    |          |          |          |           |

## Promote to automated tests **[auto]**

### Automated

Integration tests in `Grimoire.IntegrationTests/Moderation/` now cover these cases. They no longer need a manual run.

- `/Warn` (ported in spec 3.2): `WarnTests` covers MOD-57 end to end (the defer, the DM before the reply, the sin,
  the mod-log post), 61 and 62 through registration, MOD-65 (owner, admin) and the text command, MOD-197. The rules
  are unit tests in `Grimoire.UnitTests/Features/Moderation/Warn`: MOD-58 and 59 (`WarnUserTests`), 60 and the blank
  reason (`WarnRequestTests`), 66 (a theory) and 68 (`WarnEmbedsTests`). MOD-67 is covered for every command by
  `CommandMatrixTests` and `ModuleGateTests`. MOD-64 is enforced by Discord from the registered permission.
- `/Ban`, `/Unban` and `/Kick` (ported in spec 3.3): `BanTests` keeps the C7 smoke tests (MOD-01 and 32 for `/Ban`
  and its event, MOD-27 for a client ban, MOD-33 for `/Unban`, MOD-34 and 42 for a client unban), registration
  (MOD-07, 08), DSharpPlus's checks (MOD-12 to 16, 22, 37 to 39), MOD-10, 18 (one rank case, for the live role
  positions), 29, 30, 36, the text command MOD-198, and KI-08's unattributed ban. `KickTests` keeps MOD-43 (smoke), 45
  to 49, 51 (one rank case), 54 and the text command MOD-199. The rules are unit tests in
  `Grimoire.UnitTests/Features/Moderation`: the rank (MOD-17 to 21, 23, 50 to 53, `ModerationRankTests`), the inputs
  (`BanRequestTests`), the effects (`BanUserTests`, `UnbanUserTests`, `KickMemberTests`, MOD-02, 09, 11, 26, 44), the
  events (`BanEventsTests`: MOD-28, 31, 35, 41) and the embeds (`ModerationEmbedsTests`). MOD-24, 40 and 55 are
  covered for every command by `CommandMatrixTests` and `ModuleGateTests`. MOD-03 to 06 are retired. MOD-25 is in
  A-35; MOD-56 (rejoining) is Discord's behaviour.
- `MuteTests`: MOD-90 to 92, 94 to 97, 100 to 107, 109, 110, 112, 113 and 115 to 122. Skipped: MOD-92's DM text
  (KI-05), MOD-93 (zero-length mutes are never recorded, KI-07), MOD-106 and 107's phantom records (KI-04), MOD-109
  (KI-01) and MOD-114 (KI-11). MOD-99 and 123 are in A-11, MOD-111 in A-35, and MOD-108 stays manual.
- `ModerationCrossCheckTests`: MOD-190, 193 and 194.
- `MuteExpiryTests`: MOD-124 to 134 and 136 to 140. `LockExpiryTests`: MOD-178 to 184 and 186 to 189. MOD-135 and
  185 (retries after backoff) stay manual, and 141 to 143 are blocked by KI-26.
- `MuteAdminTests`: MOD-69 to MOD-80, 82 to 86, and 88. MOD-81 is skipped (KI-27). Listing muted members is skipped
  (KI-26). MOD-87's diagnostics contents are in A-20, and MOD-89 in A-35. The progress messages in MOD-79 and MOD-86
  are successive edits of one response, so the moderator only sees the last.
- `LockCommandTests`: MOD-144 to 158, 163, 164 and 169 to 177 (MOD-156, 158 and 169 through registration). The
  lock-and-reply half of MOD-159 is here too. Skipped: MOD-173 and 174's leftover lock record (KI-06). MOD-176 is in
  A-35, and expiry (MOD-178 onward) in A-11.
- `ThreadLockTests`: the enforcement half of MOD-159, plus MOD-160, 161, 162, 165, 166 and 167, and the lifting half
  of MOD-163. MOD-168 is a skipped test (KI-12). The `/Lock` and `/Unlock` replies are still manual (backlog A-10).
- `Integration/Shared/MultiGuildTests.cs`: MOD-25 (as its mirror, a ban in Test-B), 89, 111, 176 and 196.

### Candidates

- Done in spec 3.4, as unit tests: `MuteRolesTests`, `UnmuteCaseTests`, `MuteProcessorTests`, `MuteRejoinedTests`
  and `MuteRestoreTests` (MOD-90 to MOD-140, MOD-200 to MOD-204), `MuteSqlTests` for the statements.
- The processors' due queries take only the bot's guilds (MOD-139, MOD-188); a gone member or channel is stored as `TargetGone` (MOD-127, MOD-182).
- `SettingsModule` lock state: re-lock keeps the **original** previous allowed/denied (MOD-151, 152); unlock of an
  unlocked channel returns NotFound (MOD-150, 164); expired-lock queries return only the newest row.
- `PermissionsExtensions` lock helpers (`RevokeLockPermissions`, `SetLockPermissions`, `RevertLockPermissions`,
  voice variants): overwrite math incl. preserving unrelated bits and previously-set lock bits (MOD-147, 148, 153).
- `ChannelLockReverter.RevertAsync` with a substituted channel: no `@everyone` overwrite, existing overwrite (MOD-186).
- `DurationTypeExtensions`: minutes / hours / days offsets.
- `BanAddedEvent` sin-reuse vs new-sin decision at the 30 s boundary, and audit-log failure paths (MOD-29, 30).
- Command level with NSubstitute for `AddBanCommand`, `KickUser`, `Warn`, `MuteUser`, `UnmuteUser`: order of DB write
  versus Discord call (MOD-26, 51, 106), which is currently untested.
