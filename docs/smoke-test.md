# Smoke test

A quick pass over each feature in a test server after a deploy or a DSharpPlus upgrade. The integration tests cover the
detail; this checks that each feature works against real Discord. Use a test server with the bot, a moderator account,
a member account and a mod log channel. Try the text form (`!`) of a command where noted.

## Startup

- [ ] The bot starts, the migrations log as applied (or none pending), and it shows as online. No "database server's
      certificate isn't verified" warning in production.
- [ ] `/Diagnostics Check` reports no problems you didn't expect.

## Settings

- [ ] `/Modules View`, then `/Modules Set` turns a module off and on again.
- [ ] `/GeneralSettings View`; set the mod log channel.
- [ ] A command of a disabled module is refused.

## Moderation

- [ ] `/Warn` a member (and `!warn @member a reason of several words`): the DM, the reply and the mod log post.
- [ ] `/Mute` for 1 minute: the role is given, then taken away when it ends; `/Unmute` lifts one early.
- [ ] `/Lock` a channel for 1 minute, then `/Unlock`; lock a thread and post in it as the member;
      there, `!level` as the member gets no answer and `/level` answers privately.
- [ ] `/Kick` and `/Ban` the member account, then `/Unban`: each recorded once in `/SinLog`.
- [ ] `/Kick` as a moderator who has Manage Messages but not Kick Members: it works.
- [ ] `/Pardon` and `/Reason` on a sin; `/Publish` a ban.
- [ ] Spam as the member: the spam filter mutes them.
- [ ] `/Purge` a few messages.

## Logging

- [ ] Post, edit and delete a message: the edit and delete logs post, the delete log names who deleted it.
- [ ] Add and remove a reaction on a logged message.
- [ ] Join and leave with the member account: the join log names the invite.
- [ ] Change the member's display name and avatar: the user logs post.

## Leveling

- [ ] Post as the member until they earn XP; `/Level` shows it, `/Leaderboard` lists them.
- [ ] `/Rewards Add` a role at level 1: the member gets it on their next XP.
- [ ] `/Award` and `/Reclaim` XP.

## Custom commands

- [ ] `/Commands Learn` a command in the editor, then run it as `/Command` and as text.
- [ ] Edit it, restore an old version from `/Commands History`, then `/Commands Forget` it.
- [ ] Run a command with `%Mention` on a role that isn't mentionable, as a member without Mention Everyone: the role
  is shown and nobody is pinged. As an administrator: the role is pinged.

## Alerts

- [ ] An urgent alert reaches the alert channel (stop the database briefly, or take away a log channel's permission).
