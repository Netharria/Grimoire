// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Structs;

namespace Grimoire.UnitTests.Features.GuildIssues;

public sealed class GuildIssueCatalogTests
{
    private static readonly GuildId _guild = new(1);

    private static readonly ChannelId _channel = new(7);

    /// <summary>Every catalog entry, with the check and fix section 3.5 gives it.</summary>
    public static readonly TheoryData<string, GuildIssue, IssueCheck, IssueFix> Entries = new()
    {
        {
            "BotMissingPermissions",
            GuildIssueCatalog.BotMissingPermissions(_guild, "Ban"),
            new IssueCheck.None(),
            IssueFix.ByHand
        },
        {
            "BotMissingPermission in a channel",
            GuildIssueCatalog.BotMissingPermission(
                new BotRefusal(_guild, Some(_channel), "Manage Messages", "delete a message")
            ),
            new IssueCheck.PermissionsIn(_channel, [DiscordPermission.ManageMessages]),
            IssueFix.DiagnosticsFix
        },
        {
            "BotMissingPermission in the server",
            GuildIssueCatalog.BotMissingPermission(
                new BotRefusal(_guild, None, "Ban Members", "ban that member", true)
            ),
            new IssueCheck.PermissionInServer(DiscordPermission.BanMembers),
            IssueFix.ByHand
        },
        {
            "BotMissingPermission with an unknown name",
            GuildIssueCatalog.BotMissingPermission(
                new BotRefusal(_guild, Some(_channel), "Something Else", "do it")
            ),
            new IssueCheck.None(),
            IssueFix.ByHand
        },
        {
            "RewardRolesNotGrantable",
            GuildIssueCatalog.RewardRolesNotGrantable(
                _guild,
                [(new RoleId(5), RewardRefusal.Managed)]
            ),
            new IssueCheck.RewardsGiveable(),
            IssueFix.ByHand
        },
        {
            "SettingsRemoved",
            GuildIssueCatalog.SettingsRemoved(
                _guild,
                9,
                "s",
                "f",
                [new RemovedSetting.Log(GuildLogType.MessageDeleted)]
            ),
            new IssueCheck.SetAgain([new RemovedSetting.Log(GuildLogType.MessageDeleted)]),
            IssueFix.ByHand
        },
        {
            "ItemsEndedWhileAway",
            GuildIssueCatalog.ItemsEndedWhileAway(_guild, [new UserId(3)], [_channel]),
            new IssueCheck.None(),
            IssueFix.ByHand
        },
        {
            "SettingsRemovedByScan",
            GuildIssueCatalog.SettingsRemovedByScan(
                _guild,
                "s",
                "f",
                [new RemovedSetting.MuteRole()]
            ),
            new IssueCheck.SetAgain([new RemovedSetting.MuteRole()]),
            IssueFix.ByHand
        },
        {
            "CannotSendInChannel",
            GuildIssueCatalog.CannotSendInChannel(_guild, _channel),
            new IssueCheck.PermissionsIn(
                _channel,
                [DiscordPermission.ViewChannel, DiscordPermission.SendMessages]
            ),
            IssueFix.DiagnosticsFix
        },
        {
            "CannotEmbedInChannel",
            GuildIssueCatalog.CannotEmbedInChannel(_guild, _channel),
            new IssueCheck.PermissionsIn(
                _channel,
                [
                    DiscordPermission.ViewChannel,
                    DiscordPermission.SendMessages,
                    DiscordPermission.EmbedLinks,
                ]
            ),
            IssueFix.DiagnosticsFix
        },
        {
            "LogChannelMissing",
            GuildIssueCatalog.LogChannelMissing(_guild, GuildLogType.MessageEdited, _channel),
            new IssueCheck.LogPostable(GuildLogType.MessageEdited),
            IssueFix.ByHand
        },
        {
            "LogChannelCannotPost",
            GuildIssueCatalog.LogChannelCannotPost(_guild, GuildLogType.MessageEdited, _channel),
            new IssueCheck.LogPostable(GuildLogType.MessageEdited),
            IssueFix.DiagnosticsFix
        },
        {
            "CannotUnlockChannel",
            GuildIssueCatalog.CannotUnlockChannel(_guild, _channel),
            new IssueCheck.CanLock(_channel),
            IssueFix.DiagnosticsFix
        },
        {
            "CannotLockChannel",
            GuildIssueCatalog.CannotLockChannel(_guild, _channel),
            new IssueCheck.CanLock(_channel),
            IssueFix.DiagnosticsFix
        },
        {
            "CannotEnforceThreadLock",
            GuildIssueCatalog.CannotEnforceThreadLock(_guild, _channel),
            new IssueCheck.CanLock(_channel),
            IssueFix.DiagnosticsFix
        },
        {
            "CannotUnmuteMember",
            GuildIssueCatalog.CannotUnmuteMember(_guild, new UserId(3)),
            new IssueCheck.None(),
            IssueFix.ByHand
        },
        {
            "CannotMuteMember",
            GuildIssueCatalog.CannotMuteMember(_guild, new UserId(3)),
            new IssueCheck.None(),
            IssueFix.ByHand
        },
        {
            "MuteRoleMissing",
            GuildIssueCatalog.MuteRoleMissing(_guild),
            new IssueCheck.MuteRoleUsable(),
            IssueFix.ByHand
        },
        {
            "CannotGiveSpamMuteRole",
            GuildIssueCatalog.CannotGiveSpamMuteRole(_guild, new RoleId(4)),
            new IssueCheck.MuteRoleUsable(),
            IssueFix.ByHand
        },
        {
            "CannotDeleteSpam",
            GuildIssueCatalog.CannotDeleteSpam(_guild, _channel),
            new IssueCheck.PermissionsIn(_channel, [DiscordPermission.ManageMessages]),
            IssueFix.DiagnosticsFix
        },
        {
            "SpamMuteRoleMissing",
            GuildIssueCatalog.SpamMuteRoleMissing(_guild),
            new IssueCheck.MuteRoleUsable(),
            IssueFix.ByHand
        },
        {
            "CannotReadAuditLog",
            GuildIssueCatalog.CannotReadAuditLog(_guild),
            new IssueCheck.PermissionInServer(DiscordPermission.ViewAuditLog),
            IssueFix.ByHand
        },
    };

    [Fact]
    public void Missing_permission_names_the_permission_for_known_commands() =>
        GuildIssueCatalog
            .BotMissingPermissions(_guild, "Mute")
            .SuggestedFix.ShouldContain("Manage Roles");

    [Fact]
    public void Missing_permission_falls_back_to_general_advice_for_unknown_commands() =>
        GuildIssueCatalog
            .BotMissingPermissions(_guild, "Something")
            .SuggestedFix.ShouldContain("permissions this command needs");

    [Fact]
    public void Missing_permission_codes_are_per_command_so_they_are_throttled_separately() =>
        GuildIssueCatalog
            .BotMissingPermissions(_guild, "Mute")
            .Code.ShouldNotBe(GuildIssueCatalog.BotMissingPermissions(_guild, "Kick").Code);

    [Fact]
    public void Every_issue_has_a_summary_and_a_fix()
    {
        GuildIssue[] issues =
        [
            GuildIssueCatalog.BotMissingPermissions(_guild, "Ban"),
            GuildIssueCatalog.RewardRolesNotGrantable(
                _guild,
                [(new RoleId(5), RewardRefusal.AtOrAboveBot)]
            ),
            GuildIssueCatalog.CannotSendInChannel(_guild, new ChannelId(7)),
            GuildIssueCatalog.CannotReadAuditLog(_guild),
        ];

        foreach (var issue in issues)
        {
            issue.Summary.ShouldNotBeNullOrWhiteSpace();
            issue.SuggestedFix.ShouldNotBeNullOrWhiteSpace();
            issue.Code.ShouldNotBeNullOrWhiteSpace();
        }
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public void Every_entry_gives_its_check_and_who_fixes_it(
        string name,
        GuildIssue issue,
        IssueCheck check,
        IssueFix fix
    )
    {
        issue.Check.ShouldBe(check, name);
        issue.Fix.ShouldBe(fix, name);
        issue.Summary.ShouldNotBeNullOrWhiteSpace(name);
        issue.SuggestedFix.ShouldNotBeNullOrWhiteSpace(name);
    }

    [Fact]
    public void Every_entry_has_its_code() =>
        Entries
            .ToDictionary(row => row.Data.Item1, row => row.Data.Item2.Code)
            .ShouldBe(
                new Dictionary<string, string>
                {
                    ["BotMissingPermissions"] = "bot-missing-permissions:Ban",
                    ["BotMissingPermission in a channel"] =
                        "bot-missing-permission:Manage Messages:7",
                    ["BotMissingPermission in the server"] =
                        "bot-missing-permission:Ban Members:guild",
                    ["BotMissingPermission with an unknown name"] =
                        "bot-missing-permission:Something Else:7",
                    ["RewardRolesNotGrantable"] = "leveling.reward-roles-forbidden",
                    ["SettingsRemoved"] = "settings.removed:9",
                    ["ItemsEndedWhileAway"] = "moderation.ended-while-away",
                    ["SettingsRemovedByScan"] = "settings.removed:scan",
                    ["CannotSendInChannel"] = "channel.cannot-send:7",
                    ["CannotEmbedInChannel"] = "channel.cannot-embed:7",
                    ["LogChannelMissing"] = "log.channel-missing:MessageEdited",
                    ["LogChannelCannotPost"] = "log.cannot-post:MessageEdited",
                    ["CannotUnlockChannel"] = "lock.cannot-unlock:7",
                    ["CannotLockChannel"] = "lock.cannot-lock:7",
                    ["CannotEnforceThreadLock"] = "lock.cannot-enforce:7",
                    ["CannotUnmuteMember"] = "mute.cannot-unmute:3",
                    ["CannotMuteMember"] = "mute.cannot-mute:3",
                    ["MuteRoleMissing"] = "mute.role-missing",
                    ["CannotGiveSpamMuteRole"] = "spam.cannot-mute",
                    ["CannotDeleteSpam"] = "spam.cannot-delete:7",
                    ["SpamMuteRoleMissing"] = "spam.mute-role-missing",
                    ["CannotReadAuditLog"] = "audit-log.forbidden",
                }
            );

    [Fact]
    public void Every_catalog_entry_is_covered() =>
        typeof(GuildIssueCatalog)
            .GetMethods()
            .Where(method => method.ReturnType == typeof(GuildIssue))
            .Select(method => method.Name)
            .Distinct()
            .Order()
            .ShouldBe(Entries.Select(row => row.Data.Item1.Split(' ')[0]).Distinct().Order());

    [Fact]
    public void A_refused_log_post_names_the_log_and_what_it_needs_and_the_command_that_sets_it()
    {
        var issue = GuildIssueCatalog.LogChannelCannotPost(
            _guild,
            GuildLogType.MessageDeleted,
            _channel
        );

        issue.Code.ShouldBe("log.cannot-post:MessageDeleted");
        issue.Summary.ShouldBe("I can't post the delete log in <#7>.");
        issue.SuggestedFix.ShouldBe(
            "In that channel, open **Edit Channel > Permissions**, select my role, adding it with **+** if it "
                + "isn't listed, and set **View Channel**, **Send Messages**, **Embed Links** and **Attach Files** to "
                + "allow (**✓**); or choose another channel with `/Log Message Set`."
        );
    }

    [Fact]
    public void A_log_without_files_does_not_ask_for_attach_files() =>
        GuildIssueCatalog
            .LogChannelCannotPost(_guild, GuildLogType.UserJoined, _channel)
            .SuggestedFix.ShouldNotContain("Attach Files");

    [Fact]
    public void Each_log_has_its_own_code() =>
        GuildIssueCatalog
            .LogChannelCannotPost(_guild, GuildLogType.UserJoined, _channel)
            .Code.ShouldNotBe(
                GuildIssueCatalog.LogChannelCannotPost(_guild, GuildLogType.UserLeft, _channel).Code
            );

    [Fact]
    public void A_missing_log_channel_names_the_log_in_words()
    {
        var issue = GuildIssueCatalog.LogChannelMissing(_guild, GuildLogType.Leveling, _channel);

        issue.Summary.ShouldBe(
            "The level-up log is set to a channel that no longer exists (<#7>), so those logs are lost."
        );
        issue.SuggestedFix.ShouldBe(
            "Choose another channel with `/LevelSettings LogSet`, or turn that log off."
        );
    }

    [Fact]
    public void Refused_reward_roles_say_why_each_was_refused()
    {
        var issue = GuildIssueCatalog.RewardRolesNotGrantable(
            _guild,
            [
                (new RoleId(5), RewardRefusal.Managed),
                (new RoleId(6), RewardRefusal.AtOrAboveBot),
                (new RoleId(7), RewardRefusal.AtOrAboveBot),
            ]
        );

        issue.Summary.ShouldBe(
            "I could not give these level reward roles:\n"
                + "- <@&5> is managed by an integration, so nobody can give it.\n"
                + "- <@&6> is at or above my highest role.\n"
                + "- <@&7> is at or above my highest role."
        );
        issue.SuggestedFix.ShouldBe(
            "Remove <@&5> with `/Rewards Remove`. "
                + "In **Server Settings > Roles**, drag my role above <@&6>. "
                + "In **Server Settings > Roles**, drag my role above <@&7>."
        );
    }

    [Fact]
    public void Without_manage_roles_the_fix_is_said_once()
    {
        var issue = GuildIssueCatalog.RewardRolesNotGrantable(
            _guild,
            [
                (new RoleId(5), RewardRefusal.NoManageRoles),
                (new RoleId(6), RewardRefusal.NoManageRoles),
            ]
        );

        issue.SuggestedFix.ShouldBe(
            "In **Server Settings > Roles**, open my role, then **Permissions**, and turn on **Manage Roles**."
        );
        issue.Summary.ShouldContain("<@&6>: I don't have **Manage Roles**.");
    }

    [Fact]
    public void A_refusal_nothing_explains_now_says_so() =>
        GuildIssueCatalog
            .RewardRolesNotGrantable(_guild, [(new RoleId(5), RewardRefusal.Unknown)])
            .Summary.ShouldContain("Discord refused <@&5>, though nothing I can see stops it now.");

    [Theory]
    [InlineData("Manage Messages", DiscordPermission.ManageMessages)]
    [InlineData("View Channel", DiscordPermission.ViewChannel)]
    [InlineData("Send Messages in Threads", DiscordPermission.SendThreadMessages)]
    [InlineData("View Audit Log", DiscordPermission.ViewAuditLog)]
    public void Permission_names_parse_back(string name, DiscordPermission permission) =>
        GuildIssueCatalog.PermissionNamed(name).ShouldBe(Some(permission));

    [Fact]
    public void No_entry_takes_free_text_so_none_can_carry_message_content_or_names() =>
        typeof(GuildIssueCatalog)
            .GetMethods()
            .Where(method => method.ReturnType == typeof(GuildIssue))
            .Where(method =>
                method.GetParameters().Any(parameter => parameter.ParameterType == typeof(string))
            )
            .Select(method => method.Name)
            .Order()
            .ShouldBe(["BotMissingPermissions", "SettingsRemoved", "SettingsRemovedByScan"]);
}

public sealed class GuildIssuePostTests
{
    private static readonly GuildId _guild = new(1);

    [Fact]
    public void An_issue_fix_can_likely_repair_says_to_run_it_and_keeps_the_hand_fix() =>
        ReportIssue
            .FixLine(GuildIssueCatalog.CannotDeleteSpam(_guild, new ChannelId(7)))
            .ShouldBe(
                "**Fix:** run `/Diagnostics Fix`, which can likely do this for you. If it can't, it'll say "
                    + "what's left, or do it by hand: in that channel, open **Edit Channel > Permissions**, select my "
                    + "role, adding it with **+** if it isn't listed, and set **Manage Messages** to allow (**✓**)."
            );

    [Fact]
    public void An_issue_only_a_person_can_fix_says_so() =>
        ReportIssue
            .FixLine(GuildIssueCatalog.CannotReadAuditLog(_guild))
            .ShouldBe(
                "**Fix by hand:** In **Server Settings > Roles**, open my role, then **Permissions**, and turn on "
                    + "**View Audit Log**."
            );

    [Fact]
    public void The_footer_points_at_check_and_fix() =>
        ReportIssue.Footer.ShouldBe(
            "Shown at most once a day for each problem. /Diagnostics Check lists "
                + "every problem; /Diagnostics Fix fixes what I can."
        );

    [Fact]
    public void The_post_is_a_yellow_setup_problem_with_who_fixes_it_and_the_footer()
    {
        var issue = GuildIssueCatalog.CannotReadAuditLog(_guild);
        var at = new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

        var embed = ReportIssue.Post(issue, 0, at).Embeds.ShouldHaveSingleItem();

        embed.Author!.Name.ShouldBe("Setup problem");
        embed.Description.ShouldBe($"{issue.Summary}\n{ReportIssue.FixLine(issue)}");
        embed.Footer!.Text.ShouldBe(ReportIssue.Footer);
        embed.Color.ShouldBe(GrimoireColor.Yellow);
        embed.Timestamp.ShouldBe(at);
    }

    [Theory]
    [InlineData(1, "\nThis happened 1 more time since it was last shown.")]
    [InlineData(3, "\nThis happened 3 more times since it was last shown.")]
    [InlineData(0, "")]
    public void Repeats_are_counted_in_words(int repeats, string line) =>
        ReportIssue.RepeatLine(repeats).ShouldBe(line);

    [Fact]
    public void Outside_a_server_the_refusal_text_is_the_same_as_the_issue()
    {
        var (summary, fix) = GuildIssueCatalog.MissingPermissionText("Ban");
        var issue = GuildIssueCatalog.BotMissingPermissions(_guild, "Ban");

        summary.ShouldBe(issue.Summary);
        fix.ShouldBe(issue.SuggestedFix);
    }

    [Fact]
    public void ItemsEndedWhileAway_CountsAndListsEachKind()
    {
        var issue = GuildIssueCatalog.ItemsEndedWhileAway(
            _guild,
            [new UserId(3), new UserId(4)],
            [new ChannelId(7)]
        );

        issue.Summary.ShouldBe(
            "While I was away, 2 mutes and 1 lock ended, but I couldn't lift them."
        );
        issue.SuggestedFix.ShouldBe(
            "Use `/Unmute` on <@3> and <@4> and `/Unlock` on <#7> if they're still in place."
        );
    }

    [Fact]
    public void ItemsEndedWhileAway_MutesOnly_PastTen_SaysHowManyMore()
    {
        var issue = GuildIssueCatalog.ItemsEndedWhileAway(
            _guild,
            toSeq(Enumerable.Range(1, 12).Select(id => new UserId((ulong)id))),
            []
        );

        issue.Summary.ShouldBe("While I was away, 12 mutes ended, but I couldn't lift them.");
        issue.SuggestedFix.ShouldBe(
            "Use `/Unmute` on <@1>, <@2>, <@3>, <@4>, <@5>, <@6>, <@7>, <@8>, <@9>, <@10> "
                + "and 2 more if they're still in place."
        );
    }
}
