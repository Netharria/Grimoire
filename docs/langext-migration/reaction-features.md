# Reaction features (section 3.12)

> **Resumed (owner, 2026-12-21):** 3.12 ports reactions and builds both features below. The source is now
> [`specs/3.12-reactions.md`](specs/3.12-reactions.md); these notes are kept as the discussion that led to it.

Section 3.12 is on hold while the owner asks users what they want (owner, 2026-12-16). When it resumes, its spec
either ports reactions with one or both features below, or drops the `Reactions` table and `ReactionEvents`. Neither
feature has a spec yet; these notes record the options as discussed, not decisions.

## What the data can support

- Reactions are recorded only on messages the message log saved: not the bot's posts, other bots' posts or unlogged
  channels (spec 3.10).
- They're deleted with their message by the foreign-key cascade when the log cleanup purges messages older than about
  30 days. Nothing builds up, so dropping the table now and adding it back later loses at most a month of history.
- Each row has who reacted (`UserId`), the emoji, `ReactedAt` and, once removed, `RemovedAt`.
- So all-time statistics, a starboard (Discord already gives the counts) and reaction roles (on the bot's own posts)
  don't fit. Recent moderation context does.

## Feature A: reactions in the delete log

When a logged message is deleted, its delete log post lists the reactions it had and who added them.

```
Reactions
💀 3: @ana @ben @cal
👍 1: @dee
Removed: 🖕 @eve (2 s after adding it)
```

- One embed field, one line per emoji: the emoji, the count, then the members as mentions (mentions in an embed don't
  ping; the client shows names).
- Removed reactions get their own line with how long each was up. Showing who reacted is the reason to keep the rows:
  counts alone are on Discord's message already.
- A field holds 1024 characters, about 40 mentions. Past that a line ends in "+N more", and the counts stay exact. A
  full list as an attached text file is possible (`LogBulkDelete` already attaches files) but left out of a first
  version.
- No field when the message had no reactions, so the usual delete log is unchanged.
- Optional: the bulk-delete dump gets a reactions column in the same form.

## Feature B: a log of quickly removed reactions

A reaction that is added and removed within a threshold is logged. This catches harassment by reaction (a reaction
the target sees, then removed), which neither Discord's audit log nor any other Grimoire log records.

```
┌ [avatar] eve (@eve)                                        orange
│ Reaction by eve: 🖕 on a message by @ana in #general,
│ removed 2 s after it was added. [Jump to message]
│
│ Message
│ "honestly I think the new rules are fine…"   (first ~200 characters)
│
│ User ID: 123…  •  today at 14:02
└
```

- A new log type, `ReactionRemoved`, in the MessageLog module, with its own channel like the edit and delete logs.
- The threshold is a MessageLog setting, default 30 s: 10 s misses some, a minute catches ordinary "wrong emoji"
  changes.
- Only single removals count. "Remove all" and "remove this emoji" are moderator actions on the whole message and
  never post.
- The bot's own removals (the thread lock's, `ThreadLockEvents`) are announced first, as `BotDeletions<RT>` does for
  messages, and skipped.
- Only reactions on logged messages, since the time it was added comes from the stored `ReactedAt`.
- Discord's remove event names whose reaction went, not who removed it, and the audit log doesn't record reaction
  removals. A moderator removing a reaction within the threshold looks the same as the member removing their own, so
  the wording says "Reaction by eve … removed", never "eve removed".
- One post per removal at first. If that floods, a member's removals within a few seconds can be grouped into one post
  later, at the cost of in-memory state.

## Considered and left out

- **Removing a member's reactions** (`/Purge Reactions @user [since]`): the one use only stored rows allow, since
  Discord's API can't list a user's reactions. The owner judged it unnecessary (2026-12-16).

## Questions for users

- Would it help to see who reacted to a deleted message, and with what?
- Have you seen people add a reaction and quickly remove it to harass someone?
- Would you want a log of those removals, and in which channel?
- Is 30 seconds the right threshold?

## Dependencies

- Nothing later in the plan depends on 3.12's code. 3.13's purge removes reactions by the cascade whatever happens to
  `ReactionEvents`, and 3.20 uses DD-3 and DD-9 for its own types.
- 4.3 doesn't need it: its breaking change (`PermissionsFor`) isn't called by `ReactionEvents`.
- Phase 5 does: it deletes `GrimoireDbContext`, and `ReactionEvents` still runs on EF. 3.12 is settled, ported or
  dropped, before then.
