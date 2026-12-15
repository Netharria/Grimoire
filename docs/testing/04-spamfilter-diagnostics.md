# 04 - Spam Filter and Diagnostics

Scope: the spam filter (`SpamEvents`, `SpamTrackerModule`), `/SpamFilter` (Override, View), `/Diagnostics` (Check,
Ignore Add/Remove/View, Fix), and `/Mutes Create`, which runs Fix. Area 02 (MOD-79, MOD-82 to 87) covers the
writes; this doc covers what Fix reports.

Source: `Grimoire/Features/Moderation/SpamFilter/`, `Grimoire/Features/Moderation/Diagnostics/`,
`Grimoire/Features/Moderation/Mute/Commands/MuteAdminCommands*.cs`,
`Grimoire.Settings/Services/SettingsModule.Moderation.{SpamFilterOverrides,DiagnosticsIgnores,Mutes}.cs`,
`Grimoire/Structs/PermissionValues.cs`.

Do the standard preflight from `00-environment.md` first. Also:

- `/GeneralSettings ModLogChannel` set to `#modlog`.
- Moderation and AntiSpam modules enabled (`/Modules Set`).
- A mute role `@Muted` configured with `/Mutes Create` or `/Mutes Set`, and `/Diagnostics Fix` run once.
- Reset the DB first, so `user1` and `mod` have no mute sins from the last 24 hours. Spam mutes get longer with each
  mute sin in that window.
- "Sins" are in `GrimoireDbContext`. `Mutes`, `SpamFilterOverrides` and `DiagnosticsIgnoredItems` are in
  `GrimoireSettingsDbContext`. Table names assume EF defaults.

---

## A. The spam filter (`CatchSpam`, a step of the message pipeline)

Gates: runs on every new message in a guild. It skips bots (this includes PluralKit's webhook messages), the guild
owner, and any member with Manage Channels at guild level (so `admin` is skipped, but `mod` is not). It does nothing
unless AntiSpam is on. It also does nothing when there is no effective mute role: Moderation off, or no mute role set.
In that case the spam is not deleted or logged either.

Channel overrides are checked from the message's channel up through its parents (thread, then channel, then category).
The first Always stops the walk and filters. The first Never turns the filter off. Inherit, or no row, moves up. With
no override anywhere, the channel is filtered.

Scoring, per member per guild, kept in memory for 30 minutes: each message adds 10 points, plus 4.15 if it has any
attachments (however many), 4.15 per embed, 0.00625 per character, 0.714 per line break, 2.5 per user or role
mention, and 10 if it is the same text as the member's last message. Points decay at 2 per second. Over 60 points is
spam. The points then reset to 0, so one burst gives one mute (KI-53).

On spam (since migration 3.7, spec `docs/langext-migration/specs/3.7-spam-filter.md`): the bot checks that the mute role
exists and that it can give it, then saves the Mute sin (System actor, reason "Auto mod: Spam detected.") and a Pending
mute with no moderator (the System) in one transaction, then grants the role (the mute goes Active), then DMs the
member, then posts `/Mute`'s embed to the mod log, then deletes the triggering message, telling the delete log first.
The mute lasts 2^n minutes, where n is the number of the member's Mute sins in the last 24 hours that are still Active
(pardoned ones don't count; manual ones do), up to one day. A member who already has a mute in force gets no second
mute: the spam is deleted and the mod log told why. With Moderation off, or no mute role, the spam is deleted and the
mod log says nobody was muted. System messages ("X pinned a message") are never scored.

Spam recipe: send the same short message ("buy cheap gold now") 5 times, each within about a second of the last.
Four quick repeats is just over the threshold.

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| SPAM-01 | Preflight done | `user1` spams in `#general` **[auto]** `SpamFilterTests.Spam_MutesTheSpammer_DeletesTheMessage_AndLogs` | `user1` gets `@Muted` (audit log reason "Auto mod: Spam detected."). The message that tripped the filter is deleted; earlier ones stay. DM: author "Muted", "You have been muted in **Test-A** for 1 Minute by the spam filter: you sent too many messages too quickly." | One `Sins` row: Mute, System actor, reason "Auto mod: Spam detected.". One `Settings."Mutes"` row, Active: `ModeratorId` NULL (the System), `EndTime` about now + 1 min. `#modlog` red embed, author "Mute": User, Sin Id `**n**`, Length "1 Minute", Notified "By DM", Channel `#general`, Reason "Auto mod: Spam detected." (no Moderator field) |
| SPAM-02 | SPAM-01 done | Keep sending fast for a few more seconds during the same burst | Still only one mute | Still one sin and one `MuteAdded` row (KI-53) |
| SPAM-03 | SPAM-01 done; wait for the mute to expire (about 1 min plus the 5 s tick) | `user1` spams again **[auto]** `SpamEventsTests.RepeatedSpam_DoublesTheMuteEachTime` | Muted for 2 minutes. Mod log Length "2 Minutes" | Second Mute sin; `EndTime` about now + 2 min |
| SPAM-04 | SPAM-03 done and expired | Spam a third time **[auto]** `SpamEventsTests.RepeatedSpam_DoublesTheMuteEachTime` | Length "4 Minutes" | Third sin |
| SPAM-05 | `user1` was muted with `/Mute` an hour ago, then unmuted | `user1` spams **[auto]** `SpamEventsTests.AManualMuteEarlierToday_DoublesTheSpamMute` | Length "2 Minutes": manual mutes count toward the escalation (spec 3.7, OQ-2) | none extra |
| SPAM-06 | A spam mute sin pardoned with `/Pardon` | Spam again within 24 h **[auto]** `SpamEventsTests.APardonedSpamMute_DoesNotDoubleTheNext` | Length "1 Minute": a pardoned mute no longer counts (DD-1, KI-63) | none extra |
| SPAM-07 | none | `user1` sends "hello", waits 5 s, sends "how is everyone" **[auto]** `SpamFilterTests.OrdinaryMessages_AreNotFiltered` | Nothing happens | No sin |
| SPAM-08 | none | `user1` sends two messages with 10 images each, quickly **[auto]** `SpamFilterTests.ImagesSharedTogether_AreNotSpam` | Not spam (about 28 points) | No sin |
| SPAM-09 | none | `user1` sends 3 quick different messages that each mention 6 users **[auto]** `SpamEventsTests.MessagesFullOfMentions_AreSpamOnTheThird` | Spam on the third (each is about 25 points) | One Mute sin |
| SPAM-10 | none | `user1` sends 7 different one-word messages within about one second **[auto]** `SpamEventsTests.SevenQuickOneWordMessages_AreSpamOnTheSeventh` | Spam on the 7th (6 x 10 = 60 is not over the threshold) | One Mute sin |
| SPAM-11 | none | `user1` sends a 40-line message, then repeats it at once **[auto]** `SpamEventsTests.ALongMessageRepeated_IsSpamOnTheSecondCopy` | Spam on the second copy (about 39 points, then about 49) | One Mute sin |
| SPAM-12 | none | `admin` spams; then `owner` spams **[auto]** `SpamFilterTests.Staff_AreNeverFiltered` | Nothing happens | No sin |
| SPAM-13 | `mod` has no Manage Channels | `mod` spams **[auto]** `SpamEventsTests.MembersWithoutManageChannels_AreFiltered("mod")` | `mod` is muted like `user1`. Only guild-level Manage Channels exempts | Mute sin for `mod` |
| SPAM-14 | Give `user1` a Manage Channels allow overwrite on `#spam` only | `user1` spams in `#spam` | Muted: a channel-level Manage Channels does not exempt | Mute sin. **[auto]** `ChannelPermissionTests.Spam_ByAMemberWithManageChannelsOnlyInTheChannel_IsStillMuted` |
| SPAM-15 | AntiSpam disabled **[auto]** `SpamFilterTests.Spam_WithAntiSpamDisabled_IsIgnored` | `user1` spams | Nothing happens | No sin |
| SPAM-16 | Moderation disabled, AntiSpam on **[auto]** `SpamFilterTests.WithoutAMuteRole_TheSpamIsDeleted_AndTheModLogSaysWhy("moderation off")` | `user1` spams | Not muted. The spam is deleted, and `#modlog` gets a yellow line: "Deleted spam from @user1 in #general. Nobody was muted: the Moderation module is off." (KI-107) | No sin |
| SPAM-17 | No mute role set **[auto]** `SpamFilterTests.WithoutAMuteRole_TheSpamIsDeleted_AndTheModLogSaysWhy("no mute role")` | `user1` spams | As SPAM-16, ending "no mute role is set. Use `/Mutes Create` or `/Mutes Set`." | No sin |
| SPAM-18 | `#general` override Never **[auto]** `SpamFilterTests.NeverOverride_TurnsTheFilterOff("channel")` | `user1` spams in `#general` | Nothing happens | No sin |
| SPAM-19 | Forum override Never **[auto]** `SpamFilterTests.NeverOverride_TurnsTheFilterOff("parent")` | `user1` spams in a post in that forum | Nothing happens | No sin |
| SPAM-20 | `#general`'s category set to Never | `user1` spams in `#general` **[auto]** `SpamEventsTests.Overrides_AreInheritedFromTheNearestSetting("SPAM-20")` | Nothing happens | No sin |
| SPAM-21 | Category Never, `#general` Always | `user1` spams in `#general` **[auto]** `SpamEventsTests.Overrides_AreInheritedFromTheNearestSetting("SPAM-21")` | Muted: the nearer Always wins | Mute sin |
| SPAM-22 | Category Never, `#general` Inherit | `user1` spams in `#general` **[auto]** `SpamEventsTests.Overrides_AreInheritedFromTheNearestSetting("SPAM-22")` | Nothing happens: Inherit follows the category | No sin |
| SPAM-23 | `#general` Never; a thread in `#general` set to Always | `user1` spams in the thread **[auto]** `SpamEventsTests.Overrides_AreInheritedFromTheNearestSetting("SPAM-23")` | Muted | Mute sin |
| SPAM-24 | none | `user1` spams in a voice channel's text chat **[auto]** `SpamEventsTests.SpamInAVoiceChannelsChat_IsFiltered` | Muted (voice chat is filtered like any channel) | Mute sin |
| SPAM-25 | Bot lacks Manage Messages in `#general` **[auto]** `SpamFilterTests.Spam_WhoseMessageCannotBeDeleted_IsStillLoggedAndTold` | `user1` spams | Muted, logged and DMed; the message stays, and `#modlog` gets a "Setup problem" (at most once a day): "I caught spam in #general but could not delete it." (spec 3.7, UX 5) | Sin and mute rows; `#modlog` embed |
| SPAM-26 | `user1` has DMs closed | `user1` spams **[auto]** `SpamEventsTests.SpamFromAMemberWithClosedDms_IsStillMuted_AndTheModLogTold` | Muted. The mod log embed's Notified field says "No: their DMs are closed" (KI-16; spec 3.7, UX 6) | Sin, mute row, `#modlog` embed |
| SPAM-27 | Remove Manage Roles from the bot | `user1` spams **[auto]** `SpamEventsTests.WhenTheMuteRoleCannotBeGiven_NothingIsRecorded("SPAM-27")` | Fixed (KI-55; spec 3.7): the bot sees it lacks Manage Roles before recording anything, so nothing is recorded, the spam is deleted, and `#modlog` gets a "Setup problem" naming the missing permission (at most once a day) | No Mute sin, no `MuteAdded` row |
| SPAM-28 | Drag `@Muted` above the bot's role | `user1` spams **[auto]** `SpamEventsTests.WhenTheMuteRoleCannotBeGiven_NothingIsRecorded("SPAM-28")` | Same as SPAM-27 (the role is at or above the bot, checked before anything is recorded) | As SPAM-27 |
| SPAM-29 | Delete `@Muted` in Discord while Moderation is off, so the setting still names it (with Moderation on, the deletion clears the setting, spec 3.8c) | `user1` spams **[auto]** `SpamEventsTests.WhenTheMuteRoleCannotBeGiven_NothingIsRecorded("SPAM-29")` | Fixed (KI-55): nothing recorded, the spam is deleted, and `#modlog` gets a "Setup problem" saying the mute role is missing | No Mute sin, no `MuteAdded` row |
| SPAM-30 | `higher` has no Manage Channels | `higher` spams **[auto]** `SpamEventsTests.MembersWithoutManageChannels_AreFiltered("higher")` | Muted like anyone: there is no rank check, and Discord only checks that `@Muted` is below the bot. If Discord refuses the grant, it behaves as SPAM-27; record which | Mute sin |
| SPAM-31 | `pk` account (optional) | `pk` sends 5 quick proxied messages | The proxied (webhook) copies are never counted. The originals are counted; if PluralKit deletes them first, the delete fails quietly as in SPAM-25 | Mute sin if the originals trip it. **[auto]** `PluralKitAcrossFeaturesTests.SpamThroughProxies_MutesTheMember_AndLeavesTheProxies` |
| SPAM-32 | `user1` built up 50 points in Test-A | `user1` sends 2 quick messages in Test-B **[auto]** `SpamEventsTests.Points_AreKeptPerGuild` | Not spam in Test-B: points are per guild | No Test-B sin |
| SPAM-33 | `user1` built up 50 points | Restart the bot, then send 2 quick messages **[auto]** `SpamEventsTests.Points_AreForgottenOnRestart` | Not spam: points live in memory only | No sin |
| SPAM-34 | `user1` is muted, but `#leaky` has an allow Send Messages overwrite for a role `user1` holds | `user1` spams in `#leaky` **[auto]** `SpamEventsTests.SpamWhileStillMuted_IsDeleted_AndTheModLogToldTheMuteLeaks` | Not muted again, so the first mute isn't cut short (spec 3.7, OQ-1). The spam is deleted, and `#modlog` gets a yellow line: "Deleted spam from @user1 in #leaky. They're already muted until <time>, but the mute role doesn't stop them posting there. Check the channel's permissions, or run `/Mutes Refresh`." (If the first mute is still Pending, the line says it isn't in force yet instead.) | Still one Mute sin and one mute row |
| SPAM-35 | none | `user1` pins 8 messages quickly (or 8 members join) **[auto]** `SpamFilterTests.SystemMessages_AreNotScored` | Nothing happens: system messages aren't scored (Q14b, defect 15) | No sin |
| SPAM-36 | Message log on, delete log set | `user1` spams **[auto]** `SpamFilterTests.TheSpamsDelete_IsLoggedWithTheBotAsTheDeleter` | The delete log names the bot as the deleter, "(spam)", with no audit-log read (Q15) | Deleted-by-moderator history row with the bot |
| SPAM-36a | Leveling and Commands on, a custom command `hello` | `user1` spams, the last message being `!hello` **[auto]** `HandleMessageTests.Spam_IsLoggedThenCaught_AndEarnsNothing` (unit) | The message that tips the score is deleted and `hello` doesn't answer it (spec 3.9, OQ-2). Earlier messages of the burst earn and answer as usual | No Earned row for the spam message |

Automated in `Grimoire.IntegrationTests/Moderation/SpamFilterTests.cs` (SPAM-01, 02, 07, 08, 12, 15 to 19, 25, 35, 36) and
`SpamEventsTests.cs` (SPAM-03 to 06, 09 to 11, 13, 20 to 24, 26 to 30, 32 to 34). Since migration 3.7 the scoring cases
(SPAM-07 to 11, KI-53), the escalation (SPAM-03 to 06) and every outcome are also unit tests, in
`Grimoire.UnitTests/Features/Moderation/SpamFilter/`.
SPAM-14 needs channel-resolved permissions (H-13). SPAM-31 (PluralKit) is not automated here.

## B. `/SpamFilter Override option [channel]`

Gates: Manage Guild is not needed. The command needs Manage Channels, checked by the bot (`RequireUserGuildPermissions`;
the owner and Administrators pass). Everyone sees the command. It has no `RequireGuild` and no module check: it works
with AntiSpam and Moderation both off. Outside a guild the permission check replies "This command can only be used in a
server.". `channel` defaults to the current channel and takes any channel type, including categories and threads. The
reply is public and purple. Nothing is posted to the mod log. Setting the value a channel already has replies the
same as a change. Overrides are entries in the guild's `SpamFilterOverrides` document in `Settings."GuildSettings"`
(spec 2.5); "row" below means a channel's entry in the latest version. Inherit removes the entry.

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| SPAM-40 | none | `admin` runs `/SpamFilter Override option:Never channel:#general` **[auto]** `SpamFilterTests.Override_StoresTheSetting_AndViewListsIt` and `SpamFilterOverrideTests.Override_PostsToTheModLog` | "Will now never filter spam messages from #general and its sub channels/threads." | `SpamFilterOverrides` row NeverFilter, `SetBy` admin. `#modlog`: "@admin set the spam filter override of #general to Never." (KI-60) |
| SPAM-41 | none | `option:Always channel:<forum>` **[auto]** same test | "Will now always filter spam messages from #forum and its sub channels/threads." | Row AlwaysFilter |
| SPAM-42 | SPAM-40 done | `option:Inherit channel:#general` **[auto]** `SpamFilterTests.Override_Inherit_ClearsTheOverrideAndSaysSo` | "#general and its sub channels/threads will now follow the parent channel's spam filter setting." (KI-37) | New row Inherit; `/SpamFilter View` no longer lists `#general` |
| SPAM-43 | none | `option:Never` with no channel, run in `#spam` **[auto]** `SpamFilterOverrideTests.Override_WithNoChannel_IsForTheCurrentChannel` | Reply names `#spam` | Row for `#spam` |
| SPAM-44 | none | `option:Never channel:<a thread>` **[auto]** `SpamFilterTests.Override_OfAThread_IsAccepted` | "Will now never filter spam messages from <thread> and its sub channels/threads." | Row for the thread |
| SPAM-45 | none | `option:Never channel:<a category>` **[auto]** `SpamFilterOverrideTests.Override_OfACategory_IsAccepted` | Accepted; the channels under it stop being filtered (SPAM-20) | Row for the category |
| SPAM-46 | `#general` already Never | `option:Never channel:#general` again **[auto]** `SpamFilterOverrideTests.Override_ToTheValueItAlreadyHas_RepliesTheSame_AndStoresNoNewRow` | The same "Will now never filter..." reply | No new row |
| SPAM-47 | No override on `#spam` | `option:Inherit channel:#spam` **[auto]** `SpamFilterOverrideTests.Override_Inherit_OnAChannelWithNoOverride_StoresNoRow` | The Inherit reply | No new version (already Inherit) |
| SPAM-48 | none | `mod` (no Manage Channels) runs it **[auto]** `SpamFilterTests.SpamFilter_NeedsManageChannels("override")` | "You do not have the required permissions to use this command." | No row |
| SPAM-49 | A member with Manage Channels but not Manage Guild | Runs it **[auto]** `SpamFilterOverrideTests.Override_ByAMemberWithManageChannelsOnly_IsAllowed` | Allowed | Row saved |
| SPAM-50 | AntiSpam disabled | `admin` runs `option:Never` **[auto]** `SpamFilterOverrideTests.Override_WithAntiSpamDisabled_IsRefused` | "This module is disabled in this server." (fixed, KI-60) | No row |
| SPAM-51 | Settings DB unreachable **[auto]** `SettingSaveFailureTests.ASettingThatCannotBeSaved_IsReportedPrivately_AndNotLogged("spam_filter override")` | Run it | Ephemeral red "Could not save the spam filter override." | No row |
| SPAM-52 | none | Text command `!spamfilter override Never <id of a Test-B channel>` in Test-A | Yellow "That channel does not exist in this server." if the id converts; otherwise an argument error. Slash commands can't pick another guild's channel | No row |
| SPAM-53 | Bot can't see `#private` | `admin` overrides `#private` **[auto]** `SpamFilterOverrideTests.Override_OfAChannelTheBotCannotSee_IsAccepted` | Accepted: the command makes no Discord call for the channel | Row saved |
| SPAM-54 | Override set in Test-A | `/SpamFilter View` in Test-B **[auto]** `SpamFilterOverrideTests.View_InAnotherGuild_DoesNotListThisGuildsOverrides` | Test-B does not list it | none |

Automated in `Grimoire.IntegrationTests/Moderation/SpamFilterTests.cs`,
`Grimoire.IntegrationTests/Moderation/SpamFilterOverrideTests.cs` and
`Grimoire.IntegrationTests/Shared/SettingSaveFailureTests.cs`.

## C. `/SpamFilter View`

Gates: as Override. Lists the latest override per channel, skipping Inherit and channels that no longer exist. Each
line is "#channel - Always Filter" or "#channel - Never Filter". A long list is paged with buttons for the invoker.
The reply is public.

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| SPAM-60 | `#general` Never, forum Always | `admin` runs `/SpamFilter View` **[auto]** `SpamFilterTests.Override_StoresTheSetting_AndViewListsIt` | Purple embed, author "Spam Filter Override Settings", lines "#general - Never Filter" and "#forum - Always Filter" | none |
| SPAM-61 | No overrides | View **[auto]** `SpamFilterOverrideTests.View_WithNoOverrides_SaysNone` | "None" (fixed, KI-61) | none |
| SPAM-62 | `#general` set Never then Inherit | View **[auto]** `SpamFilterOverrideTests.View_LeavesOutAChannelSetBackToInherit` | `#general` is not listed | none |
| SPAM-63 | An override on a channel, then the channel deleted | View **[auto]** `SpamFilterOverrideTests.View_LeavesOutADeletedChannel_ButKeepsItsRow` | The deleted channel is not listed | Row still there |
| SPAM-64 | Overrides on about 150 channels (script or SQL; restart the bot after SQL) | View **[auto]** `PaginationTests.SpamFilterView_With150Overrides_IsPaged`, `Buttons_WorkForTheInvokerOnly` | Paged: "Page N of M" footer, buttons work for the invoker only | none |
| SPAM-65 | none | `mod` runs View **[auto]** `SpamFilterTests.SpamFilter_NeedsManageChannels("view")` | "You do not have the required permissions to use this command." | none |
| SPAM-66 | AntiSpam disabled | View **[auto]** `SpamFilterOverrideTests.View_WithAntiSpamDisabled_IsRefused` | "This module is disabled in this server." The whole `/SpamFilter` group needs AntiSpam since KI-60 | none |

Automated in `Grimoire.IntegrationTests/Moderation/SpamFilterTests.cs` and
`Grimoire.IntegrationTests/Moderation/SpamFilterOverrideTests.cs`, and SPAM-64 (paging) in
`Grimoire.IntegrationTests/Shared/PaginationTests.cs`.

---

## D. `/Diagnostics Check`

Gates: `RequireGuild` and Manage Guild, checked by the bot, on the whole group. Check has no module gate: it runs each
module's checks while that module is on, and says which it skipped (spec 3.8, OQ-12). Each module that's on has a
section in the order Moderation, General, Spam filter, Message log, User log, Leveling: misconfigured channels and roles
(logs the bot can't post in, reward roles it can't give, settings naming deleted things), each marked *Automatic* or
*By hand*. "Recent problems" lists the guild's issues from the past week that still hold, and Check clears the ones
that are fixed (spec 3.8c). The Ignore group is gated on
Moderation (section F). Everyone sees the command. Check reads the guild through DSharpPlus, which answers from its
cache, so after changing permissions by hand wait a few seconds. While it runs it edits its reply at three
milestones, and on a server with more than 100 channels with "Checked 200 of 512 channels…" at most once a second.
The reply is ephemeral: a "Server diagnostics" embed with the full report attached as `server-diagnostics.md`, a Markdown file Discord renders. Run
as text, it only reacts 🔒.

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| DIAG-01 | Preflight done, `@Muted` refreshed, no allow overwrites in the guild | `admin` runs `/Diagnostics Check` **[auto]** `DiagnosticsTests.Check_RepliesPrivately_WithTheReportAttached` | "Step 1 of 3: reading this server's settings, channels and roles…", "Step 2 of 3: checking N channels and M roles…", "Step 3 of 3: working out what /Diagnostics Fix can do…", then an ephemeral embed titled "Server diagnostics" with `server-diagnostics.md` attached. Under "Moderation": the roles left out, then green "No problems found.", and, if Fix would still change something, "`/Diagnostics Fix` would still add …" | none |
| DIAG-02 | none | `owner` runs it; then a member with Manage Guild only **[auto]** `DiagnosticsFindingsTests.Check_IsAllowedForTheOwner_AndAManageGuildMember` | Allowed | none |
| DIAG-03 | none | `mod` (no Manage Guild) runs it **[auto]** `DiagnosticsTests.Diagnostics_NeedsManageGuild` | "You do not have the required permissions to use this command." | none |
| DIAG-04 | Moderation disabled | `admin` runs it **[auto]** `DiagnosticsTests.WithModerationOff_CheckSkipsIt_AndIgnoreIsRefused` | Runs: the other sections, then "Moderation is off, so its checks were skipped." with the other modules that are off (changed by spec 3.8: it used to be refused) | none |
| DIAG-05 | none | Run it in a DM with the bot **[auto]** `DiagnosticsFindingsTests.Diagnostics_IsNotOfferedInDirectMessages` | Refused by `RequireGuild` | none |
| DIAG-06 | Remove Manage Roles and Manage Channels from the bot | Run it **[auto]** `DiagnosticsFindingsTests.Check_WithoutManageRolesOrManageChannels_RunsAnywhere_AndReportsBothAlone` | Runs, and reports both as setup problems (DIAG-23, DIAG-25) | none |
| DIAG-07 | Bot can't send in `#private` | Run it in `#private` **[auto]** `DiagnosticsFindingsTests.Check_WithoutManageRolesOrManageChannels_RunsAnywhere_AndReportsBothAlone` | Works: an interaction reply needs no channel permission | none |
| DIAG-08 | Different setups in Test-A and Test-B | Run it in each **[auto]** `DiagnosticsFindingsTests.Check_InEachGuild_ReportsOnlyThatGuild` | Each report covers only its own guild | none |
| DIAG-09 | none | `admin` sends `!diagnostics check` **[auto]** `DiagnosticsTests.Check_AsText_ReactsWithALock_AndSendsNothing` | 🔒 on the message; nothing posted | none |
| DIAG-10 | A server with more than 100 channels | Check | Counted updates between steps 2 and 3, at most one a second **[auto]** `CheckDiagnosticsTests.A_large_server_gets_a_counted_update_per_batch_when_a_second_has_passed` | none |
| DIAG-11 | Moderation off; the bot isn't an Administrator and its overwrite in `#modlog` denies Embed Links; a recorded "can't read the audit log" issue and a fixed "can't send in `#general`" one | Check **[auto]** `DiagnosticsTests.Check_ShowsALogTheBotCannotPostIn_AndRecentProblems` | Under "General": "I can't post the moderation log in #modlog: I need **Embed Links** there. *Automatic:* run `/Diagnostics Fix`." "Recent problems" shows the audit log issue and says it cleared 1 | The fixed issue's `GuildIssues` row is deleted |
| DIAG-12 | A log set to a deleted channel, a reward on a managed role and one above the bot's role | Check **[auto]** `SettingsDiagnosticsTests`, `SettingsCheckPipelineTests` | Each by hand: "choose another channel with …", "remove the reward with `/Rewards Remove`", "drag my role above it" | none |

Automated in `Grimoire.IntegrationTests/Moderation/DiagnosticsTests.cs` and `DiagnosticsFindingsTests.cs`, and in
`Grimoire.UnitTests/Features/Shared/Diagnostics/`.

## E. What the report says

Same report for `/Diagnostics Check` and the `/Mutes` follow-up. Moderation's checks, by channel type:

| Channel | Mute checks | Lock leak checks | Bot checks |
|---|---|---|---|
| Text | text set | text set | lock it; lock its threads; reply once locked |
| Forum | text set | text set | lock it; lock its threads |
| Voice, stage | voice set | voice set | lock it; reply once locked |
| Media | text set | none: `/Lock` refuses it | lock its threads |
| Category | none | none | lock it |
| Announcement, threads | none | none | none |

The text set is Send Messages, Send Messages in Threads, Send TTS and Add Reactions; the voice set is Connect, Speak,
Send Messages, Send TTS and Add Reactions. Roles with Administrator, bot roles, ignored roles, the mute role and
@everyone are never reported as leaking. A role or member leaks if it keeps any one permission of the set. The bot
checks ask `/Lock`'s own question (`LockPermissions.BotLacks`), and are skipped for an Administrator bot and for a bot
without Manage Roles in the server, which is a setup problem instead. "Reply once locked" is asked only where the bot
can lock the channel.

Every finding has a fix: automatic, when `/Diagnostics Fix` can change the channel (the bot can see it and has Manage
Roles there, and in every channel synced with it), or by hand, saying what to grant or remove and where. A channel
synced with its category is fixed at the category. The embed's Moderation section lists the roles left out, the setup
problems ("- <problem> *By hand:* <fix>"), then under "Mutes may not work in N channels" and "Locks may not work in N
channels" one line per kind of finding with its channel count and *Automatic*, *By hand*, or "N automatic". Last, a
paragraph on what Fix can fix and what's left to people. It's yellow with problems, green without, cut to 4000
characters. The Fix paragraph says how many problems Fix fixes, then lists what it would update so mutes and locks
keep working: "block muted members from posting in N channels" and "make sure I can lock N channels and still reply
in them once they're locked" (spec 3.8, UX 11). The file is Markdown (spec 3.8, UX 13): "# Server
diagnostics", then the same summary with names for mentions, then, grouped by issue (UX 12): "### Mutes may not
work" and "### Locks may not work", each issue in bold with "(N channels)", then "*Fix (automatic):* run
`/Diagnostics Fix`." or "*Fix (by hand):* …" and its channels under it (a list item each with a detail, "- #general:
Moderator", or a table three wide without); then "### What /Diagnostics Fix would change" by purpose ("Block muted
members from posting" says in how many muted members already can't post); then "### Fix can't change these channels"
by the permission to grant. Names are escaped, so a channel or role name can't change the formatting.

Run `/Diagnostics Check` as `admin` for each case, then undo the setup.

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| DIAG-20 | No mute role set **[auto]** `ModerationDiagnosticsTests.Without_a_mute_role_no_channel_mute_findings_are_produced` | Check | Setup problem "No mute role is set." *By hand:* "run `/Mutes Create` to make one, or `/Mutes Set` to choose an existing role." No mute channel findings; lock findings still appear | none |
| DIAG-21 | Mute role set, then deleted in Discord **[auto]** `ModerationDiagnosticsTests.Configured_mute_role_that_no_longer_exists_is_reported` | Check | "The mute role no longer exists." *By hand:* "run `/Mutes Create` to make a new one, or `/Mutes Set` to choose another role." | none |
| DIAG-22 | `@Muted` dragged above the bot's role **[auto]** `ModerationDiagnosticsTests.Mute_role_at_or_above_the_bots_top_role_is_reported` | Check | "The mute role is at or above my highest role, so I can't give it." *By hand:* "in Server Settings > Roles, drag my role above it." | none |
| DIAG-23 | Bot lacks Manage Roles **[auto]** `ModerationDiagnosticsTests.Bot_without_manage_roles_is_reported_once_and_no_channel_bot_checks_run` | Check | "I don't have Manage Roles, so I can't mute, unmute or lock." *By hand:* "give my role Manage Roles." No role-position check and no per-channel bot checks | none |
| DIAG-24 | Bot lacks Manage Roles and `@Muted` is above it | Check **[auto]** `DiagnosticsFindingsTests.Check_WithoutManageRolesOrManageChannels_RunsAnywhere_AndReportsBothAlone` | Only the Manage Roles problem is shown | none |
| DIAG-25 | Bot lacks Manage Channels | Check **[auto]** `DiagnosticsFindingsTests.Check_WithoutManageRolesOrManageChannels_RunsAnywhere_AndReportsBothAlone` | "I don't have Manage Channels, so `/Lock` refuses." *By hand:* "give my role Manage Channels." | none |
| DIAG-26 | A new text channel `#fresh` made after `/Diagnostics Fix` **[auto]** `ModerationDiagnosticsTests.Channel_without_a_mute_role_overwrite_is_reported_once` | Check | Embed "- 1 channel: the mute role doesn't stop muted members there. *Automatic*". File: "The mute role doesn't stop muted members posting (1 channel)", "Fix (automatic): run /Diagnostics Fix.", "#fresh" No per-role findings for that channel | none |
| DIAG-27 | `#fresh` but @everyone is denied Send Messages, Send in Threads, TTS and Add Reactions there **[auto]** `ModerationDiagnosticsTests.Channel_where_everyone_cannot_speak_needs_no_mute_overwrite` | Check | `#fresh` not listed under mutes; "What /Diagnostics Fix would change" counts it among the channels where muted members already can't post | none |
| DIAG-28 | `mod` role has an allow Send Messages overwrite in `#general` **[auto]** `ModerationDiagnosticsTests.Role_with_an_allow_overwrite_is_reported_as_speaking_while_muted` and `Role_with_an_allow_overwrite_keeps_speaking_in_a_locked_channel` | Check | File: under "Roles can still post while muted" and "Roles can still post once these channels are locked", "Fix (by hand): remove the allow for those roles in the channel, or ignore the roles if that's intended." then "#general: mod" | none |
| DIAG-29 | `mod` role has Send Messages at role level only, no overwrite **[auto]** `ModerationDiagnosticsTests.Channel_where_the_mute_role_is_denied_is_fine` | Check | Not reported: the lock's @everyone deny and the mute role's deny both win | none |
| DIAG-30 | @everyone has an allow Send Messages overwrite in `#general` **[auto]** `ModerationDiagnosticsTests.Existing_everyone_allow_is_replaced_by_the_lock` | Check | No lock finding: the lock replaces that allow | none |
| DIAG-31 | `user2` has a member allow Send Messages overwrite in `#general` **[auto]** `ModerationDiagnosticsTests.Member_overwrite_that_allows_speaking_is_reported_for_mutes_and_locks` | Check | Under "Members' own permissions let them post while muted" and the "once these channels are locked" version: "Fix (by hand): remove their overwrite in the channel, or ignore them." then "#general: <id>" | none |
| DIAG-32 | The `admin` role has Administrator and an allow overwrite in `#general` **[auto]** `ModerationDiagnosticsTests.Administrator_roles_are_not_reported_and_are_listed_separately` | Check | "Administrator roles (excluded): admin"; `admin` not reported for `#general` | none |
| DIAG-33 | A role overwrite on a voice channel allows Speak **[auto]** `ModerationDiagnosticsTests.Voice_channels_are_checked_with_voice_permissions` | Check | Reported under mutes and locks for that voice channel | none |
| DIAG-34 | The bot's role has an explicit deny Manage Roles overwrite in `#locktest` **[auto]** `ModerationDiagnosticsTests.A_bot_without_manage_roles_in_a_channel_cannot_lock_it` | Check | Under "I can't lock these channels": "Fix (by hand): give my role Manage Roles in the channel's permissions, or remove the deny that takes it away." then "#locktest: needs Manage Roles" (changed by spec 3.8: it used to ask for Manage Channels) | none |
| DIAG-35 | An announcement channel, a category and a thread, none with a mute overwrite | Check **[auto]** `DiagnosticsFindingsTests.Check_SkipsAnnouncementChannels_AndThreads_AndCategoriesGetOnlyTheBotChecks` | The announcement channel and the thread are never named. The category gets only the bot checks (changed by spec 3.8) | none |
| DIAG-36 | A forum and a media channel without a mute overwrite | Check **[auto]** `DiagnosticsFindingsTests.Check_ListsForumAndMediaChannels_WithoutAMuteOverwrite` and `DiagnosticsFindingsTests.Check_DoesNotLockCheckMediaChannels` | Both listed under mutes. Only the forum gets lock leak checks: `/Lock` refuses media channels (KI-59) | none |
| DIAG-37 | The bot's role has an allow Send Messages overwrite in `#modlog`; separately, a plain `Staff` role the bot also holds | Check **[auto]** `DiagnosticsFindingsTests.Check_LeavesOutTheBotsOwnRole` and `DiagnosticsFindingsTests.Check_StillReportsARoleTheBotHolds_ThatIsNotManaged` | The bot's role, and any role managed by a bot, is listed as "Bot roles (excluded)" (KI-58). `Staff` is still reported | none |
| DIAG-38 | `#private`: @everyone denied View Channel only | Check **[auto]** `DiagnosticsFindingsTests.Check_LeavesOutAChannelThatEveryoneCannotSee` | No finding for it (KI-57) | none |
| DIAG-39 | `user1` muted; a voice channel with default permissions | `user1` types, reacts or sends TTS in the voice channel's text chat **[auto]** `DiagnosticsFindingsTests.MutesCreate_DeniesSendMessagesInVoiceAndStageChat` and `DiagnosticsFindingsTests.Check_FlagsAVoiceChannelWhoseChatMutedMembersCanUse` | Refused while muted (KI-56). A voice overwrite denying only Connect and Speak is flagged | none |
| DIAG-40 | 40+ channels with findings | Check | One line per kind keeps the embed short; past 4000 characters it's cut with "..."; the file has everything **[auto]** `DiagnosticsEmbedsTests.A_long_summary_is_cut` | none |
| DIAG-41 | Change an overwrite by hand | Run Check straight away, then again 5 s later **[auto]** `DiagnosticsFindingsTests.Check_AfterAnOverwriteIsChangedByHand_ReflectsTheChange` | The second run reflects the change. Note if the first run is stale | none |
| DIAG-42 | The bot (not Administrator) can lock `#general` but has no overwrite of its own there | Check **[auto]** `DiagnosticsFindingsTests.Check_FlagsAChannelTheBotCannotReplyInOnceLocked` | Under "I couldn't reply in these channels once they're locked", Fix (automatic): "#general: would lose Send Messages" | none |
| DIAG-43 | The bot lacks Manage Messages in a text, forum or media channel | Check **[auto]** `ModerationDiagnosticsTests.A_bot_without_manage_messages_cannot_lock_threads_in_text_forum_and_media_but_voice_is_fine` | Under "I can't lock threads in these channels": "#channel: needs Manage Messages" | none |
| DIAG-44 | The bot has Administrator | Check **[auto]** `ModerationDiagnosticsTests.An_administrator_bot_gets_no_bot_checks` | No bot findings anywhere | none |
| DIAG-45 | `#inside` synced with a category where the bot's role is denied View Channel | Check **[auto]** `ModerationDiagnosticsTests.A_synced_channels_remedy_is_made_at_its_category` | Its findings are listed as "#inside (fixed at #category)" The file lists both under "Fix can't change these channels" | none |

Automated in `Grimoire.UnitTests/Features/Moderation/Diagnostics/` (`ModerationDiagnosticsTests`, `FixPlanTests`,
`ModerationDiagnosticsEmbedsTests`) and `Grimoire.UnitTests/Features/Shared/Diagnostics/` (`EffectivePermissionsTests`,
`RemediesTests`, `DiagnosticsEmbedsTests`). These run on layouts, not on a guild, so DIAG-41 and how the cache is read
are manual only.

## F. `/Diagnostics Ignore Add|Remove|View`

Gates: section D's, plus the Moderation module on the Ignore group (spec 3.8, section 0). `items` takes one or more
roles or members (`items_0`, `items_1`, ...). @everyone is skipped. Any user can be added, in the guild or not. Add and
Remove reply publicly in green and post "@admin: <same text>" to the mod log. When nothing changed they reply publicly
in yellow, with no mod log; with no role or member given they refuse in red, ephemeral. View is public and leaves out
roles Discord has deleted. A save that fails gets the generic reply and an alert. The list is the guild's
`DiagnosticsIgnores` document in `Settings."GuildSettings"` (spec 2.5); each change is a new version with who made it,
and a role Discord deletes is removed in a version by the bot, while Moderation is on.

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| DIAG-50 | Empty list | `admin` runs `/Diagnostics Ignore Add items_0:@mod items_1:@user1` **[auto]** `DiagnosticsTests.IgnoreAdd_StoresRolesAndMembers_AndLogs` | "@mod @user1 are now ignored by the diagnostics." | Two `DiagnosticsIgnoredItems` rows (role, member) with `SetBy` admin. `#modlog` dark purple "@admin: @mod @user1 are now ignored by the diagnostics." |
| DIAG-51 | Empty list | Add one item only **[auto]** `DiagnosticsIgnoreTests.Add_OfOneItem_SaysIs_AndStoresOneRow` | "<mention> is now ignored by the diagnostics." | One row |
| DIAG-52 | none | Add `items_0:@everyone` only **[auto]** `IgnoreRequestTests.No_targets_is_invalid_with_each_commands_wording` | Red, ephemeral "Only roles and members can be ignored. Administrator roles are always left out and @everyone cannot be." (red since spec 3.8) | none |
| DIAG-53 | none | Add `@everyone` and `@mod` **[auto]** `DiagnosticsIgnoreTests.Add_WithEveryoneAmongOthers_SkipsIt_AndSaysSo` | "@mod is now ignored by the diagnostics." then "Skipped 1 item(s) that are not roles or members." | One row |
| DIAG-54 | `@user1` already ignored **[auto]** `IgnoreListCommandsTests.Add_of_what_is_already_ignored_is_a_yellow_reply_without_a_log` | Add `@user1` again | Public yellow "Those roles and members are already ignored." (public since spec 3.8) | No new version, no mod log |
| DIAG-55 | `@user1` already ignored | Add `@user1` and `@user2` **[auto]** `DiagnosticsIgnoreTests.Add_WithOneAlreadyIgnored_AddsAndNamesOnlyTheNewOne` | Only "@user2 is now ignored by the diagnostics." | One new row |
| DIAG-56 | none | Add `@user1` twice in one call **[auto]** `DiagnosticsIgnoreTests.Add_OfTheSameMemberTwice_AddsItOnce` | "@user1 is now ignored..." once | One row |
| DIAG-57 | none | Add the `admin` role (Administrator) **[auto]** `DiagnosticsIgnoreTests.Add_OfAnAdministratorRole_IsAccepted` | Accepted: "@admin is now ignored by the diagnostics." The report still lists it only under Administrator roles (`ModerationDiagnosticsTests.Ignoring_an_administrator_role_does_not_list_it_twice`) | Row saved |
| DIAG-58 | `@mod` and `@user1` ignored **[auto]** `DiagnosticsTests.IgnoreRemove_TakesThemOff_AndViewShowsTheList` | `/Diagnostics Ignore Remove items_0:@user1` | "@user1 is no longer ignored by the diagnostics." | Row deleted; `#modlog` line |
| DIAG-59 | `@mod` not ignored **[auto]** `IgnoreListCommandsTests.Remove_takes_off_what_was_ignored_and_says_when_nothing_was` | Remove `@mod` | Public yellow "None of those roles or members are ignored." (public since spec 3.8) | none |
| DIAG-60 | none | Remove `@everyone` only **[auto]** `IgnoreRequestTests.No_targets_is_invalid_with_each_commands_wording` | Red, ephemeral "Only roles and members can be on the ignore list." | none |
| DIAG-61 | As DIAG-58 after the remove **[auto]** same test | `/Diagnostics Ignore View` | Embed "Ignored by the diagnostics": Roles "@mod", Members "None" | none |
| DIAG-62 | Empty list | View **[auto]** `DiagnosticsIgnoreTests.View_OfAnEmptyList_ShowsNoneForBoth` | Roles "None", Members "None" | none |
| DIAG-63 | none | `mod` (no Manage Guild) runs Ignore Add, Remove and View **[auto]** `DiagnosticsIgnoreTests.Ignore_NeedsManageGuildAndTheModule` | "You do not have the required permissions to use this command." | none |
| DIAG-64 | Moderation disabled | `admin` runs Ignore Add, Remove and View **[auto]** `DiagnosticsIgnoreTests.Ignore_NeedsManageGuildAndTheModule` | "This module is disabled in this server." for each | none |
| DIAG-65 | `@mod` ignored, `@mod` has an allow overwrite in `#general` **[auto]** `ModerationDiagnosticsTests.Ignored_roles_are_not_reported_and_are_listed` | `/Diagnostics Check` | `mod` not reported. "Ignored roles (excluded on request): mod" in embed and file | none |
| DIAG-66 | `user2` ignored, with a member overwrite in `#general` **[auto]** `ModerationDiagnosticsTests.Ignored_members_are_not_reported_and_are_listed` | Check | `user2` not reported. "Ignored members (excluded on request, user IDs): <id>" | none |
| DIAG-67 | An ignored role, then deleted in Discord, Moderation on **[auto]** `DiagnosticsIgnoreTests.AnIgnoredRoleDeletedInDiscord_IsTakenOffTheList_AndTheModLogTold`; with Moderation off, `RoleDeletedTests.With_moderation_and_leveling_off_only_the_module_states_are_read` | View | Taken off the list by the bot, and the mod log says "A role ignored by the diagnostics (@X) was deleted, so I removed it from the list." (with a reward on the role, one line: "The reward role for level 20 (@X) was deleted, so I removed the reward, and it's no longer ignored by the diagnostics."). With Moderation off nothing happens, and View never shows the deleted role | A version by the bot |
| DIAG-68 | 60+ roles ignored | View **[auto]** `DiagnosticsEmbedsTests.A_long_list_splits_between_mentions_into_continued_fields_and_pages` | Every role that still exists is shown, split between mentions into "Roles (continued)" fields and pages | none |
| DIAG-69 | Settings DB unreachable | Add **[auto]** `DiagnosticsIgnoreTests.Add_WhenTheListCannotBeSaved_GivesTheGenericReplyPrivately` | The generic reply with an ID, ephemeral, and an Urgent alert (changed by spec 3.8) | none |
| DIAG-70 | `@mod` ignored in Test-A | View in Test-B **[auto]** `DiagnosticsIgnoreTests.View_InAnotherGuild_ShowsThatGuildsList` | Test-B's own list | none |

Automated in `Grimoire.IntegrationTests/Moderation/DiagnosticsTests.cs` and
`Grimoire.UnitTests/Features/Moderation/Diagnostics/DiagnosticsIgnoresTests.cs`.

## G. `/Diagnostics Fix` and `/Mutes Create`

Gates: Fix is `/Diagnostics`' (Manage Guild), with no module gate since spec 3.8c: with Moderation off it writes only
the repairs (the bot's own overwrite in log channels and in the channels a recorded issue names); Create is `/Mutes`' (Manage Guild, the bot's
Manage Roles) and the Moderation module. Both reply **privately** with progress (steps 1 to 3) and the file
`diagnostics-fix.md`; as text they only react 🔒. Fix checks again from what it wrote, with no wait and no second read
of the server, so DIAG-89's race is gone. Create runs Fix with the new role at once, with no follow-up message. The
bot may write only what Discord lets it (spec 3.8b section 0): a bit it doesn't hold in the server is left out and
reported as "Permissions my role is missing".

| ID | Precondition | Action | Expected Discord result | Expected DB / log |
|----|--------------|--------|-------------------------|-------------------|
| DIAG-80 | Mute role set, no overwrites | `admin` runs `/Diagnostics Fix` **[auto]** `DiagnosticsFixTests.Fix_DeniesTheMuteRole_AndGivesTheBotItsOverwrite_ThenReportsPrivately` | Private "Diagnostics fix" reply: steps 1 to 3, then "**Fixed n of n problems.** I updated N channels…" with the file | `#modlog` "admin ran `/Diagnostics Fix`: updated N channels so mutes and locks keep working." |
| DIAG-81 | No mute role set | `/Mutes Create` **[auto]** `CreateMuteRoleTests.The_fix_uses_the_new_role_though_the_layout_doesnt_hold_it_yet` | "Created @Muted and saved it as the mute role." and Fix's summary; nothing left to fix | as MOD-79 |
| DIAG-82 | `mod` has an allow Send Messages overwrite in `#general` | `/Diagnostics Fix` **[auto]** `DiagnosticsFixTests.Fix_LeavesARoleAllowInPlace_AndListsItByHand` | The allow stays; the file lists it under "Still to do" | none |
| DIAG-83 | As DIAG-82, `@mod` ignored | `/Diagnostics Fix` | Nothing listed for `mod` | none |
| DIAG-84 | Bot can't see `#private` | `/Mutes Create` **[auto]** `MuteAdminTests.Create_ListsAChannelTheBotCannotSee_AsAHandFix` | `#private` isn't written and is listed as a fix by hand | none |
| DIAG-85 | Mute role configured and present | `/Mutes Create` **[auto]** `CreateMuteRoleTests.A_present_mute_role_is_refused_with_nothing_created` | Red "@Muted is already the mute role. Run `/Diagnostics Fix` to update its permissions, or `/Mutes Set` to choose another." | none |
| DIAG-86 | A category with synced channels | `/Diagnostics Fix` **[auto]** `DiagnosticsFixTests.Fix_ChangesACategoryAndItsSyncedChannelsAlike_SoTheyStaySynced` | The category first, then each synced channel, the same values; none is unsynced | none |
| DIAG-87 | The category's write is refused | `/Diagnostics Fix` **[auto]** `ApplyFixTests.A_refused_category_stops_its_group_so_the_rest_stay_synced` | Its synced channels aren't tried; the file says why | none |
| DIAG-88 | Settings DB unreachable when saving | `/Mutes Create` **[auto]** `CreateMuteRoleTests.A_failed_save_says_so_with_no_log_and_no_writes` (a refused insert, not an outage, gives the generic reply: `SettingSaveFailureTests.MutesCreate_WhenTheDatabaseRefusesTheSave_FailsAndStops`) | Yellow "I made @Muted but couldn't save it as the mute role. Run `/Mutes Set` with it to try again." No writes | none |
| DIAG-89 | Discord stops answering mid-run | `/Diagnostics Fix` **[auto]** `ApplyFixTests.An_outage_stops_the_run_and_the_rest_is_not_tried` | "Discord stopped answering after I'd updated x of y channels. Run `/Diagnostics Fix` again later." | none |
| DIAG-90 | A channel deleted during the run | `/Diagnostics Fix` **[auto]** `ApplyFixTests.A_gone_channel_is_listed_as_gone_not_failed` | Listed as gone, not as a failure | none |
| DIAG-91 | The bot's role lacks Send Text-to-Speech Messages | `/Diagnostics Fix` **[auto]** `DiagnosticsFixTests.Fix_LeavesOutABitTheBotDoesntHold_AndAsksForItInTheServer` | The deny is written without that bit; "Permissions my role is missing" names it and its channels | none |
| DIAG-93 | Moderation off; the bot's overwrite in `#modlog` denies Embed Links; a recorded "can't read the audit log" issue | `/Diagnostics Fix` **[auto]** `DiagnosticsFixTests.Fix_WithModerationOff_RepairsALogChannel_AndListsWhatIsLeftByHand` | Only the bot's overwrite in `#modlog` is written; "**Fixed 1 of 2 problems.** … make sure I can post the moderation log in 1 channel", then "**Still to do by hand:**" with the audit log issue | none |
| DIAG-92 | Real Discord: the bot isn't an Administrator | Section 2.6's R-1 to R-8 of spec 3.8b **[manual]** | As spec 3.8b section 11.1 records | none |

Automated in `Grimoire.IntegrationTests/Moderation/DiagnosticsFixTests.cs`, `MuteAdminTests.cs` and the unit tests in
`Grimoire.UnitTests/Features/Shared/Diagnostics/` (`ApplyFixTests.cs`, `FixStepsTests.cs`, `FixPlanTests.cs`,
`SettingsDiagnosticsTests.cs`, `SettingsDiagnosticsPipelineTests.cs`) and `Features/Moderation/Diagnostics/BotNeedsTests.cs`.

---

## Code observations

1. **Fixed 2026-11-10 (KI-55); since migration 3.7 the spam filter checks the role first, then records the sin and a
   Pending mute in one transaction, then gives the role through `MuteActions`, as `/Mute` does.** Was: **A spam mute is
   recorded before it is known to work** (was new, med). `SpamEvents.cs:62-63` saves the sin, then
   `:66` saves the `MuteAdded` row, then `:71-73` looks up the role and `:75` grants it. If the role is gone, the
   handler returns with both rows saved. If the grant fails (no Manage Roles, or `@Muted` above the bot), it throws,
   so there is no log, no DM and the message is not deleted. If `AddMute` fails, the sin is left on its own. This is
   KI-04's problem in the spam path. SPAM-27, 28, 29.
2. **Fixed 2026-11-10 (KI-56). Muted members can still type in voice and stage channel chat** (was new, med). `PermissionValues.cs:16-17` denies only
   Connect and Speak, which `MuteAdminCommands.cs:63-64` uses for voice and stage channels. Those channels have a text
   chat that uses Send Messages. The diagnostics use the same set (`ModerationDiagnostics.cs:134-135`), so they don't
   flag it. DIAG-39.
3. **Fixed 2026-11-10 (KI-57). Hidden channels are still checked** (was new, low). `EffectivePermissions.cs:14-41` ignores View Channel. A channel no
   one but staff can see is reported if its send bits are not denied. DIAG-38.
4. **Fixed 2026-11-10 (KI-58). The bot's own role is reported as leaking** (was new, low). `ModerationDiagnostics.cs:25-27` only leaves out
   @everyone, the mute role, Administrator roles and ignored roles. The bot's role, and other bots' managed roles,
   often have allow overwrites, so they show up until someone ignores them. DIAG-37.
5. **Fixed 2026-11-10 (KI-59). Media channels are lock-checked, but `/Lock` refuses them** (was new, low). `DiagnosticsSnapshotBuilder.cs:32-33`
   treats media channels as text, and `ModerationDiagnostics.cs:91` lock-checks every text kind. `LockChannel.cs:34-35`
   does not accept media channels. DIAG-36.
6. **Fixed 2026-11-10 (KI-60). `/SpamFilter` has no module check, no `RequireGuild`, and no mod log** (was new, low).
   `SpamFilterOverrideCommands.cs:13-21` has only the Manage Channels check, so Override works with AntiSpam off.
   Every other settings change that saves posts to the mod log, but `:52-55` posts nothing. SPAM-40, SPAM-50.
7. **Fixed 2026-11-10 (KI-61). `/SpamFilter View` with no overrides is an empty embed** (was new, low). `SpamFilterOverrideCommands.cs:77-78` pages an
   empty list, which gives an embed with only its author. Other views say "None". SPAM-61.
8. **Fixed 2026-11-10 (KI-62). The diagnostics ignore list can't be fully managed** (was new, low). `DiagnosticsCommands.cs:116` cuts View at 1000
   characters, which can split a mention and hides how many are left. A deleted role can't be picked, so it stays on
   the list (harmless, as the checks only use existing roles). DIAG-67, DIAG-68.
9. **Fixed 2026-11-25 (KI-63, migration 3.7): pardoned mutes no longer count, and the length is capped at a day.** Was:
   **Spam mute escalation counts pardoned mutes** (new, low, maybe intended). `SpamEvents.cs:52-55` counts every Mute
   sin in the last 24 hours, pardoned or manual. Each spam mute doubles, with no cap. SPAM-05, SPAM-06.
10. **Only guild-level Manage Channels (or Administrator) exempts staff** (intended, kept in spec 3.7).
    `SpamRules.Exempt` checks guild permissions,
    so `mod` (Manage Messages but not Manage Channels) and channel moderators are filtered. Not listed as a bug.
    SPAM-13, SPAM-14.
11. Already tracked: `/SpamFilter Override option:Inherit` reply (KI-37, fixed) and one burst giving several mutes
    (KI-53, fixed). SPAM-02 and SPAM-42 re-check them.

## Findings

Record failures from manual runs here.
