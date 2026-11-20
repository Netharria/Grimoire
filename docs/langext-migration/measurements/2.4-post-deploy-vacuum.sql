-- This file is part of the Grimoire Project.
--
-- Copyright (c) Netharia 2021-Present.
--
-- All rights reserved.
-- Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

-- Migration spec 2.4, section 6.3: deploy-day maintenance, part 1 of 2. Run it once the bot has logged "Applied
-- pending migrations" (runbook, docs/operations/first-deploy.md, step 8), then run 2.4-post-deploy.sql.
--
-- How to run: open this file in pgAdmin's Query Tool and run it (F5). It must stay ONE statement: pgAdmin sends a
-- whole file as one string, which PostgreSQL runs as one transaction, and VACUUM refuses to run inside a transaction
-- ("VACUUM cannot run inside a transaction block"). It takes no lock that stops the bot reading or writing.
--
-- Why: the migration rewrites most tables, which clears their bloat but leaves them without planner statistics, and
-- production's statistics were reset before (2.1). These two tables aren't rewritten, so they get a VACUUM as well as
-- the statistics (2.1, "Statistics and bloat").

VACUUM (ANALYZE) "Messages", "MessageHistory";
