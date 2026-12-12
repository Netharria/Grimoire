# Documentation index

Where to find the current answer for each topic. When two documents disagree, the one listed here as the source wins.
Older documents carry a banner at the top saying what replaced them.

## Current sources

| Topic | Source | Notes |
|---|---|---|
| Building, testing, code style, project layout | [`../CLAUDE.md`](../CLAUDE.md) | Also covers configuration keys and the Stryker setup. |
| Running the bot, configuration for self-hosting | [`../README.md`](../README.md) | User-facing. |
| The language-ext migration: sections, order, settled conflicts | [`langext-migration/plan.md`](langext-migration/plan.md) | Part 2 overrides the design decisions where they differ. |
| Design specs for each migration section | [`langext-migration/specs/`](langext-migration/specs/) | One per section, reviewed before its code. |
| Production measurements and the first deploy's budget | [`langext-migration/measurements/2.1-results.md`](langext-migration/measurements/2.1-results.md) | Section 2.1. The scripts beside it; `2.1-copy.sql` writes and runs only on a throwaway clone. |
| Checks against real Discord: what the fake can't answer | [`langext-migration/measurements/discord-results.md`](langext-migration/measurements/discord-results.md) | The `discord-*.sh` scripts beside it, for a test server and a test bot only. |
| The deploy rehearsal: its scripts and results | [`langext-migration/measurements/2.4-results.md`](langext-migration/measurements/2.4-results.md) | Section 2.4. The pre-flight and post-deploy scripts are for pgAdmin on production; `2.4-rehearse.sh` writes only to `grimoire_24_*` clones. |
| Deploying the first release | [`operations/first-deploy.md`](operations/first-deploy.md) | The owner's runbook, rehearsed by 2.4. |
| Design decisions (FP, performance, schema, feature behaviour) | [`review/design-decisions.md`](review/design-decisions.md) | Read with the plan's part 2. |
| Branch-review decisions (defect fixes) | [`review/review-decisions.md`](review/review-decisions.md) | |
| Known issues | [`testing/known-issues.md`](testing/known-issues.md) | Each open KI is assigned to a migration section. |
| Why specific code is the way it is: reasons, history, quirks and test rationale (formerly code comments) | [`code-notes.md`](code-notes.md) | By project and type. The code holds only XML docs of current behaviour; new reasons go here or in the spec. |
| Problems in DSharpPlus (suspected and confirmed) | [`upstream/dsharpplus.md`](upstream/dsharpplus.md) | `DSP-` entries for the owner to review, report or fix. The KI links to its entry. |
| Manual test plan, by feature area | [`testing/README.md`](testing/README.md) | The area docs `01`–`09`. |
| Errors and results: the four error cases, `Fin`, `Validation`, `Write<T>` | [`architecture.md`](architecture.md), section 3 | The migration bridge (`FinTaskExtensions`) is in spec 1.1. |
| Architecture: layers, effects, error model, boundaries, tests | [`architecture.md`](architecture.md) | Updated as migration sections land. |
| Data access: `Sql` values, `Db<RT>`, retries, transactions, database errors, Dapper type handlers, SQL tests | [`architecture.md`](architecture.md), section 5 | EF Core stays for migrations (plan C3). |
| Discord calls: `Discord<RT>`, snapshots, retries, Discord errors, guild log posts and the log gate | [`architecture.md`](architecture.md), section 6 | Spec 1.4. |
| PluralKit lookups: `PluralKit<RT>`, `ProxyLookup`, the rate limit and its errors | [`architecture.md`](architecture.md), section 7 | Spec 1.5. |
| Telemetry: spans, metrics, the error id, sampling, redaction | [`architecture.md`](architecture.md), section 8 | Spec 1.6. |
| Running telemetry: App Platform variables, otel-lgtm, NPM, retention, finding a trace | [`operations/telemetry.md`](operations/telemetry.md) | The owner deploys the home side. |

## Historical

Kept for their reasoning. They are not current, and they move to `docs/archive/` in migration Phase 5.

| Document | What it was |
|---|---|
| [`domain-model/`](domain-model/README.md) | The April 2026 domain-model review and its implemented specs. `error-result-validation-strategy.md` is superseded by the migration (C1, C4). |
| [`review/branch-review.md`](review/branch-review.md) | Defect review of `feature/reorganizing`; decided in `review-decisions.md`. |
| [`review/design-review.md`](review/design-review.md), [`review/design/`](review/design/) | The FP/performance/C# 15 review; decided in `design-decisions.md`. |
| [`testing/automation-backlog.md`](testing/automation-backlog.md) | The integration-test backlog A-00 to A-53, complete. |
