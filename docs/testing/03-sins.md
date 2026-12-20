# 03 - Sins

Scope: `/SinLog`, `/Pardon`, `/Forget`, `/Reason`, `/ModSettings` (View, PublicBanLog, AutoPardon), and `/Publish`
(Ban, Unban, Kick). This covers viewing, pardoning and editing the sin records that area 02's Ban, Kick, Warn and
Mute create.

Source: `Grimoire/Features/Moderation/ModSettings/`, `Grimoire/Features/Moderation/Sins/`, `Grimoire/Features/Moderation/PublishSins/`,
`Grimoire.Settings/Services/SettingsModule.Moderation.AutoPardon.cs`.

This doc was written from the source while automating it (backlog A-14 to A-17). Each section lists the automated
test class that covers it. Do the standard preflight from `00-environment.md` first, with the mod log set to `#modlog`.

## A. `/SinLog type [user] [show]`

Gates: `RequireGuild`, `[ModuleGate(Moderation)]` (spec 3.6). Everyone sees the command. A member without Manage
Messages can only view their own log; their slash reply is ephemeral, and their text command gets its log by DM (C11).
Types: Warn, Mute, Ban, Kick, All, Mod. `show` is `Recent` (the default) or `Full`. Recent lists the sins inside the
auto-pardon window and sums up the older ones in one line by type; Full lists every sin. Pardoned sins are struck
through, with who first pardoned them, when, and the newest pardon reason; with Full, a sin out of the window and not
pardoned is struck through with "Lapsed on …" (DD-1, OQ-3). A log over 2048 characters is split into pages, the first
the reply and the rest follow-ups. Text: `!sinlog all @user full` (the user must be given to reach `full`).

| ID      | Precondition                                                        | Action                                                                    | Expected Discord result                                                                                                                       | Expected DB / log |
|---------|---------------------------------------------------------------------|---------------------------------------------------------------------------|-----------------------------------------------------------------------------------------------------------------------------------------------|-------------------|
| SIN-01  | `user1` has a warn, a mute, a ban and a kick                        | `mod` runs `/SinLog type:All user:user1`                                  | Public embed "Sin log for user1"; one entry per sin: `**id : Type** : <timestamp>`, `Reason:`, `Moderator:`                                   | none              |
| SIN-02  | As SIN-01                                                           | `type:Warn` (and Mute, Ban, Kick)                                         | Only that type is listed                                                                                                                      | none              |
| SIN-03  | `mod` has sins                                                      | `mod` runs `/SinLog type:All` with no user                                | `mod`'s own log                                                                                                                               | none              |
| SIN-04  | `user1` has sins                                                    | `user1` (no Manage Messages) runs `/SinLog type:All`                      | Own log, ephemeral                                                                                                                            | none              |
| SIN-04b | As SIN-04                                                           | `user1` types `!sinlog all`                                               | Own log by DM, nothing in the channel; with DMs closed, a 🔒 reaction (C11)                                                                   | none              |
| SIN-05  | none                                                                | `user1` runs `/SinLog type:All user:user2`                                | Ephemeral red "You do not have permission to view other users' logs."                                                                         | none              |
| SIN-06  | `user1` has no sins                                                 | `/SinLog type:All user:user1`                                             | "That user does not have any logs"                                                                                                            | none              |
| SIN-07  | Auto-pardon 30 days; one sin 40 days old, one recent                | `/SinLog type:All user:user1`                                             | The recent sin is listed; the old one isn't, and the log ends "**Older than the auto-pardon window:** 1 warn. Use `show: Full` to list them." | none              |
| SIN-07b | As SIN-07                                                           | `/SinLog type:All user:user1 show:Full` (text: `!sinlog all @user1 full`) | Both listed; the old one struck through with "*Lapsed on <date>*", no summary line                                                            | none              |
| SIN-07c | Only sins older than the window                                     | `/SinLog`                                                                 | "Nothing inside the auto-pardon window." and the summary line                                                                                 | none              |
| SIN-08  | One sin pardoned with "sorry"                                       | `/SinLog type:All user:user1`                                             | Struck through, then "**Pardoned by: @mod on <timestamp>**" and "Pardon reason: sorry"                                                        | none              |
| SIN-09  | A sin whose reason was changed with `/Reason`                       | `/SinLog`                                                                 | The newest reason is shown                                                                                                                    | none              |
| SIN-10  | A sin with no reason, and one from a client ban with no audit actor | `/SinLog`                                                                 | "Reason: No reason given"; the system sin shows `Moderator: System`                                                                           | none              |
| SIN-11  | `mod` has issued bans, mutes, warns and kicks                       | `mod` runs `/SinLog type:Mod`                                             | "Moderation log for mod" with Bans, Mutes, Warns and Kicks, all time                                                                          | none              |
| SIN-12  | `admin` has issued sins, `mod` has not                              | `mod` runs `/SinLog type:Mod user:admin`                                  | `admin`'s counts (KI-29, fixed)                                                                                                               | none              |
| SIN-13  | `user1` has enough sins to need two pages                           | `/SinLog type:All user:user1`                                             | Every page visible, the later ones as follow-ups (KI-30, fixed)                                                                               | none              |
| SIN-14  | Moderation disabled                                                 | `/SinLog`                                                                 | "This module is disabled in this server."                                                                                                     | none              |
| SIN-15  | Sins in Test-A and Test-B                                           | `/SinLog` in Test-A                                                       | Only Test-A sins (A-35)                                                                                                                       | none              |

Automated in `Grimoire.IntegrationTests/Moderation/SinLogTests.cs`.

## B. `/Pardon`, `/Forget`, `/Reason`

Gates for all three: `RequireGuild`, `[ModuleGate(Moderation)]`, and Manage Messages, checked by the bot (everyone
sees the commands). `sin_id` is an integer option from 1. The reply and the mod log post are one embed (spec 3.6, UX 4):
User (mention), Sin Id, Moderator, Reason, time. "Could not find a sin with that ID." is always yellow and ephemeral.
As text, the reason is the whole rest of the message (KI-117). Forget deletes the sin with its reasons, pardon and
published-message rows; it refuses a mute that's still in force.

| ID     | Precondition                              | Action                                                              | Expected Discord result                                                                             | Expected DB / log                                                                                |
|--------|-------------------------------------------|---------------------------------------------------------------------|-----------------------------------------------------------------------------------------------------|--------------------------------------------------------------------------------------------------|
| SIN-20 | `user1` has a warn                        | `mod` runs `/Pardon sin_id:n reason:"forgiven"`                     | "Pardoned": User, Sin Id, Moderator, Reason                                                         | `Pardons` row with mod and date; `PardonReasonHistory` row "forgiven". `#modlog`: the same embed |
| SIN-21 | none                                      | `/Pardon` with a blank reason                                       | Ephemeral red "The reason can't be empty."                                                          | none                                                                                             |
| SIN-22 | none                                      | `/Pardon sin_id:999`                                                | Ephemeral yellow "Could not find a sin with that ID."                                               | none                                                                                             |
| SIN-23 | A sin in Test-B                           | `/Pardon` its id in Test-A                                          | As SIN-22                                                                                           | none                                                                                             |
| SIN-24 | A sin for a user with no username history | `/Pardon` it                                                        | Pardoned; User shows their mention                                                                  | as SIN-20                                                                                        |
| SIN-25 | A pardoned sin                            | `/Pardon` it again                                                  | "Pardon reason updated", with "Previous reason"; the pardon keeps its first moderator and date (Q8) | One `Pardons` row; a second `PardonReasonHistory` row. `#modlog` "Pardon reason changed"         |
| SIN-26 | none                                      | `sin_id:abc` or `sin_id:0`                                          | Argument error; nothing pardoned                                                                    | none                                                                                             |
| SIN-27 | none                                      | `user1` (no Manage Messages) runs `/Pardon`, `/Forget` or `/Reason` | "You do not have the required permissions to use this command."                                     | none                                                                                             |
| SIN-28 | Moderation disabled                       | Run each                                                            | "This module is disabled in this server."                                                           | none                                                                                             |
| SIN-29 | A warn                                    | `mod` types `!pardon n they apologised in modmail`                  | Public "Pardoned" with Reason "they apologised in modmail" (KI-117)                                 | as SIN-20                                                                                        |
| SIN-30 | A pardoned sin with two reasons           | `mod` runs `/Forget sin_id:n`                                       | "Sin forgotten": User, Sin Id, Moderator                                                            | Sin, its reasons and pardon deleted. `#modlog`: the same embed                                   |
| SIN-31 | none                                      | `/Forget sin_id:999`                                                | As SIN-22                                                                                           | none                                                                                             |
| SIN-32 | A published ban                           | `/Forget` it                                                        | "Sin forgotten" with "Its post in the public ban log stays; delete it there if needed."             | The `PublishedMessages` rows go; the public post stays                                           |
| SIN-33 | A mute that's still running               | `/Forget` its sin                                                   | Ephemeral red "This sin's mute is still in force. Use `/Unmute` first, then forget it."             | Nothing deleted                                                                                  |
| SIN-40 | `user1` has a warn                        | `mod` runs `/Reason sin_id:n reason:"updated"`                      | "Reason updated": User, Sin Id, Moderator, Reason "updated", Previous reason                        | New `SinReasonHistory` row; `/SinLog` shows "updated". `#modlog`: the same embed                 |
| SIN-41 | none                                      | `/Reason sin_id:999 reason:"x"`                                     | As SIN-22                                                                                           | none                                                                                             |
| SIN-42 | As SIN-24                                 | `/Reason` that sin                                                  | Updated                                                                                             | as SIN-40                                                                                        |
| SIN-43 | none                                      | Reason over 1000 characters on `/Pardon` or `/Reason`               | Discord's client rejects it                                                                         | none                                                                                             |

Automated in `Grimoire.IntegrationTests/Moderation/SinAdminTests.cs`.

## C. `/ModSettings`

Gates: `RequireGuild` and Manage Guild, checked by the bot; AutoPardon and PublicBanLog have
`[ModuleGate(Moderation)]`, View has none and shows whether the module is on (spec 3.18). View replies ephemerally.
AutoPardon durations are Days, Months (30 days) or Years (365 days), from a day to 100 years. Zero resets to the
default, 10950 days (30 years): "Auto pardon is back to its default, 30 years."

| ID     | Precondition                            | Action                                                             | Expected Discord result                                                                                             | Expected DB / log                                                   |
|--------|-----------------------------------------|--------------------------------------------------------------------|---------------------------------------------------------------------------------------------------------------------|---------------------------------------------------------------------|
| SIN-50 | Fresh guild                             | `admin` runs `/ModSettings View`                                   | Ephemeral "Current moderation System Settings": Module Enabled True, Auto Pardon Duration "30 years", Ban Log None  | none                                                                |
| SIN-51 | Auto-pardon 60 days, ban log `#general` | View                                                               | "2 months" and `#general`                                                                                           | none                                                                |
| SIN-52 | none                                    | `/ModSettings AutoPardon duration_type:Months duration_amount:3`   | "Will now auto pardon sins after 3 Months"                                                                          | Setting 90 days; `#modlog` "@admin updated auto pardon to 3 Months" |
| SIN-53 | none                                    | AutoPardon with amount 0                                           | Reply says "after 0 Days"; View still shows "30 years" (zero falls back to the default)                             | Setting 0                                                           |
| SIN-54 | none                                    | AutoPardon Years with a very large amount                          | **Expected:** a clear refusal. **Actual:** the duration overflows `TimeSpan` and the command errors (KI-35)         | none                                                                |
| SIN-55 | none                                    | `/ModSettings PublicBanLog option:Select Channel channel:#general` | Ephemeral "Updated the public ban log to #general"                                                                  | Setting; `#modlog` line                                             |
| SIN-56 | Ban log set                             | `option:Off`                                                       | "Disabled the public ban log."                                                                                      | Setting cleared; `#modlog` line                                     |
| SIN-57 | Bot can't send in `#private`            | Select `#private`                                                  | Private "@Grimoire doesn't have permission to send messages in that channel."                                       | Setting unchanged                                                   |
| SIN-58 | none                                    | `option:Select Channel` with no channel                            | Error "Select a channel when using the Select Channel option."                                                      | Setting unchanged                                                   |
| SIN-59 | none                                    | `mod` (no Manage Guild) runs any subcommand                        | Permission error                                                                                                    | none                                                                |
| SIN-60 | Moderation disabled                     | Run View, then AutoPardon and PublicBanLog                         | View runs and shows Module Enabled False; AutoPardon and PublicBanLog say "This module is disabled in this server." | none                                                                |

Automated in `Grimoire.IntegrationTests/Moderation/ModSettingsTests.cs`.

## D. `/Publish Ban|Unban|Kick sin_id`

Gates: `RequireGuild`, `[ModuleGate(Moderation)]`, and Manage Messages, checked by the bot. Each posts an
embed to the public ban log channel (`/ModSettings PublicBanLog`) with the date, the user's newest username and id,
and the reason. Publishing again edits the earlier message. Unban publishes the ban's latest pardon, so the ban must
be pardoned first (`/Unban` records nothing itself, KI-09).

| ID      | Precondition                                       | Action                                           | Expected Discord result                                                                                           | Expected DB / log                                                             |
|---------|----------------------------------------------------|--------------------------------------------------|-------------------------------------------------------------------------------------------------------------------|-------------------------------------------------------------------------------|
| SIN-70  | A ban sin with reason "spam"; ban log `#general`   | `mod` runs `/Publish Ban sin_id:n`               | "Successfully published ban : n". `#general` gets a "Ban" embed: Date, "**User:** user1 (id)", "**Reason:** spam" | `PublishedMessages` row (Ban). `#modlog` "@mod published ban reason of sin n" |
| SIN-71  | SIN-70 done, reason since changed                  | Publish again                                    | The same message is edited with the new reason                                                                    | No second row                                                                 |
| SIN-72  | SIN-70 done; the published message deleted by hand | Publish twice more                               | One new message, then edited (KI-36, fixed)                                                                       | The row holds the new id                                                      |
| SIN-73  | A warn sin                                         | `/Publish Ban sin_id:<warn>`                     | "Could not find a ban with that Sin Id."                                                                          | none                                                                          |
| SIN-74  | No ban log configured                              | `/Publish Ban`                                   | Ephemeral yellow "No public ban log is set. Use `/ModSettings PublicBanLog` to set one." (Q33)                    | none                                                                          |
| SIN-74b | The ban log channel was deleted                    | `/Publish Ban`                                   | Ephemeral red "The public ban log channel no longer exists. Use `/ModSettings PublicBanLog` to set another."      | none                                                                          |
| SIN-75  | Ban log `#private`, which the bot can't send in    | `/Publish Ban`                                   | "I don't have permission to send a message in #private. I need **Send Messages**." and a guild issue              | none                                                                          |
| SIN-76  | A ban sin, not pardoned                            | `/Publish Unban sin_id:n`                        | Ephemeral red "The ban must be pardoned first before the unban can be published."                                 | none                                                                          |
| SIN-77  | The ban pardoned with "appealed"                   | `/Publish Unban sin_id:n`                        | "Unban" embed with the pardon's latest reason and its first date (Q8b)                                            | `PublishedMessages` row (Unban)                                               |
| SIN-78  | A kick sin                                         | `/Publish Kick sin_id:n`                         | "Kick" embed                                                                                                      | `PublishedMessages` row (Kick)                                                |
| SIN-79  | A ban of a user with no username history           | `/Publish Ban`                                   | Published, the user shown by mention and id                                                                       | as SIN-70                                                                     |
| SIN-79b | A pardon with no reason (legacy)                   | `/Publish Unban`                                 | "**Reason:** No reason given"                                                                                     | as SIN-77                                                                     |
| SIN-80  | none                                               | `user1` runs `/Publish Ban`; Moderation disabled | Permission error; module disabled                                                                                 | none                                                                          |

Automated in `Grimoire.IntegrationTests/Moderation/PublishTests.cs`.

## Code observations

1. **`/SinLog type:Mod` ignores the user option** (KI-29). It counts sins by the invoker, under the given user's name,
   and doesn't count kicks.
2. **Multi-page sin logs show only the last page** (KI-30). After the defer, every `ReplyAsync` edits the original
   response.
3. ~~**Pardon details mix two pardons**~~ (defect 7). Fixed by spec 2.3: a sin has one pardon, so `/SinLog` names its
   first moderator and date, and `/Publish Unban` uses that date with the latest reason (Q8b).

4. **`/Pardon` without a reason throws** (KI-32). The reason defaults to `""`, which `ModerationReason.Create` rejects.
5. **Pardon and Reason can't find sins of users with no username history** (KI-33). The username lookup doubles as
   the existence check.
6. ~~**Forget's log title uses the bot's nickname**~~ (KI-34). Gone with spec 3.6: the log is the reply's "Sin
   forgotten" embed.

## Findings

Record failures from manual runs here.
