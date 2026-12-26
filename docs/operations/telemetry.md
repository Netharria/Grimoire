# Telemetry runbook

How Grimoire's traces, metrics and logs get from the bot to Grafana, how to set up each end, and how to use them.
The code is described in [`architecture.md`](../architecture.md), section 8.

```
DigitalOcean App Platform (the bot)          home server
───────────────────────────────────          ───────────
OTLP/HTTP, gzip, basic auth  ──HTTPS──►  Nginx Proxy Manager ──► otel-lgtm
(background threads, bounded queues)     otlp.<domain>           collector (tail sampling) → Tempo · Loki · Mimir
console logs ──► App Platform's logs     grafana.<domain> ──────► Grafana :3000
```

The bot sends straight to home: App Platform has no sidecars, and its disk is wiped on every deploy. If home is down,
the bot keeps a few minutes of traces and logs in memory, then drops new ones (spec 1.6, OQ-3). Metrics recover their
totals at the next export. App Platform's console logs always have every line, with its trace id.

## 1. The bot (App Platform)

Set these as app-level environment variables. Encrypt the header.

| Variable                      | Value                                                                                        |
|-------------------------------|----------------------------------------------------------------------------------------------|
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `https://otlp.<domain>` (no path: the exporters add `/v1/traces`, `/v1/metrics`, `/v1/logs`) |
| `OTEL_EXPORTER_OTLP_PROTOCOL` | `http/protobuf` (the code sets it too)                                                       |
| `OTEL_EXPORTER_OTLP_HEADERS`  | `Authorization=Basic <base64 of user:password>`, encrypted                                   |
| `OTEL_EXPORTER_OTLP_TIMEOUT`  | `10000`                                                                                      |
| `OTEL_RESOURCE_ATTRIBUTES`    | optional, for example `deployment.environment.name=production`                               |
| `telemetryTraceUrl`           | optional: a Grafana link with `{traceId}` in it, added to alerts. See section 4              |

Without `OTEL_EXPORTER_OTLP_ENDPOINT`, nothing is exported and the bot logs "Telemetry export is off" once at
startup. Spans still run in process, so the error id in a reply is still a trace id.

To make the header value: `printf 'user:password' | base64`.

**When export fails** the bot logs "Telemetry export problem (…, at most once a minute)" at Warning, from the
OpenTelemetry SDK's own reports (dropped spans, failed exports). Look for it in App Platform's runtime logs.

### Running the bot locally

Put the same variables in the `environmentVariables` of a profile in `Grimoire/Properties/launchSettings.json`
(ignored by git). Two things have stopped local exports from reaching home:

- **Rider's OpenTelemetry integration** adds its own `OTEL_EXPORTER_OTLP_ENDPOINT` and the per-signal
  `OTEL_EXPORTER_OTLP_{TRACES,METRICS,LOGS}_ENDPOINT` (a `localhost` port of Rider's) when it starts the bot. They
  override the profile's, so everything goes to Rider, with no export error and no "export is off" line. Turn it off
  for the project, or run `dotnet run --project Grimoire --launch-profile <profile>`. To see what a running bot
  actually has: `tr '\0' '\n' < /proc/<pid>/environ | grep OTEL_`.
- **A DNS filter at home** (Pi-hole, AdGuard) may block a name with "telemetry" in it, answering `0.0.0.0`. Allow
  the OTLP host there. With split DNS (a local record pointing the name at NPM's LAN address), keep the public record
  to the public address only: a private address in public DNS is tried by App Platform too, and fails.

## 2. Home: otel-lgtm

Run `grafana/otel-lgtm` (pin the tag) with its data on a volume, so a restart keeps everything:

```yaml
services:
  otel-lgtm:
    image: grafana/otel-lgtm:<pinned tag>
    restart: unless-stopped
    volumes:
      - otel-lgtm-data:/data
      - ./otelcol-config.yaml:/otel-lgtm/otelcol-config.yaml:ro   # with tail sampling, see below
    environment:
      GF_SECURITY_ADMIN_PASSWORD: <change me>
    # No published ports: NPM reaches it on the shared Docker network.
volumes:
  otel-lgtm-data:
```

**Tail sampling:** merge [`deploy/otel-lgtm/tail-sampling.yaml`](../../deploy/otel-lgtm/tail-sampling.yaml) into
the image's own collector config, as its header says. It keeps every trace except a worker tick that succeeded and
did nothing, and a message that succeeded and was kept (`grimoire.message.fate = kept`: neither a locked thread's
delete nor spam; spec 3.9, which replaced 3.7's clean-spam-check rule) unless it levelled a member up or granted a
reward (`grimoire.xp.outcome = level_up` or `grimoire.xp.rewards` set; spec 3.14) or named a custom command that ran,
wasn't allowed or was refused (`grimoire.message.command` other than `unknown` or `empty`; spec 3.17), and an edit that
succeeded and recorded
nothing (`grimoire.message.logged` is `unchanged` or `unsaved`; spec 3.10's `drop-quiet-edits`), and a reaction event
that succeeded and posted nothing (an add or a removal whose `grimoire.reaction.outcome` isn't `quick`, and every
"remove this emoji" or "remove all"; spec 3.12's `drop-quiet-reactions`). Deletes are all kept; a delete's root carries
`grimoire.message.reactions`, the reactions its log listed. `grimoire_message_log_quick_removals_total` counts the
reactions removed within the window, posted or not.
Check the config path and the policy keys against the image's collector version.

**Retention** (spec 1.6, OQ-8): traces 90 days, logs 90 days, metrics 2 years. Each is set in its backend's config
inside the image (Tempo's `compactor.compaction.block_retention`, Loki's `limits_config.retention_period` with the
compactor's retention on, and Mimir's or Prometheus's retention). Copy each file out the same way as the collector's,
edit it, and mount it back. Check how much disk a week uses before trusting the numbers.

`otel-lgtm` is published for development and demos. It works for one owner, but upgrades are manual: pin the tag,
and back up the volume before changing it.

## 3. Home: Nginx Proxy Manager

Two proxy hosts. Never publish 4317, 4318 or 3000 directly.

| Host               | Forwards to             | Protection                                                                                                                                                                                                                 |
|--------------------|-------------------------|----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `otlp.<domain>`    | `otel-lgtm:4318` (HTTP) | TLS (Let's Encrypt), an access list with basic auth (the user and password in the bot's header). Raise the client body size to at least 8 MB (Advanced: `client_max_body_size 8m;`), so a big batch isn't refused with 413 |
| `grafana.<domain>` | `otel-lgtm:3000`        | TLS, Grafana's own login with the admin password changed. An access list as well if you like                                                                                                                               |

Test the OTLP route from anywhere: `curl -i -u user:password -X POST https://otlp.<domain>/v1/traces -H
'Content-Type: application/x-protobuf' --data-binary ''` should answer 200 (an empty export), and 401 without `-u`.

## 4. Using it

**From a user's report.** A user who got "Something went wrong" quotes a 32-character id. In Grafana, Explore →
Tempo → TraceQL, paste the id. The trace shows the command, each database and Discord call under it, and which one
failed, with its status, Postgres code or Discord code. The root span carries the command's options that identify
nobody, as `grimoire.command.option.*` (a length in `.seconds`, a channel or sin id, `given` for a user; never a
reason or other text). The logs for the same trace are one click away (Loki, by `trace_id`), including the command's
"finished" line with every option as typed, reasons included. Only ported commands have traces; an unported
command's lines have no `trace_id` (search Loki by its name instead). Slow-command alerts carry the trace id too.

**From an alert.** Urgent and warning alerts for commands, events and workers carry "[Id …]", the same trace id. With
`telemetryTraceUrl` set, for example
`https://grafana.<domain>/explore?left={"datasource":"tempo","queries":[{"query":"{traceId}","queryType":"traceql"}]}`
(adjust to your Grafana's data source name), the alert has a "View trace" link.

**Starter dashboards** (build in Grafana, from Mimir):

| Panel                                | Query idea                                                                                                                                                                                                                                                                                                                                                                                                                                            |
|--------------------------------------|-------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| Command latency, p50/p95, by command | `histogram_quantile(0.95, sum by (le, grimoire_command) (rate(grimoire_command_duration_seconds_bucket[5m])))`                                                                                                                                                                                                                                                                                                                                        |
| Error rate                           | `grimoire_outcome` of `Unavailable` and `Defect` over all, from the duration histograms' counts                                                                                                                                                                                                                                                                                                                                                       |
| Outages by dependency                | `sum by (grimoire_dependency, grimoire_operation) (rate(grimoire_call_duration_seconds_count{grimoire_outcome="Unavailable"}[5m]))`                                                                                                                                                                                                                                                                                                                   |
| Retries                              | `rate(grimoire_call_retries_total[5m])` by dependency                                                                                                                                                                                                                                                                                                                                                                                                 |
| Queues                               | `grimoire_guildlog_queue_depth`, `grimoire_pluralkit_queue_depth`                                                                                                                                                                                                                                                                                                                                                                                     |
| Gateway                              | `grimoire_gateway_disconnected_seconds`: seconds since the gateway's last frame once that's a minute, else 0 (spec 3.20). `sum by (grimoire_gateway_reconnection) (increase(grimoire_gateway_gaps_total[1d]))`: gaps that ended `resumed` or as a `new_session` (events missed)                                                                                                                                                                       |
| Database pool                        | Npgsql's `db_client_connection_count` by state, pool `grimoire`                                                                                                                                                                                                                                                                                                                                                                                       |
| Editor and picker latency, by route  | `histogram_quantile(0.95, sum by (le, grimoire_interaction_route) (rate(grimoire_interaction_duration_seconds_bucket[5m])))`: a button, menu or modal of `/Commands Learn` or `/Commands History` (spec 3.17)                                                                                                                                                                                                                                         |
| Custom command saves                 | `sum by (grimoire_custom_command_save) (increase(grimoire_custom_command_saved_total[1d]))`: `added`, `updated`, `restored`, `forced` (Save anyway, Restore anyway), and `changed` (a save refused because another moderator saved first)                                                                                                                                                                                                             |
| Settings cache hit rate              | FusionCache's hit and miss counters, for the cache named `Settings` (spec 3.1)                                                                                                                                                                                                                                                                                                                                                                        |
| Settings served from fail-safe       | `sum by (grimoire_settings_document, error_type) (rate(grimoire_settings_stale_total[5m]))`: anything above 0 means the database is failing and guilds are running on their last good settings                                                                                                                                                                                                                                                        |
| Moderation DMs not delivered         | `sum by (grimoire_moderation_action, grimoire_moderation_dm) (increase(grimoire_moderation_actions_total[1d]))` (spec 3.2): the share of each action whose DM was `refused` (closed DMs), `failed` (an outage or a bug), `not_in_server` or `bot`, against `sent`. A rise in `failed` is worth a look; `refused` is members' own settings                                                                                                             |
| Mutes that gave up                   | `sum by (grimoire_mute_transition, grimoire_mute_via) (increase(grimoire_moderation_mute_transitions_total[1d]))` (spec 3.4): `activated`, `expired`, `removed` and `gave_up`. A `gave_up` is an expiry that couldn't take the role off after about 15 minutes of tries, so the member may still hold it; the mod log says so in red                                                                                                                  |
| Mute roles given back                | `sum by (grimoire_mute_via) (increase(grimoire_moderation_mute_restored_total[1d]))`: `rejoin` (a member rejoined during a mute) or `startup` (the check after a guild download found one who rejoined while the bot was offline)                                                                                                                                                                                                                     |
| Locks that gave up                   | `sum by (grimoire_lock_transition, grimoire_lock_kind, grimoire_lock_via) (increase(grimoire_moderation_lock_transitions_total[1d]))` (spec 3.5): `activated`, `expired`, `removed` and `gave_up`. A `gave_up` is an expiry that couldn't restore a channel after about 15 minutes of tries, so it may still be locked; `/Unlock` finishes it                                                                                                         |
| Thread lock enforcement              | `sum by (grimoire_thread_lock_what, grimoire_thread_lock_author) (increase(grimoire_moderation_thread_lock_enforced_total[1d]))`: messages and reactions removed from locked threads, by `member`, `bot` or `webhook` (a PluralKit proxy, KI-112)                                                                                                                                                                                                     |
| Outbox backlog                       | `grimoire_outbox_due` by `grimoire_outbox_kind` (`mute`, `channel_lock`, `thread_lock`) and `grimoire_outbox_phase` (`apply`, `lift`): the due items the last tick found. A value stuck at 50, the tick's limit, means the processor is behind                                                                                                                                                                                                        |
| Bans the bot couldn't attribute      | `sum by (grimoire_ban_source) (increase(grimoire_moderation_bans_recorded_total[1d]))` (spec 3.3): `command`, `audit_log` or `unattributed`. `unattributed` bans are recorded as System, usually because a guild denied View Audit Log. A `/Ban` whose event came too late shows `grimoire.handoff.result=timed_out` on its command span; its event's trace is separate (the gateway event has no link to the command)                                |
| XP gains                             | `sum by (grimoire_xp_outcome) (increase(grimoire_xp_gains_total[1d]))` (spec 3.14): `excluded`, `cooling`, `earned` and `level_up`. `grimoire_xp_cooling` is the members in the cooldown map.                                                                                                                                                                                                                                                         |
| Rewards not given                    | `sum by (grimoire_xp_reward_result) (increase(grimoire_xp_rewards_results_total[1d]))`: `granted`, `refused` (Discord or the bot's setup said no; a guild issue says why), `missing` (the role is gone), `failed` (an outage or a bug) and `dm_failed` (closed DMs, mostly).                                                                                                                                                                          |
| XP compaction                        | `sum by (grimoire_xp_compacted_kind) (increase(grimoire_xp_compacted_total[1d]))`: `rows` deleted and `members` folded, committed batches only. A `mismatched` `grimoire.xp.compaction.check` on an item span comes with an Urgent `CompactionMismatch` alert.                                                                                                                                                                                        |
| Settings editor changes              | `sum by (grimoire_settings_editor, grimoire_settings_editor_action) (increase(grimoire_settings_rule_changes_total[1d]))` (spec 3.17c): picks in the channel rules and list editors that wrote something, by editor (`xp_channels`, `xp_members`, `spam_channels`, `log_channels`, `diagnostics_ignores`) and action (`never`, `always`, `clear`, `add`, `remove`). The interaction span carries `grimoire.interaction.picked`, how many were picked. |

The exact metric names depend on how Mimir translates OTLP names (dots become underscores, units and `_total` are
added). Check them in Explore first.

`grimoire_alerts_posts_total` counts urgent posts by `grimoire_alert_post` (`posted`, `held`, `no_channel`,
`not_found`, `refused`, `failed`); `grimoire_guild_issues_posts_total` counts issue reports by `grimoire_issue_post`
(the same outcomes, with `no_log` for an unset mod log). A rise in `not_found` or `refused` means the alert channel or
a guild's mod log needs fixing.

**Alerts worth setting in Grafana:** no `grimoire_command_duration_seconds_count` increase for 30 minutes (the bot or
the export is down); `grimoire_gateway_disconnected_seconds > 120`; any `Defect` outcome; any
`grimoire_settings_stale_total` increase for 10 minutes (settings are being served stale: the database is down, or a
stored document doesn't parse, which the bot logs at Error).

**Settings in a trace.** Each settings read is a `settings {Kind}.Read` span tagged `grimoire.settings.cache` =
`hit`, `miss` or `stale`; on a miss its `db Settings.LatestDocument` span is underneath. A stale read has a
`fail-safe` event with the load's `error.type`, so the outage shows in the trace even though the user saw nothing.
A write is `settings {Kind}.Write`, with a `conflict` event for each lost race.
