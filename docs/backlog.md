# Backlog

Work that was put off on purpose, one line each. Each item gets a spec before its code. The reasons behind older
decisions are in the `docs-archive` tag (`git show docs-archive:docs/...`).

## Features

- **Built-in text commands in a locked thread.** `!level` in a locked thread is deleted by the lock and still
  answered: DSharpPlus.Commands' text processor isn't a step of `HandleMessage`. Suggested: a runner check.
- **Leaderboard and `/Reclaim` UX pass.** Both still take an `option` parameter (Q40 kept it for now).

## Operations

- **First production deploy**, through [`operations/first-deploy.md`](operations/first-deploy.md). Delete the runbook
  and its scripts afterwards.
- **Drop the 18 legacy tables** (P-7), in a release after the first deploy has run in production.
- **One guild log queue per channel** (Q29). Today one bounded queue with one reader posts every server's logs, so a
  slow or rate-limited channel delays all of them.

## Refactors

- **"Not yourself" as a type**: `NotSelf` returns the checked target instead of discarding it.
- **`ModerationEmbeds.Action`, `NewSin.*` and `Reply.Logged` take the `ModeratorCall`** instead of guild, actor and
  time separately. `NewSin` is in `Grimoire.Domain`, which can't see `ModeratorCall`.
- **One runner gate for the guild permission tiers**, replacing `[RequireUserGuildPermissions]` and its DSharpPlus
  refusal message.

## DSharpPlus

- **Report the open entries** in [`upstream/dsharpplus.md`](upstream/dsharpplus.md): confirmed DSP-1, 2, 4, 10, 11 and
  18 are ready; suspected DSP-3, 6, 9, 12 to 17 need a reproduction or a question first.
- **Restore `DiscordStartService.StopAsync`'s disconnect** once DSP-18 is fixed upstream.
- **A post in the first moments after connecting can fail** inside DSharpPlus (DSP-4). Contained: the failure is typed
  and retried.

## Tests

- **`PaginationTests.RewardsView_SecondPage_ShowsTheNextRewardWhole` can time out under parallel load.** Not seen in a
  full run since spec 3.17.
