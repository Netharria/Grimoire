# Checks against real Discord

Questions the fake Discord harness can't answer, run by the owner on a test server with a test bot, through Discord's
REST API (v10) with `curl`. The scripts are beside this file. Each needs `DISCORD_TOKEN` and the ids it names; never
run them with production's token.

## Setup

A test bot invited with View Channel and Manage Roles only. On the test server, @everyone had Send Messages, Connect,
Manage Messages and (from the third run) Speak turned off; Embed Links and Attach Files stayed on. `Muted` sat below
the bot's role and `High` above it. Channels outside any category unless said.

## 1. Discord's Manage Roles exception (`discord-manage-roles.sh`, `discord-manage-roles-followup.sh`, 2026-12-12)

For spec 3.8b, section 2.6. The full tables are in spec 3.8b, section 11.

| # | Finding | From |
|---|---|---|
| D-1 | A bot that isn't an Administrator **can't allow Manage Roles** in a channel overwrite that doesn't already allow it, on its member or on its own role, though it holds Manage Roles in the server | R-1, R-5a (first run) |
| D-2 | Once a **person** grants Manage Permissions in a channel, on the bot's member or its role, the exception works: the bot may allow and deny bits it doesn't hold, on its own overwrite and on others' | R-4a, R-5a–c (second run), R-7a, R-7b |
| D-3 | Without it, the bot may allow or deny only bits it holds | R-4 (first run) |
| D-4 | A voice channel can't be edited at all without **Connect**: 50001 Missing Access, even for a bit the bot holds. With Connect, it's the same per-bit rule as text (50013 for a bit it lacks) | R-8; check 1 below |
| D-5 | A write that leaves Manage Roles out takes a person's grant away: the overwrite is replaced whole | R-4a (second run) |
| D-6 | Channel overwrites don't check the role order: the bot can edit the overwrite of a role above its own | R-6 |

## 2. Other open questions (`discord-checks.sh`, 2026-12-12)

| # | Question | Answer | Left open by |
|---|---|---|---|
| 1 | Is Connect what a voice edit needs? (Bot's role given Connect, not Speak) | **Yes.** Deny View Channel and deny Connect to `Muted` on voice: 204. Deny Speak, which the bot lacks: 403, **50013**, not 50001 | Spec 3.8b, AQ-5 |
| 2 | Which "parent" counts for allowing or denying a bit the bot lacks in the server? | **The category counts:** in a channel inside a category whose overwrite allows the bot's role Send Messages, denying Send Messages to `Muted` is 204. **The channel's own overwrite doesn't:** with only that allowing it, 403, 50013 | Spec 3.5, OQ-6 |
| 3 | A guild the bot can't reach: 403 or 404? | **404, 10004 Unknown Guild, for all three:** a guild the bot was removed from, a real guild it never joined, and an id that isn't a guild. Discord doesn't tell them apart, so a guild lookup's `NotFound` means only "not reachable now". A member, channel, role and message in a left guild weren't run: **assumed, not checked** (owner, 2026-12-12), members and roles answer 404 10004 too, since their routes start with the guild; channels and messages, looked up by channel id alone, may answer 403 50001 Missing Access, as a hidden channel does (check 4). Neither changes the code: nothing looks up a channel in a guild the bot has left (the mute and lock workers skip them), and 3.8d never takes a 403 as deleted | Spec 1.4, OQ-9 |
| 4 | A channel the bot can't see, against one that's deleted | **Different answers.** Hidden: GET and an overwrite PUT are 403, **50001** Missing Access. Deleted channel: 404, **10003** Unknown Channel, for both. Deleted role: 404, **10011** Unknown Role | Spec 3.8b; plan 3.8d |
| 5 | Deleting a message that's already deleted | 404, **10008** Unknown Message | Spec 1.4 |
| 6 | Empty content, an embed with an empty description | **Both refused:** empty content is 400, **50006** "Cannot send an empty message"; an empty description is 400, **50035** (`BASE_TYPE_REQUIRED`). An embed with only a title is accepted | Branch review C-1 |
| 7 | Two embeds over 6,000 characters together | **Refused:** 4,000 + 2,900 is 400, **50035** `MAX_EMBED_SIZE_EXCEEDED`; 4,000 + 1,900 is accepted. The limit is the message's total, across its embeds | Branch review L-5 |
| 8 | Does an attachment's signed URL download after its message is deleted? | **Yes**, 200 at 10 s and at 60 s after the delete. The URL carries an expiry (`ex`, about a day later); whether the CDN serves it until then is still to check by fetching the URL again later | Branch review L-1 |
| 9 | A 1,000-character audit log reason; banning twice; unbanning twice | **Not run yet** | Branch review, section 5 |
