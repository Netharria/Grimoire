# DSharpPlus: suspected and confirmed problems

Problems found in DSharpPlus while working on Grimoire, collected here for the owner to review, then report upstream
or fix. Grimoire's side of each one (a workaround, a containment, a skipped test) stays in
[`../testing/known-issues.md`](../testing/known-issues.md) or the migration spec that found it. This file holds what
we know about DSharpPlus's side: what we saw, where in its source, and how sure we are.

**Version:** `5.0.0-nightly-02624`, source commit
[`95ac2634`](https://github.com/DSharpPlus/DSharpPlus/tree/95ac2634b0725ab2ec25e09aa98886006be259bd) (spec 4.3).
Re-check every open entry when the version changes. **Re-checked on 02624 (2026-12-21):** every entry below, against
`git diff 6d4bff4d 95ac2634`; the files DSP-1, 3, 4, 6, 10 to 16 cite are unchanged (`DiscordChannel.Guild` and
`DiscordGuild.GetAuditLogsAsync` included), so they stand as written. DSP-2 and DSP-9 are updated below.

**Status values:** *suspected* (read in the source, or seen without a cause), *confirmed* (reproduced, with the
cause found), *reported* (an upstream issue or PR exists), *fixed upstream* (in a version Grimoire uses), *not a
bug* (checked and dropped).

**Adding an entry:** give it the next `DSP-` number. Say what Grimoire saw, quote the DSharpPlus code by file and
method, give a reproduction if there is one, and link the KI or spec. Never fix it by reaching into DSharpPlus's
internals from Grimoire. Contain it at our edge and leave the fix to upstream.

## Summary

| #      | Status                        | Area             | Problem                                                                                                                                                           | Grimoire side                             |
|--------|-------------------------------|------------------|-------------------------------------------------------------------------------------------------------------------------------------------------------------------|-------------------------------------------|
| DSP-1  | confirmed                     | Gateway events   | `GuildMemberUpdated`'s "before" values equal the new values                                                                                                       | Q17, Q17d                                 |
| DSP-2  | confirmed                     | Gateway          | Socket-closed, zombied and resumed events never fire                                                                                                              | KI-48                                     |
| DSP-3  | suspected, not reproduced     | REST rate limits | A timeout on a route's first request leaves the route "pending" for good                                                                                          | spec 1.4, section 3.10                    |
| DSP-4  | confirmed                     | Gateway cache    | A guild's cached channels have no client reference for a moment at startup, so a post to one throws `NullReferenceException`                                      | KI-54, spec 1.4                           |
| DSP-5  | not a bug                     | REST retries     | A timed-out POST may be sent again, posting twice                                                                                                                 | spec 1.4, section 3.10                    |
| DSP-6  | suspected                     | REST             | A resilience context and a `CancellationTokenSource` leak on every failed request                                                                                 | —                                         |
| DSP-7  | not a bug                     | REST errors      | 401 and 403 throw the same exception, but the status code is kept on it                                                                                           | spec 1.4, section 3.5                     |
| DSP-8  | fixed upstream                | Audit log        | A message-delete entry's `Target` was the moderator                                                                                                               | KI-39                                     |
| DSP-9  | suspected, reproduced         | Shutdown         | Disposing a client whose connect failed throws `NullReferenceException` twice, and the process dies (exit 139)                                                    | spec 2.4                                  |
| DSP-10 | confirmed                     | Entities         | `DiscordMember.Hierarchy` throws when none of the member's roles is in the guild cache                                                                            | spec 3.5b                                 |
| DSP-11 | confirmed                     | Commands         | The slash command map and registration lists are static, shared by every client in a process                                                                      | integration test performance (2026-12-13) |
| DSP-12 | suspected, read in the source | Gateway cache    | A new session's READY doesn't drop servers it doesn't list                                                                                                        | spec 3.8d                                 |
| DSP-13 | suspected, read in the source | Commands         | `[RequireGuild]` and the text form of `[RequirePermissions]` read the guild and the bot from the cache, so a cache miss refuses or throws before the command runs | spec 3.5d                                 |
| DSP-14 | suspected, read in the source | REST             | `GetAuditLogsAsync` with a limit asks again after a short page                                                                                                    | spec 3.10                                 |
| DSP-15 | suspected, read in the source | Interactions     | Answering with a modal leaves `ResponseState` unacknowledged                                                                                                      | spec 3.17                                 |
| DSP-16 | suspected, read in the source | Gateway events   | Reaction events don't expose `burst`                                                                                                                              | spec 3.12                                 |
| DSP-17 | suspected, read in the source | Gateway          | With no READY on the first connect, the heartbeat loop throws instead of reconnecting                                                                             | spec 4.3                                  |
| DSP-18 | confirmed                     | Shutdown         | A second `DisconnectAsync` throws, so disposing a client after a disconnect throws                                                                                | spec 4.3, OQ-3                            |

## Entries

### DSP-1 `GuildMemberUpdated`'s "before" values can't be trusted · confirmed

- **Seen:** `UsernameBefore` and `AvatarHashBefore` always equal the new values. `NicknameBefore` and
  `GuildAvatarHashBefore` are right only for a member that was already cached, and the event args don't say which
  case applies.
- **Where:** `DiscordClient.Dispatch.cs`, `OnGuildMemberUpdateEventAsync`. `UpdateUserCache(userAfter)` runs before
  the event is raised, and `DiscordMember.Username` and `.AvatarHash` read through `Discord.UserCache[Id]`. An
  uncached member's "before" is built from the new payload.
- **Verified:** 2026-11-10, by reading the source (design decision Q17).
- **Grimoire:** since spec 3.11, reads no before value at all: `LogProfileChange` compares the member's current
  values against its own last-known cache (`KnownProfiles`, Q17d), or the newest stored rows on a miss.
- **To report:** the before values should be captured before the cache update, and the args should say whether the
  member was cached.

### DSP-2 Gateway disconnects and resumes are never raised · confirmed

- **Seen (nightly-02611):** `SocketClosedEventArgs` and `ZombiedEventArgs` can have handlers registered but are never
  dispatched. The resume loop consumes the RESUMED payload without forwarding it, so `SessionResumedEventArgs` doesn't
  fire after a resume.
- **Where:** `GatewayClient`.
- **Grimoire:** since spec 3.20, reads the gateway's health from the transport instead: `TimedTransport` decorates
  `ITransportService` and stamps every frame, so a minute of silence is a gap and two minutes an urgent alert. The
  handlers for the three events are gone. KI-48 is fixed on Grimoire's side; the events are still worth reporting.
- **Re-checked on 02624 (2026-12-21):** still so. #2466 makes a failed resume fall back to a full reconnect with
  backoff, but `TryResumeAsync` still consumes `RESUMED` without forwarding it (`SessionResumedEventArgs` is raised only
  from a `RESUMED` dispatch), and nothing raises `SocketClosedEventArgs` or `ZombiedEventArgs`.
- **To do:** report.

### DSP-3 A timeout on a route's first request leaves the route stuck · suspected, not reproduced

- **Read in the source (2026-11-15):** `Net/Rest/RateLimitStrategy.cs`, `ExecuteCore`. For a route it hasn't seen,
  it stores `"pending"` with `routeHashes.TryAdd(route, "pending")`, then awaits the request **without a
  try/catch**. The cleanup that follows (`globalBucket.CompleteReservation()`, `UpdateRateLimitBuckets`,
  `routeHashes.Remove(route, out _)`) is skipped when the request throws. The known-route path does have a
  `catch (Exception e)` that cancels the reservations.
- **Effect, if right:** every later request on that route takes the `hash == "pending"` branch and gets a
  synthesized pre-emptive rate limit, which DSharpPlus's own retry (unlimited attempts, about 2.5 s apart) runs
  again. `CleanAsync` only removes routes whose value is a known bucket, and `"pending"` never is, so this lasts until
  restart.
- **Tested (2026-11-16):** not reproduced. `DSharpPlusTimeoutInvestigation.AfterTheRoutesFirstPostTimesOut_…` times
  out the first POST on a channel's messages route, on a fresh bot each run, then posts again: the next post went
  through within 10 s in 150 of 150 runs (5 passes of 30). Either a path not read here clears the entry, or the fake's
  timeout (a `TaskCanceledException` from the handler) doesn't reach this branch the way a real HttpClient timeout
  would. Worth a look when reading the source again, but low priority.

### DSP-4 A guild's cached channels have no client reference for a moment at startup · confirmed

- **Seen:** `NullReferenceException` posting to a channel, from either of two stacks:
  ```
  at DSharpPlus.Entities.DiscordChannel.get_Guild()
  at DSharpPlus.Net.DiscordRestApiClient.PopulateMessage(TransportUser author, DiscordMessage ret)
  at DSharpPlus.Net.DiscordRestApiClient.PrepareMessage(JToken msgRaw)
  at DSharpPlus.Net.DiscordRestApiClient.CreateMessageAsync(...)
  at DSharpPlus.Entities.DiscordChannel.SendMessageAsync(String content)
  ```
  or with `DiscordChannel.SendMessageAsync(String content)` as the top frame.
- **Cause (2026-11-16, `DSharpPlusTimeoutInvestigation`):** the channel is DSharpPlus's own cached object from
  `GUILD_CREATE` (`GetChannelAsync` returned the same instance as `guild.Channels`), and at that moment its `Discord`
  property is null. Three seconds later the same object has its client and a post goes through, and other cached
  channels are fine. So the guild's channels are in the cache before the `GUILD_CREATE` handling has given them their
  client. `DiscordChannel.Guild` is
  `this.GuildId.HasValue && this.Discord.Guilds.TryGetValue(...) ? guild : null`, which dereferences `Discord` with
  no check, and `PopulateMessage` calls it on the cached channel (`client.InternalGetCachedChannel(ret.ChannelId)`)
  after the POST has already succeeded. So in the first stack the message **was posted** and only the response's
  parsing failed.
- **When:** only the first bot started in a test process: run 1 failed in 9 of the 10 passes that warmed the route,
  and no later run ever did. That is when
  JIT compilation makes the window widest. Production is always a first start, so a post in the first moments after
  connecting can hit it. Not checked against real Discord.
- **This is KI-54.** The timeout in KI-54's reproduction was a coincidence of timing, not the cause.
- **Grimoire:** contained at the Discord edge (spec 1.4): a `NullReferenceException` thrown inside DSharpPlus is
  `Unavailable`, not retried. Not retrying a send is right here, since the first stack means the post went through.
  The publisher logs the lost log; a command gets the generic reply.
- **To report:** set each channel's `Discord` (and any other back-references) before adding the guild's channels to
  the cache; or make `DiscordChannel.Guild` null-safe (`this.Discord?.Guilds…`); and don't fail a message create
  that succeeded because the reply couldn't be enriched.

### DSP-5 A timed-out POST may be sent twice · not a bug

- **Read in the source:** `RestClient`'s retry pipeline has `MaxRetryAttempts = int.MaxValue`, with a 2.5 s fallback
  delay for anything other than a rate limit. Which exceptions it handles depends on Polly's default `ShouldHandle`.
- **Tested (2026-11-16):** one POST per timed-out send, in all 150 runs of each timeout case. DSharpPlus doesn't
  resend a POST whose request timed out (a `TaskCanceledException` with an inner `TimeoutException`, as HttpClient
  raises it).

### DSP-6 A resilience context and a token source leak on a failed request · suspected

- **Read in the source:** in `RestClient.ExecuteRequestAsync`, `ResilienceContextPool.Shared.Return(context)` runs
  only on the success path, so a thrown exception never returns the context to the pool. The method's
  `CancellationTokenSource` is never disposed.
- **Effect:** a small allocation per failed request. Probably harmless at Grimoire's volume.
- **To report:** move both into the `finally`.

### DSP-7 401 and 403 throw the same exception · not a bug

- **Read in the source:** `ExecuteRequestAsync` maps `Unauthorized` and `Forbidden` both to `UnauthorizedException`.
- **Checked by the owner (2026-11-15):** the exception keeps the response's `HttpStatusCode`, so a caller can tell a
  bad token (401) from a missing permission (403). Nothing to report.
- **Grimoire:** `DiscordErrors.Classify` branches on that status, then on the JSON code (spec 1.4, section 3.5).

### DSP-8 A message-delete audit entry's `Target` was the moderator · fixed upstream

- **Seen (nightly-02611):** the entry's `Target` was built from the responsible user's id, so "Deleted By" never
  matched. It regressed in PR #1612, which closed #1569.
- **Fixed** upstream in nightly-02614, which Grimoire uses (KI-39).

### DSP-9 Disposing a client whose connect failed throws, and the process dies · suspected, reproduced

- **Seen (spec 2.4's rehearsal, 2026-11-20):** started with an invalid token, the bot applies its migrations, then
  `DiscordClient.ConnectAsync` fails as expected (`UnauthorizedException` from `BaseDiscordClient.InitializeAsync`,
  `GET /users/@me`). While the host disposes its services, DSharpPlus throws twice:
    - `NullReferenceException` in `GatewayClient.TerminateCurrentFrameAsync`, from `GatewayClient.DisconnectAsync` ←
      `SingleShardOrchestrator.StopAsync` ← `DiscordClient.DisconnectAsync` ← `DiscordClient.Dispose`;
    - `NullReferenceException` in `TransportService.Dispose`.

  The two come out of the host's `DisposeAsync` as an `AggregateException`, unhandled in `Program.Main`, and the
  container exits with **139**. The same happens on .NET 10 (the image from 4f936fa) and on .NET 11 with and without
  runtime async, so it isn't the platform.
- **Where (from the stack, not yet read in the source):** both look like disposal paths that assume the gateway
  connected: a current frame and a transport socket that a failed `ConnectAsync` never created.
- **Reproduce:** run the bot's image with `token=<anything invalid>` against a migrated database. Every run, so far.
- **Re-checked on 02624 (spec 4.3, 2026-12-21):** still reproduced, exit 139, with the first exception changed: #2466
  made `TerminateCurrentFrameAsync` throw `GatewayConnectionException` ("Stated disconnection reason: UserRequested")
  when not connected, in place of the `NullReferenceException`; the second is still the `NullReferenceException` in
  `TransportService.Dispose` (through `TimedTransport.Dispose`). Read in the source: `TransportService.socket` is
  created only in `ConnectAsync`, and `Dispose` calls `this.socket.Dispose()` unchecked. The first half is the same
  check as DSP-18.
- **Grimoire side:** none needed now. A bad token on App Platform crash-loops either way, and the first deploy's
  runbook watches for the migration log line before the connect. The rehearsal relies on the connect failing after
  the migrations (spec 2.4, section 2.3.2), which this doesn't change.

### DSP-10 `DiscordMember.Hierarchy` throws when none of the member's roles is cached · confirmed

- **Seen (spec 3.5b, 2026-11-23):** `/Warn` by a member whose only role was missing from the bot's guild cache
  failed as a defect, `InvalidOperationException: Sequence contains no elements`, from `DiscordMember.get_Hierarchy`
  inside `MemberSnapshot.From`. The harness test `ChannelPermissionTests.Warn_ByAMemberWithOnlyManageMessages_IsAllowed`
  hits it: `FakeGuild.AddRole` adds the role to the fake REST guild without a `GUILD_ROLE_CREATE`, so the cache never
  has it. In production the same happens whenever a member holds a role the cache lacks (a role event lost or not yet
  processed).
- **Where:** `DSharpPlus/Entities/Guild/DiscordMember.cs`. `Hierarchy` is
  `this.IsOwner ? int.MaxValue : this.RoleIds.Count == 0 ? 0 : this.Roles.Max(x => x.Position)`, and `Roles` drops
  the ids `Guild.Roles` doesn't hold (`.Where(x => x != null)`). The guard checks `RoleIds`, but `Max` runs over
  `Roles`, which can be empty when `RoleIds` isn't.
- **Verified:** 2026-11-23, by reading the source at 6d4bff4d and the stack above.
- **Grimoire side:** `MemberSnapshot.From` computes the position itself, with the same rule and `DefaultIfEmpty(0)`.
  Unported code still reads `CurrentMember.Hierarchy` (`/Rewards Add`, `/Mutes Set`, the diagnostics snapshot); each
  moves to the snapshot when ported (3.16, 3.18, 3.8).
- **To report:** guard on `Roles` (or use `DefaultIfEmpty`) instead of `RoleIds.Count`.

### DSP-11 The slash command map is static, shared by every client in a process · confirmed

- **Read in the source (6d4bff4d):** `SlashCommandProcessor.Registration.cs` holds `applicationCommandMapping`,
  `globalApplicationCommands` and `guildsApplicationCommands` in `static` fields. Each processor's registration
  replaces `applicationCommandMapping` with its own commands, and `AddGlobalApplicationCommands` and
  `AddGuildApplicationCommands` add to process-wide lists.
- **Seen (2026-12-13):** with the integration test collections running side by side, a bot that added a test-only
  command (`ModuleGateTests`' `gate_probe`) got `CommandNotFound` for it once another bot in the process had
  registered after it. Commands both bots have still resolve, because the fake gives a command the same id in every
  host.
- **Grimoire:** production runs one client per process, so it isn't affected. The tests whose bot adds commands run
  in the `Serial` collection.
- **To report:** keep the map and the lists per processor instance.

### DSP-12 A new session's READY doesn't drop servers it doesn't list · suspected, read in the source

- **Read in the source (6d4bff4d):** `DiscordClient`'s READY handling adds each server READY lists to `Guilds` as an
  unavailable stub; nothing removes a cached server READY doesn't list. The guild cache is cleared only in the
  constructor, and a server leaves it only through `GUILD_DELETE` without `unavailable`. A server the bot was
  removed from while the gateway was disconnected (an identify after the session was lost) stays in `Guilds` until
  the process restarts.
- **Not reproduced:** it needs a removal while disconnected and a fresh session, not a resume.
- **Grimoire:** `JoinedGuilds` is treated as "probably joined". The settings scan asks Discord before writing
  (`ConfirmJoined`), and a stranded mute or lock expires only after a lookup answers Unknown Guild (spec 3.8d).
- **To report:** on READY of a new session, drop cached servers READY doesn't list (or fire a delete for them).

### DSP-13 Two context checks read the guild and the bot from the cache · suspected, read in the source

- **Read in the source (6d4bff4d):** `RequireGuildCheck.ExecuteCheckAsync` refuses when `context.Guild` is `null`,
  and a slash command's guild is `DiscordInteraction.Guild`, a cache read (`InternalGetCachedGuild(this.GuildId)`).
  So a guild command run while its server isn't cached is refused with "This command must be executed in a guild.",
  which is wrong: the interaction carries `guild_id`. `RequirePermissionsCheck`, for a text command, calls
  `context.Guild!.CurrentMember.PermissionsIn(…)`, and `CurrentMember` is a `TryGetValue` on the member cache that
  returns `null`, so a text command checked for the bot's permissions throws `NullReferenceException` when the bot's
  member isn't cached. (Its slash form reads `Interaction.AppPermissions`, from the payload, and is fine.)
- **Not reproduced:** both need a cache miss on the server or the bot, which the gateway normally fills.
- **Grimoire:** spec 3.5d moved our own reads of the server and the bot to `GetGuildAsync` and `GetMemberAsync`
  (cache first), so a miss there no longer crashes a ported command. These two checks run before our code and stay
  as they are. No KI: no test fails.
- **To report:** `RequireGuild` could test `GuildId` instead of `Guild`; the text form of `RequirePermissions` could
  fetch the bot with `GetMemberAsync`, or refuse with its own message when `CurrentMember` is `null`.

### DSP-14 `GetAuditLogsAsync` with a limit asks again after a short page · suspected, read in the source

- **Read in the source (6d4bff4d):** `DiscordGuild.GetAuditLogsAsync(limit, …)` stops on a short page only when
  `limit` is null. With a limit, it requests again with `before` set to the last entry until it has `limit` entries
  or a page comes back empty. A guild with fewer entries of that type than the limit costs two requests for every
  read: the second answers nothing.
- **Seen in the harness:** the fake REST ignored `before`, so a limit of 10 read the same entry ten times. The fake now
  honours `before`, and `LiveDiscordIO.RecentDeletes` drops repeated ids, which a real page can't produce.
- **Grimoire:** the delete log reads at most ten entries per delete (spec 3.10), so a small server pays the second
  request on every attributed delete. It counts against the audit-log rate limit, not against correctness.
- **To report:** stop when a page is shorter than requested, whatever the limit.

### DSP-15 Answering with a modal leaves `ResponseState` unacknowledged · suspected, read in the source

- **Read in the source (6d4bff4d, still so at 1998c2f3):** `DiscordInteraction.CreateResponseAsync(type,
  DiscordModalBuilder)` checks that the interaction is unacknowledged but, unlike the overload that takes a
  `DiscordInteractionResponseBuilder`, never sets `ResponseState`. After a modal, the interaction still reads
  `Unacknowledged`, so a second response isn't refused locally and Discord answers it with an error, and
  `GetFollowupMessageAsync`/`EditFollowupMessageAsync` refuse as if nothing had been sent.
- **Grimoire:** sends nothing after a modal (`LiveCommandIO.Open`, `LiveInteractionIO.Answer`): a modal is the whole
  answer, and the modal's submit is a new interaction. `LiveInteractionIO.Refuse` reads `ResponseState` to choose an
  initial response or a follow-up, which only runs when no answer was sent.
- **To report:** set `ResponseState` to `Replied` in the modal overload, as the other overload does.

### DSP-16 Reaction events don't expose `burst` · suspected, read in the source

- **Read in the source (6d4bff4d):** Discord's `MESSAGE_REACTION_ADD` and `MESSAGE_REACTION_REMOVE` payloads carry
  `burst` (a super reaction) and `burst_colors`, but nothing in DSharpPlus reads them: no event args property, and no
  match for `burst` anywhere in the library. A super reaction and a normal one with the same emoji can't be told apart.
- **Grimoire:** records a reaction by message, user and emoji, so a member's super reaction and normal reaction with
  the same emoji are one row; removing either marks it removed. Accepted (spec 3.12, OQ-7): the reaction logs name the
  emoji, never the kind.
- **To report:** add `IsBurst` to `MessageReactionAddedEventArgs` and `MessageReactionRemovedEventArgs`, read from the
  payload's `burst`.

### DSP-17 With no READY on the first connect, the heartbeat loop throws instead of reconnecting · suspected, read in the source

- **Read in the source (95ac2634, from #2466):** `GatewayClient.HeartbeatAsync` starts after HELLO, before READY. When
  `!this.IsConnected && this.heartbeatsSinceAttemptingToConnect++ > this.options.HeartbeatsBeforeReadyThreshold`, it
  logs "Discord failed to send READY, reconnecting." and calls
  `TerminateCurrentFrameAsync(GatewayDisconnectReason.NoSessionEstablished)`. That method now starts with
  `if (!this.IsConnected)` and throws (`GatewayConnectionException`, internal). The loop's `catch (Exception e)` calls
  `TerminateCurrentFrameAsync(InternalError, exception: e)`, which rethrows `e` out of the heartbeat task, which no
  one awaits (`_ = HeartbeatAsync(…)`). So nothing reconnects, and the shard waits without a session.
- **When:** only on the first connect of a client: `IsConnected` becomes true at READY and stays true through a
  resume or reconnect, so a later connect never takes this branch.
- **Not reproduced:** needs Discord to send HELLO and acknowledge heartbeats but never send READY.
- **Grimoire:** no containment. HELLO and heartbeat acknowledgements are frames, so `TimedTransport` sees the gateway
  as alive and nothing alerts; the startup log has DSharpPlus's "Discord failed to send READY" warning. A restart
  recovers.
- **To report:** reconnect from the heartbeat loop (as the zombie branch does with `ResumeOrReconnectAsync`) instead
  of terminating while not connected.

### DSP-18 A second `DisconnectAsync` throws, so disposing a client after a disconnect throws · confirmed

- **Seen (spec 4.3, 2026-12-21):** on 02624, 1094 of 1464 integration tests failed in their teardown:
  ```
  DSharpPlus.Net.Gateway.GatewayConnectionException : The gateway encountered a fatal error while attempting to
  connect or following a similar procedure. Stated disconnection reason: UserRequested, stated close code: .
    at DSharpPlus.Net.Gateway.GatewayClient.TerminateCurrentFrameAsync(...)
    at DSharpPlus.Net.Gateway.GatewayClient.DisconnectAsync()
    at DSharpPlus.Clients.SingleShardOrchestrator.StopAsync()
    at DSharpPlus.DiscordClient.DisconnectAsync()
    at DSharpPlus.DiscordClient.Dispose()
    at Microsoft.Extensions.DependencyInjection.ServiceLookup.ServiceProviderEngineScope.DisposeAsync()
  ```
- **Cause:** #2466 made `GatewayClient.TerminateCurrentFrameAsync` throw when `IsConnected` is false; before, it could
  run any number of times ("only the first TrySetResult will succeed"). The first `DisconnectAsync` sets
  `IsConnected` to false, so a second one throws. `DiscordClient.Dispose` always calls `DisconnectAsync`, so any
  client disconnected before it's disposed throws on dispose, and a host that stops the client in a hosted service
  and then disposes the container fails every shutdown with an `AggregateException`.
- **Reproduce:** `await client.ConnectAsync(); await client.DisconnectAsync(); client.Dispose();`.
- **Grimoire:** `DiscordStartService.StopAsync` doesn't disconnect; the container's `Dispose` makes the only
  disconnect (spec 4.3, OQ-3; `docs/code-notes.md`). Restore the disconnect in `StopAsync` on a nightly that fixes
  this.
- **To report or fix:** throw only while connecting, not for `UserRequested`; or return from
  `GatewayClient.DisconnectAsync` when not connected.
