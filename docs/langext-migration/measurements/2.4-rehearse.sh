#!/usr/bin/env bash
# This file is part of the Grimoire Project.
#
# Copyright (c) Netharia 2021-Present.
#
# All rights reserved.
# Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

# Migration spec 2.4, section 2.3: the rehearsal on clones of a restored production backup. WRITES, but only to
# databases named grimoire_24_*, which it creates from SOURCE and drops at the end (unless KEEP=1). It never writes to
# SOURCE. NEVER point it at production.
#
# Prerequisites:
#   - SOURCE: a database at main's schema, restored from the backup being rehearsed (spec 2.1.4). Run
#     2.4-preflight.sql against it first.
#   - The Postgres server runs in the Docker container DB_CONTAINER (the server log gives each statement's time), and
#     is reachable on PGHOST:PGPORT as PGUSER, a superuser, with the password in PGPASSFILE (not on the command line).
#   - Docker, the .NET SDK and git. Run from anywhere inside the repository.
#
# Usage:
#   SOURCE=grimoire_24_restore DB_CONTAINER=grimoire-db PGPASSFILE=~/.pgpass \
#     docs/langext-migration/measurements/2.4-rehearse.sh
#
# Optional: BACKUP_FILE (a pg_dump -Fc file: the rollback step restores it and times it), OUT (where the raw outputs
# go; they hold ids, so never inside the repository), KEEP=1 (keep the clones), SKIP_FALLBACK=1, SKIP_INTERRUPT=1.
#
# The last lines it prints are the summary for measurements/2.4-results.md: counts and times only, no ids.

set -euo pipefail
# Under pipefail, never end a pipeline with a reader that stops early (head, grep -q): the writer's SIGPIPE fails it.

: "${SOURCE:?Set SOURCE to the restored database (main's schema)}"
: "${DB_CONTAINER:?Set DB_CONTAINER to the Postgres container's name}"
: "${PGPASSFILE:?Set PGPASSFILE; the password never goes on the command line}"
export PGHOST="${PGHOST:-localhost}" PGPORT="${PGPORT:-5432}" PGUSER="${PGUSER:-Grimoire}" PGPASSFILE

REPO=$(git rev-parse --show-toplevel)
HERE="$REPO/docs/langext-migration/measurements"
COMMIT=$(git -C "$REPO" rev-parse --short HEAD)
BASELINE_COMMIT=94d2809   # spec 2.4, section 2.3.1: the chain as 2.0 committed it
OUT="${OUT:-${XDG_STATE_HOME:-$HOME/.local/state}/grimoire-rehearsal/$(date -u +%Y%m%dT%H%M%SZ)}"
IMAGE="grimoire:rehearsal-$COMMIT"
mkdir -p "$OUT"
chmod 700 "$OUT"

summary() { printf '%s\n' "$*" | tee -a "$OUT/summary.txt"; }
ms_since() { echo $(( ($(date +%s%N) - $1) / 1000000 )); }
q() { psql -X -At -v ON_ERROR_STOP=1 "$@"; }
clone() {
    case "$1" in grimoire_24_*) ;; *) echo "refusing to create $1: not a grimoire_24_* name" >&2; exit 1 ;; esac
    q -d postgres -c "DROP DATABASE IF EXISTS \"$1\"" -c "CREATE DATABASE \"$1\" TEMPLATE \"$SOURCE\""
}
drop() { q -d postgres -c "DROP DATABASE IF EXISTS \"$1\""; }
password() { awk -F: -v h="$PGHOST" -v u="$PGUSER" '($1 == h || $1 == "*") && ($4 == u || $4 == "*") { print $5; exit }' "$PGPASSFILE"; }

# Starts the image against a clone with an invalid token: it migrates, then Discord refuses the token and the host
# stops, before any worker can change data (spec section 4, "the bot's token"). Never give it a real token.
run_bot() {
    local db=$1 log=$2
    docker run --rm --name "rehearsal-$db" --add-host=host.docker.internal:host-gateway \
        -e "ConnectionStrings__Grimoire=Host=host.docker.internal;Port=$PGPORT;Database=$db;Username=$PGUSER;Password=$(password)" \
        -e token=invalid.token.rehearsal -e validImageExtensions=png \
        "$IMAGE" > "$log" 2>&1 || true
}

summary "2.4 rehearsal of $COMMIT on $SOURCE ($(q -d "$SOURCE" -c "SELECT pg_size_pretty(pg_database_size(current_database()))")), $(date -u +%Y-%m-%dT%H:%MZ)"
[ "$(git -C "$REPO" status --porcelain | wc -l)" -eq 0 ] || summary "WARNING: the working tree has uncommitted changes"

# 0. The post-deploy script expects the chain's last migration (M-1). Stop if a later one was added without it.
last_migration=$(ls "$REPO/Grimoire.Migrations/Migrations" "$REPO/Grimoire.Migrations/Migrations/Settings" \
    | grep -E '^[0-9]{14}_[A-Za-z]+\.cs$' | sed 's/\.cs$//' | sort | tail -1)
grep -q "'$last_migration'" "$HERE/2.4-post-deploy.sql" \
    || { echo "2.4-post-deploy.sql's M-1 doesn't expect $last_migration; update it first" >&2; exit 1; }
summary "chain ends at $last_migration"

# 1. Baseline (section 2.3.1): the chain as 2.0 committed it, from a worktree, run with psql. Only its data matters.
if [ ! -s "$OUT/base.sql" ]; then
    wt=$(mktemp -d)
    git -C "$REPO" worktree add --detach "$wt/src" "$BASELINE_COMMIT" > /dev/null
    (cd "$wt/src" && dotnet build Grimoire/Grimoire.csproj -v q > /dev/null \
        && ConnectionStrings__Grimoire="Host=localhost;Database=none;Username=x;Password=x" \
           dotnet ef migrations script 20250705185227_SpamFilterOverrides --context GrimoireMigrationsDbContext \
           --project Grimoire.Migrations --startup-project Grimoire --no-build -o "$OUT/base.sql" > /dev/null)
    git -C "$REPO" worktree remove --force "$wt/src"
    sed -i '1s/^\xEF\xBB\xBF//' "$OUT/base.sql"
fi
clone grimoire_24_base
t=$(date +%s%N); q -d grimoire_24_base -f "$OUT/base.sql" > "$OUT/base-run.log"
summary "baseline ($BASELINE_COMMIT) migrated in $(ms_since "$t") ms"

# 2. The deploy path (section 2.3.2): the image, through MigrationRunner, with every statement's time in the log.
docker build -q -t "$IMAGE" "$REPO" > /dev/null
summary "image $IMAGE: $(docker run --rm --entrypoint dotnet "$IMAGE" --list-runtimes | grep NETCore.App)"
clone grimoire_24_new
q -d postgres -c 'ALTER DATABASE grimoire_24_new SET log_min_duration_statement = 0' > /dev/null
before=$(q -d grimoire_24_new -c "SELECT pg_database_size(current_database())")
since=$(date -u +%Y-%m-%dT%H:%M:%S.%NZ)
(while :; do q -d postgres -c "SELECT pg_database_size('grimoire_24_new')" 2> /dev/null || true; sleep 0.5; done) \
    > "$OUT/new-size.log" &
sampler=$!
t=$(date +%s%N); run_bot grimoire_24_new "$OUT/new-bot.log"; wall=$(ms_since "$t")
kill "$sampler"; wait "$sampler" 2> /dev/null || true
q -d postgres -c 'ALTER DATABASE grimoire_24_new RESET log_min_duration_statement' > /dev/null
docker logs --since "$since" "$DB_CONTAINER" 2>&1 | grep -E 'duration: [0-9.]+ ms' > "$OUT/new-statements.log" || true
applied=$(grep -oE 'Applied pending migrations in [0-9]+ ms' "$OUT/new-bot.log" || echo "NOT FOUND")
summary "deploy path: \"$applied\" (container $wall ms in all); unauthorized as planned: $(grep -c Unauthorized "$OUT/new-bot.log" || true) line(s)"
summary "longest statements:"
grep -oE 'duration: [0-9.]+ ms +(execute <unnamed>|statement): .{0,90}' "$OUT/new-statements.log" \
    | sed -E 's/ +(execute <unnamed>|statement): / /' | sort -t' ' -k2 -rn | awk 'NR <= 5 { print "    " $0 }' \
    | tee -a "$OUT/summary.txt"
peak=$(sort -n "$OUT/new-size.log" | tail -1)
after=$(q -d grimoire_24_new -c "SELECT pg_database_size(current_database())")
summary "disk: before $(numfmt --to=iec "$before"), peak $(numfmt --to=iec "${peak:-0}"), after $(numfmt --to=iec "$after")"

# 3. The runbook's maintenance (section 2.3.3), each file sent whole, as pgAdmin sends it.
for f in 2.4-post-deploy-vacuum.sql 2.4-post-deploy.sql; do
    t=$(date +%s%N)
    psql -X -d grimoire_24_new -c "$(cat "$HERE/$f")" > /dev/null 2> "$OUT/$f.out"
    summary "$f: $(ms_since "$t") ms, $(grep -c ERROR "$OUT/$f.out" || true) error(s); $(grep -o 'VERDICT [A-Z]* -- [^:]*' "$OUT/$f.out" | tr '\n' ';' || true)"
done

# 4. Equivalence (section 2.3.5).
equivalence() {
    q -v side="$1" -d "$2" -f "$HERE/2.4-equivalence.sql" | grep -E '^[EN]-[0-9]' | LC_ALL=C sort > "$3"
}
compare() {   # compare <label> <file a> <file b>: prints "only a, only b"
    grep "^$1|" "$2" > "$OUT/.a" || true; grep "^$1|" "$3" > "$OUT/.b" || true
    echo "$(LC_ALL=C comm -23 "$OUT/.a" "$OUT/.b" | wc -l) only in the first, $(LC_ALL=C comm -13 "$OUT/.a" "$OUT/.b" | wc -l) only in the second ($(wc -l < "$OUT/.a") lines)"
}
equivalence base grimoire_24_base "$OUT/eq.base.out"
equivalence new grimoire_24_new "$OUT/eq.new.out"
for label in E-1 E-2 E-4 E-5 E-6; do summary "$label: $(compare "$label" "$OUT/eq.base.out" "$OUT/eq.new.out")"; done
grep '^E-5|' "$OUT/eq.base.out" > "$OUT/.a" || true; grep '^E-5|' "$OUT/eq.new.out" > "$OUT/.b" || true
LC_ALL=C comm -3 "$OUT/.a" "$OUT/.b" | cut -d'|' -f2 | sort -u | sed 's/^/    E-5 differs in: /' | tee -a "$OUT/summary.txt"
violations=$(grep '^N-' "$OUT/eq.new.out" | grep -v '|info|' | grep -vc '|0$' || true)
summary "N- checks: $violations violation(s)"
grep '^N-' "$OUT/eq.new.out" | grep -v '|info|' | grep -v '|0$' | sed 's/^/    /' | tee -a "$OUT/summary.txt" || true
grep '|info|' "$OUT/eq.new.out" | sed 's/^/    /' | tee -a "$OUT/summary.txt"

schema() { pg_dump --schema-only --no-owner --no-privileges -d "$1" | grep -v '^\\\(un\)\?restrict ' > "$2"; }
schema grimoire_24_new "$OUT/schema.new.sql"

# 5. The fallback (section 2.3.6): dotnet ef database update with Command Timeout=1800, as from the owner's machine.
if [ "${SKIP_FALLBACK:-0}" != 1 ]; then
    clone grimoire_24_fallback
    t=$(date +%s%N)
    (cd "$REPO" && ConnectionStrings__Grimoire="Host=$PGHOST;Port=$PGPORT;Database=grimoire_24_fallback;Username=$PGUSER;Password=$(password);Command Timeout=1800" \
        dotnet ef database update --context GrimoireMigrationsDbContext --project Grimoire.Migrations \
        --startup-project Grimoire > "$OUT/fallback.log" 2>&1) || summary "FALLBACK FAILED: see $OUT/fallback.log"
    summary "fallback: $(ms_since "$t") ms (build included); schema against the deploy path's: $(schema grimoire_24_fallback "$OUT/schema.fallback.sql"; diff -q "$OUT/schema.new.sql" "$OUT/schema.fallback.sql" > /dev/null && echo identical || echo DIFFERENT)"
    [ "${KEEP:-0}" = 1 ] || drop grimoire_24_fallback
fi

# 6. Interrupted (section 2.3.7): kill the image during GrimoireSchema, start it again, compare with the deploy path.
if [ "${SKIP_INTERRUPT:-0}" != 1 ]; then
    clone grimoire_24_interrupted
    # Kill while the last migration's longest statement (XpHistory's rewrite) is running, so the cut is really inside
    # a migration. No early-closing reader in a pipeline here: under pipefail its SIGPIPE would fail the test for good.
    run_bot grimoire_24_interrupted "$OUT/interrupted-1.log" &
    bot=$!
    until [ "$(q -d postgres -c "SELECT count(*) FROM pg_stat_activity WHERE datname = 'grimoire_24_interrupted' AND state = 'active' AND query LIKE 'ALTER TABLE \"XpHistory\"%'" 2> /dev/null || true)" = 1 ]; do
        kill -0 "$bot" 2> /dev/null || { summary "INTERRUPT NOT TESTED: the bot finished before the rewrite was seen"; break; }
        sleep 0.05
    done
    docker kill rehearsal-grimoire_24_interrupted > /dev/null 2>&1 || true
    wait "$bot" || true
    cut_at=$(q -d grimoire_24_interrupted -c 'SELECT max("MigrationId") FROM "__EFMigrationsHistory"')
    run_bot grimoire_24_interrupted "$OUT/interrupted-2.log"
    equivalence new grimoire_24_interrupted "$OUT/eq.interrupted.out"
    schema grimoire_24_interrupted "$OUT/schema.interrupted.sql"
    rerun=$(grep -oE 'Applied pending migrations in [0-9]+ ms' "$OUT/interrupted-2.log" || echo "NOTHING PENDING: NOT A REAL INTERRUPTION")
    summary "interrupted: killed with $cut_at as the last applied; rerun: \"$rerun\"; schema $(diff -q "$OUT/schema.new.sql" "$OUT/schema.interrupted.sql" > /dev/null && echo identical || echo DIFFERENT); checks $(diff -q "$OUT/eq.new.out" "$OUT/eq.interrupted.out" > /dev/null && echo identical || echo DIFFERENT) to the deploy path's"
    [ "${KEEP:-0}" = 1 ] || drop grimoire_24_interrupted
fi

# 7. Rollback (section 2.3.8): restore the backup into a fresh database and time it.
if [ -n "${BACKUP_FILE:-}" ]; then
    drop grimoire_24_rollback; q -d postgres -c 'CREATE DATABASE grimoire_24_rollback' > /dev/null
    t=$(date +%s%N)
    pg_restore --no-owner --no-privileges -d grimoire_24_rollback "$BACKUP_FILE" > "$OUT/rollback.log" 2>&1 \
        || summary "ROLLBACK RESTORE REPORTED ERRORS: see $OUT/rollback.log"
    summary "rollback: restored $BACKUP_FILE in $(ms_since "$t") ms; last migration $(q -d grimoire_24_rollback -c 'SELECT max("MigrationId") FROM "__EFMigrationsHistory"')"
    [ "${KEEP:-0}" = 1 ] || drop grimoire_24_rollback
fi

if [ "${KEEP:-0}" != 1 ]; then drop grimoire_24_base; drop grimoire_24_new; fi
summary "raw outputs (they hold ids; delete them with the backup, spec OQ-2): $OUT"
