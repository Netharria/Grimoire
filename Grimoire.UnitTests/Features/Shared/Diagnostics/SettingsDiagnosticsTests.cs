// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Structs;
using Grimoire.UnitTests.Features.GuildIssues;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Diagnostics.DiagnosticsTestData;

namespace Grimoire.UnitTests.Features.Shared.Diagnostics;

/// <summary>The logs, rewards and entries of a guild, checked against its layout, and the repairs Fix plans for them.</summary>
internal static class SettingsData
{
    public static readonly ChannelId Logs = new(300);
    public static readonly ChannelId Category = new(310);
    public static readonly ChannelId Voice = new(320);
    public static readonly ChannelId Thread = new(330);
    public static readonly ChannelId Deleted = new(340);
    public static readonly ChannelId HiddenChannel = new(350);
    public static readonly RoleId Veteran = new(60);
    public static readonly RoleId Booster = new(61);
    public static readonly RoleId High = new(62);

    public static readonly DiscordPermissions PostsLogs = Only(
        DiscordPermission.ViewChannel,
        DiscordPermission.SendMessages,
        DiscordPermission.SendThreadMessages,
        DiscordPermission.EmbedLinks,
        DiscordPermission.AttachFiles,
        DiscordPermission.Connect
    );

    public static Seq<RoleSnapshot> WithRewards =>
        Roles()
        + Seq(
            RoleOf(Veteran, "Veteran", 4, DiscordPermissions.None),
            new RoleSnapshot(Booster, TestGuild, "Booster", 6, DiscordPermissions.None, true),
            RoleOf(High, "High", 12, DiscordPermissions.None)
        );

    public static SettingReference.Log Log(GuildLogType type, ChannelId channel) =>
        new(type, channel);

    /// <summary>A text log channel; the bot holds <paramref name="bot" /> in the server and Manage Roles.</summary>
    public static GuildLayout Layout(
        DiscordPermissions bot,
        params OverwriteSnapshot[] overwrites
    ) =>
        Guild(
            [
                Channel(Logs, DiscordChannelType.Text, None, overwrites),
                Channel(Category, DiscordChannelType.Category, None),
                Channel(Voice, DiscordChannelType.Voice, None),
            ],
            WithRewards,
            bot | Only(DiscordPermission.ManageRoles)
        );

    /// <summary>The check with Fix's plan of the repairs alone, as Check runs it with Moderation off.</summary>
    public static SettingsResult Checked(
        GuildLayout layout,
        Seq<SettingReference> references,
        HashMap<ChannelId, ChannelLookup>? lookups = null
    )
    {
        var found = lookups ?? HashMap<ChannelId, ChannelLookup>();
        var plan = FixPlan.Of(
            layout,
            Repairs.Changes(layout, Repairs.Of(layout, references, found, []))
        );
        return SettingsDiagnostics.Check(
            layout,
            GuildState.Applied(layout, plan),
            references,
            found
        );
    }

    public static RecordedIssue Recorded(IssueCheck check, string code = "code") =>
        new(
            TestGuild,
            code,
            "Summary.",
            "Give my role **Manage Messages**.",
            check,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddDays(1),
            1
        );
}

public sealed class SettingsDiagnosticsTests
{
    private static readonly SettingReference.Log _deleteLog = SettingsData.Log(
        GuildLogType.MessageDeleted,
        SettingsData.Logs
    );

    [Fact]
    public void A_log_the_bot_can_post_in_has_no_finding() =>
        SettingsData
            .Checked(SettingsData.Layout(SettingsData.PostsLogs), [_deleteLog])
            .Problems.ShouldBe(0);

    [Fact]
    public void A_log_whose_channel_is_gone_is_chosen_again()
    {
        var log = SettingsData.Log(GuildLogType.MessageEdited, SettingsData.Deleted);

        SettingsData
            .Checked(
                SettingsData.Layout(SettingsData.PostsLogs),
                [log],
                HashMap((SettingsData.Deleted, new ChannelLookup.Gone().As()))
            )
            .Findings.ShouldHaveSingleItem()
            .ShouldBe(new SettingFinding.LogChannelGone(log));
    }

    [Fact]
    public void A_category_as_a_log_cannot_hold_messages() =>
        SettingsData
            .Checked(
                SettingsData.Layout(SettingsData.PostsLogs),
                [SettingsData.Log(GuildLogType.UserJoined, SettingsData.Category)]
            )
            .Findings.ShouldHaveSingleItem()
            .ShouldBeOfType<SettingFinding.LogChannelCannotHoldMessages>()
            .Remedy.ShouldBeOfType<Remedy.ChooseAnotherChannel>();

    [Fact]
    public void A_missing_bit_the_bot_holds_in_the_server_is_automatic()
    {
        var layout = SettingsData.Layout(
            SettingsData.PostsLogs,
            Role(BotRole, deny: Only(DiscordPermission.EmbedLinks))
        );

        var finding = SettingsData
            .Checked(layout, [_deleteLog])
            .Findings.ShouldHaveSingleItem()
            .ShouldBeOfType<SettingFinding.LogChannelCannotPost>();

        finding.Missing.ShouldBe([DiscordPermission.EmbedLinks]);
        finding.Remedy.ShouldBeOfType<Remedy.Automatic>();
    }

    [Fact]
    public void Attach_files_the_bot_lacks_in_the_server_is_by_hand_in_the_channel()
    {
        var layout = SettingsData.Layout(
            SettingsData.PostsLogs & ~Only(DiscordPermission.AttachFiles)
        );

        SettingsData
            .Checked(layout, [_deleteLog])
            .Findings.ShouldHaveSingleItem()
            .Remedy.ShouldBe(
                new Remedy.GrantIn(SettingsData.Logs, [DiscordPermission.AttachFiles])
            );
    }

    [Fact]
    public void Attach_files_is_needed_only_by_the_logs_that_send_files() =>
        SettingsData
            .Checked(
                SettingsData.Layout(SettingsData.PostsLogs & ~Only(DiscordPermission.AttachFiles)),
                [SettingsData.Log(GuildLogType.MessageEdited, SettingsData.Logs)]
            )
            .Problems.ShouldBe(0);

    [Fact]
    public void A_hidden_log_lacks_view_channel_alone_and_is_by_hand()
    {
        var log = SettingsData.Log(GuildLogType.MessageEdited, SettingsData.HiddenChannel);

        var finding = SettingsData
            .Checked(
                SettingsData.Layout(SettingsData.PostsLogs),
                [log],
                HashMap((SettingsData.HiddenChannel, new ChannelLookup.Hidden().As()))
            )
            .Findings.ShouldHaveSingleItem()
            .ShouldBeOfType<SettingFinding.LogChannelCannotPost>();

        finding.Missing.ShouldBe([DiscordPermission.ViewChannel]);
        finding.Remedy.ShouldBe(
            new Remedy.GrantIn(SettingsData.HiddenChannel, [DiscordPermission.ViewChannel])
        );
    }

    [Fact]
    public void A_thread_log_is_checked_against_its_parent_with_send_messages_in_threads()
    {
        var thread = new ChannelSnapshot(
            SettingsData.Thread,
            Some(TestGuild),
            "t",
            DiscordChannelType.PublicThread,
            Some(SettingsData.Logs)
        );
        var log = SettingsData.Log(GuildLogType.MessageEdited, SettingsData.Thread);
        var layout = SettingsData.Layout(
            SettingsData.PostsLogs & ~Only(DiscordPermission.SendThreadMessages)
        );

        var finding = SettingsData
            .Checked(
                layout,
                [log],
                HashMap((SettingsData.Thread, new ChannelLookup.Found(thread).As()))
            )
            .Findings.ShouldHaveSingleItem()
            .ShouldBeOfType<SettingFinding.LogChannelCannotPost>();

        finding.Missing.ShouldBe([DiscordPermission.SendThreadMessages]);
        finding.Remedy.ShouldBe(
            new Remedy.GrantIn(SettingsData.Logs, [DiscordPermission.SendThreadMessages])
        );
    }

    [Fact]
    public void A_voice_log_without_connect_needs_connect_alone_by_hand()
    {
        var layout = SettingsData.Layout(
            SettingsData.PostsLogs & ~Only(DiscordPermission.Connect, DiscordPermission.EmbedLinks)
        );

        var finding = SettingsData
            .Checked(layout, [SettingsData.Log(GuildLogType.UserLeft, SettingsData.Voice)])
            .Findings.ShouldHaveSingleItem()
            .ShouldBeOfType<SettingFinding.LogChannelCannotPost>();

        finding.Missing.ShouldBe([DiscordPermission.Connect]);
        finding.Remedy.ShouldBeOfType<Remedy.GrantIn>();
    }

    [Fact]
    public void A_synced_channel_is_fixed_at_its_category()
    {
        var synced = Channel(
            SettingsData.Logs,
            DiscordChannelType.Text,
            Some(SettingsData.Category)
        );
        var layout = Guild(
            [Channel(SettingsData.Category, DiscordChannelType.Category, None), synced],
            SettingsData.WithRewards,
            SettingsData.PostsLogs & ~Only(DiscordPermission.AttachFiles)
        );

        SettingsData
            .Checked(layout, [_deleteLog])
            .Findings.ShouldHaveSingleItem()
            .Remedy.ShouldBe(
                new Remedy.GrantIn(SettingsData.Category, [DiscordPermission.AttachFiles])
            );
    }

    [Fact]
    public void The_user_command_channel_only_has_to_exist()
    {
        var gone = new SettingReference.UserCommandChannel(SettingsData.Deleted);
        var lookups = HashMap((SettingsData.Deleted, new ChannelLookup.Gone().As()));

        SettingsData
            .Checked(SettingsData.Layout(DiscordPermissions.None), [gone], lookups)
            .Findings.ShouldBe([new SettingFinding.UserCommandChannelGone(gone)]);
        SettingsData
            .Checked(
                SettingsData.Layout(DiscordPermissions.None),
                [new SettingReference.UserCommandChannel(SettingsData.Logs)]
            )
            .Problems.ShouldBe(0);
    }

    [Fact]
    public void Rewards_managed_above_the_bot_and_deleted()
    {
        Seq<SettingReference> rewards =
        [
            new SettingReference.Reward(SettingsData.Veteran, 5),
            new SettingReference.Reward(SettingsData.Booster, 10),
            new SettingReference.Reward(SettingsData.High, 20),
            new SettingReference.Reward(new RoleId(999), 30),
        ];

        var result = SettingsData.Checked(SettingsData.Layout(SettingsData.PostsLogs), rewards);

        result
            .Findings.Map(finding => finding.Kind)
            .ShouldBe([
                SettingFindingKind.RewardRoleManaged,
                SettingFindingKind.RewardRoleAboveBot,
            ]);
        result
            .Findings.Map(finding => finding.Remedy)
            .ShouldBe([
                new Remedy.RemoveReward(SettingsData.Booster),
                new Remedy.MoveBotAbove(SettingsData.High),
            ]);
        result.Leftovers.ShouldBe([new SettingReference.Reward(new RoleId(999), 30)]);
        result.Setup.ShouldBeEmpty();
    }

    [Fact]
    public void Without_manage_roles_a_giveable_reward_is_one_setup_problem_and_no_rank_findings()
    {
        var layout = SettingsData.Layout(SettingsData.PostsLogs) with
        {
            Bot = Bot(SettingsData.PostsLogs),
        };

        var result = SettingsData.Checked(
            layout,
            [
                new SettingReference.Reward(SettingsData.High, 20),
                new SettingReference.Reward(SettingsData.Booster, 1),
            ]
        );

        result.Setup.ShouldBe([SettingsSetupFinding.LevelingBotMissingManageRoles]);
        result
            .Findings.Map(finding => finding.Kind)
            .ShouldBe([SettingFindingKind.RewardRoleManaged]);
    }

    [Fact]
    public void Without_manage_roles_and_only_a_managed_reward_there_is_no_setup_problem() =>
        SettingsData
            .Checked(
                SettingsData.Layout(SettingsData.PostsLogs) with
                {
                    Bot = Bot(SettingsData.PostsLogs),
                },
                [new SettingReference.Reward(SettingsData.Booster, 1)]
            )
            .Setup.ShouldBeEmpty();

    [Fact]
    public void Entries_naming_deleted_channels_and_roles_are_leftovers_not_problems()
    {
        var goneChannel = new SettingReference.Entry(
            SettingsCollection.XpExclusions,
            new EntryTarget.Channel(SettingsData.Deleted)
        );
        var goneRole = new SettingReference.Entry(
            SettingsCollection.DiagnosticsIgnores,
            new EntryTarget.Role(new RoleId(999))
        );
        var present = new SettingReference.Entry(
            SettingsCollection.SpamFilterOverrides,
            new EntryTarget.Channel(SettingsData.Logs)
        );
        var hidden = new SettingReference.Entry(
            SettingsCollection.MessageLogOverrides,
            new EntryTarget.Channel(SettingsData.HiddenChannel)
        );

        var result = SettingsData.Checked(
            SettingsData.Layout(SettingsData.PostsLogs),
            [goneChannel, goneRole, present, hidden],
            HashMap(
                (SettingsData.Deleted, new ChannelLookup.Gone()),
                (SettingsData.HiddenChannel, new ChannelLookup.Hidden().As())
            )
        );

        result.Problems.ShouldBe(0);
        result.Leftovers.ShouldBe([goneChannel, goneRole]);
    }

    [Fact]
    public void For_takes_one_modules_part()
    {
        var result = new SettingsResult(
            [SettingsSetupFinding.LevelingBotMissingManageRoles],
            [new SettingFinding.LogChannelGone(_deleteLog)],
            [new SettingReference.Reward(new RoleId(9), 1)]
        );

        result
            .For(Module.Leveling)
            .ShouldBe(
                new SettingsResult(
                    [SettingsSetupFinding.LevelingBotMissingManageRoles],
                    [],
                    [new SettingReference.Reward(new RoleId(9), 1)]
                )
            );
        result.For(Module.MessageLog).Findings.Count.ShouldBe(1);
        result.For(Module.General).Problems.ShouldBe(0);
    }
}

public sealed class RepairsTests
{
    private static readonly SettingReference.Log _deleteLog = SettingsData.Log(
        GuildLogType.MessageDeleted,
        SettingsData.Logs
    );

    [Fact]
    public void A_log_channel_gets_what_the_bot_lacks_there() =>
        Repairs
            .Of(
                SettingsData.Layout(
                    SettingsData.PostsLogs,
                    Role(
                        BotRole,
                        deny: Only(DiscordPermission.EmbedLinks, DiscordPermission.AttachFiles)
                    )
                ),
                [_deleteLog],
                [],
                []
            )
            .ShouldBe([
                new Repair(
                    SettingsData.Logs,
                    [DiscordPermission.EmbedLinks, DiscordPermission.AttachFiles],
                    FixReasons.LogChannel
                ),
            ]);

    [Fact]
    public void Attach_files_only_for_a_file_log() =>
        Repairs
            .Of(
                SettingsData.Layout(
                    SettingsData.PostsLogs,
                    Role(BotRole, deny: Only(DiscordPermission.AttachFiles))
                ),
                [SettingsData.Log(GuildLogType.MessageEdited, SettingsData.Logs)],
                [],
                []
            )
            .ShouldBeEmpty();

    [Fact]
    public void Nothing_when_the_bot_has_it_all_or_is_an_administrator()
    {
        Repairs
            .Of(SettingsData.Layout(SettingsData.PostsLogs), [_deleteLog], [], [])
            .ShouldBeEmpty();
        Repairs
            .Of(
                Guild([Channel(SettingsData.Logs, DiscordChannelType.Text, None)]),
                [_deleteLog],
                [],
                []
            )
            .ShouldBeEmpty();
    }

    [Fact]
    public void A_thread_log_is_repaired_on_its_parent()
    {
        var thread = new ChannelSnapshot(
            SettingsData.Thread,
            Some(TestGuild),
            "t",
            DiscordChannelType.PublicThread,
            Some(SettingsData.Logs)
        );

        Repairs
            .Of(
                SettingsData.Layout(
                    SettingsData.PostsLogs & ~Only(DiscordPermission.SendThreadMessages)
                ),
                [SettingsData.Log(GuildLogType.MessageEdited, SettingsData.Thread)],
                HashMap((SettingsData.Thread, new ChannelLookup.Found(thread).As())),
                []
            )
            .ShouldBe([
                new Repair(
                    SettingsData.Logs,
                    [DiscordPermission.SendThreadMessages],
                    FixReasons.LogChannel
                ),
            ]);
    }

    [Fact]
    public void A_channel_an_issue_names_gets_what_discord_refused() =>
        Repairs
            .Of(
                SettingsData.Layout(
                    SettingsData.PostsLogs,
                    Role(BotRole, deny: Only(DiscordPermission.ManageMessages))
                ),
                [],
                [],
                [
                    SettingsData.Recorded(
                        new IssueCheck.PermissionsIn(
                            SettingsData.Logs,
                            [DiscordPermission.ManageMessages]
                        )
                    ),
                ]
            )
            .ShouldBe([
                new Repair(
                    SettingsData.Logs,
                    [DiscordPermission.ManageMessages],
                    FixReasons.RefusedPermission
                ),
            ]);

    [Fact]
    public void No_log_repairs_without_references_and_none_for_a_channel_not_in_the_layout()
    {
        Repairs.Of(SettingsData.Layout(DiscordPermissions.None), [], [], []).ShouldBeEmpty();
        Repairs
            .Of(
                SettingsData.Layout(DiscordPermissions.None),
                [],
                [],
                [
                    SettingsData.Recorded(
                        new IssueCheck.PermissionsIn(
                            SettingsData.Deleted,
                            [DiscordPermission.ManageMessages]
                        )
                    ),
                ]
            )
            .ShouldBeEmpty();
    }

    [Fact]
    public void A_log_issue_repairs_its_logs_channel_once() =>
        Repairs
            .Of(
                SettingsData.Layout(
                    SettingsData.PostsLogs,
                    Role(BotRole, deny: Only(DiscordPermission.EmbedLinks))
                ),
                [_deleteLog],
                [],
                [SettingsData.Recorded(new IssueCheck.LogPostable(GuildLogType.MessageDeleted))]
            )
            .ShouldBe([
                new Repair(
                    SettingsData.Logs,
                    [DiscordPermission.EmbedLinks],
                    FixReasons.LogChannel
                ),
            ]);

    [Theory]
    [MemberData(
        nameof(GuildIssueCatalogTests.Entries),
        MemberType = typeof(GuildIssueCatalogTests)
    )]
    public void Every_entry_fix_can_likely_fix_is_one_it_turns_into_a_repair(
        string name,
        GuildIssue issue,
        IssueCheck check,
        IssueFix fix
    )
    {
        _ = check;
        if (fix is not IssueFix.DiagnosticsFix)
            return;

        var channel = new ChannelId(7);
        var layout = Guild(
            [
                Channel(
                    channel,
                    DiscordChannelType.Text,
                    None,
                    Role(
                        BotRole,
                        deny: Only(
                            DiscordPermission.SendMessages,
                            DiscordPermission.EmbedLinks,
                            DiscordPermission.ManageMessages,
                            DiscordPermission.ManageRoles
                        )
                    )
                ),
            ],
            bot: Lockable
        );
        var recorded = SettingsData.Recorded(issue.Check, issue.Code);

        Repairs
            .Of(layout, [SettingsData.Log(GuildLogType.MessageEdited, channel)], [], [recorded])
            .Filter(repair => repair.Channel == channel)
            .ShouldNotBeEmpty(name);
        Repairs
            .Of(layout, [], [], [recorded])
            .IsEmpty.ShouldBe(issue.Check is IssueCheck.LogPostable, name);
    }
}

public sealed class FixPlanMergeTests
{
    private static readonly OverwriteTarget _botTarget = new OverwriteTarget.Member(BotUser);
    private static readonly OverwriteTarget _muteTarget = new OverwriteTarget.Role(MuteRole);

    private static ChannelChange Change(
        OverwriteTarget target,
        DiscordPermissions allow,
        DiscordPermissions deny,
        FixReason purpose
    ) => new(General, target, allow, deny, purpose);

    [Fact]
    public void Two_changes_to_one_overwrite_are_one_edit_with_both_purposes()
    {
        var plan = FixPlan.Of(
            Guild([Channel()], bot: Lockable),
            [
                Change(
                    _botTarget,
                    Only(DiscordPermission.SendMessages),
                    DiscordPermissions.None,
                    ModerationFixReasons.BotOverwrite
                ),
                Change(
                    _botTarget,
                    Only(DiscordPermission.EmbedLinks),
                    DiscordPermissions.None,
                    FixReasons.LogChannel
                ),
            ]
        );

        var edit = plan.Edits.ShouldHaveSingleItem();
        edit.After.Allowed.ShouldBe(
            Only(DiscordPermission.SendMessages, DiscordPermission.EmbedLinks)
        );
        edit.Purposes.ShouldBe([ModerationFixReasons.BotOverwrite, FixReasons.LogChannel]);
    }

    [Fact]
    public void A_bit_one_change_allows_and_another_denies_is_allowed() =>
        FixPlan
            .Of(
                Guild([Channel()], bot: Lockable),
                [
                    Change(
                        _botTarget,
                        Only(DiscordPermission.EmbedLinks),
                        DiscordPermissions.None,
                        FixReasons.LogChannel
                    ),
                    Change(
                        _botTarget,
                        DiscordPermissions.None,
                        Only(DiscordPermission.EmbedLinks),
                        FixReasons.RefusedPermission
                    ),
                ]
            )
            .Edits.ShouldHaveSingleItem()
            .After.ShouldBe(
                new Overwrite(Only(DiscordPermission.EmbedLinks), DiscordPermissions.None)
            );

    [Fact]
    public void The_bots_overwrite_comes_before_the_mute_roles_in_a_channel() =>
        FixPlan
            .Of(
                Guild([Channel()], bot: Lockable),
                [
                    Change(
                        _muteTarget,
                        DiscordPermissions.None,
                        Speak,
                        ModerationFixReasons.MuteRoleDeny
                    ),
                    Change(
                        _botTarget,
                        Only(DiscordPermission.EmbedLinks),
                        DiscordPermissions.None,
                        FixReasons.LogChannel
                    ),
                ]
            )
            .Edits.Map(edit => edit.Target)
            .ShouldBe([_botTarget, _muteTarget]);

    [Fact]
    public void A_change_for_a_channel_outside_the_layout_is_dropped() =>
        FixPlan
            .Of(
                Guild([Channel()], bot: Lockable),
                [
                    new ChannelChange(
                        new ChannelId(999),
                        _botTarget,
                        See,
                        DiscordPermissions.None,
                        FixReasons.LogChannel
                    ),
                ]
            )
            .Edits.ShouldBeEmpty();

    [Fact]
    public void A_synced_channels_repair_is_made_at_the_category_and_every_synced_channel()
    {
        var category = new ChannelId(500);
        var layout = Guild(
            [
                Channel(category, DiscordChannelType.Category, None),
                Channel(new ChannelId(501), DiscordChannelType.Text, Some(category)),
                Channel(new ChannelId(502), DiscordChannelType.Text, Some(category)),
            ],
            bot: Lockable
        );

        var plan = FixPlan.Of(
            layout,
            [
                new ChannelChange(
                    new ChannelId(502),
                    _botTarget,
                    Only(DiscordPermission.EmbedLinks),
                    DiscordPermissions.None,
                    FixReasons.LogChannel
                ),
            ]
        );

        plan.Edits.Map(edit => (edit.Channel.Id.Value, edit.FixedAt.Value))
            .ShouldBe([(500UL, 500UL), (501UL, 500UL), (502UL, 500UL)]);
    }

    [Fact]
    public void A_channel_the_bot_cannot_edit_is_blocked() =>
        FixPlan
            .Of(
                Guild(
                    [Channel(overwrites: Role(BotRole, deny: Only(DiscordPermission.ManageRoles)))],
                    bot: Lockable
                ),
                [
                    Change(
                        _botTarget,
                        Only(DiscordPermission.EmbedLinks),
                        DiscordPermissions.None,
                        FixReasons.LogChannel
                    ),
                ]
            )
            .Blocked.ShouldHaveSingleItem()
            .Channel.Id.ShouldBe(General);

    [Fact]
    public void A_bit_the_bot_lacks_in_the_server_is_trimmed()
    {
        var plan = FixPlan.Of(
            Guild([Channel()], bot: Lockable),
            [
                Change(
                    _botTarget,
                    Only(DiscordPermission.AttachFiles),
                    DiscordPermissions.None,
                    FixReasons.LogChannel
                ),
            ]
        );

        plan.Edits.ShouldBeEmpty();
        plan.Trimmed.ShouldHaveSingleItem().Permission.ShouldBe(DiscordPermission.AttachFiles);
    }

    [Fact]
    public void No_overwrite_is_written_twice_and_every_repaired_log_lacks_only_trimmed_bits_after()
    {
        Seq<GuildLogType> logs =
        [
            GuildLogType.MessageDeleted,
            GuildLogType.MessageEdited,
            GuildLogType.UserJoined,
        ];
        for (var seed = 0; seed < 400; seed++)
        {
            var random = new Random(seed);
            var layout = FixPlanTests.Generated(random);
            var references = toSeq(
                layout
                    .Channels.Filter(channel =>
                        LogChannelRules.HoldsMessages(channel.Channel.Type) && random.Next(2) == 0
                    )
                    .Map(channel =>
                        new SettingReference.Log(
                            logs[random.Next(logs.Count)],
                            channel.Channel.Id
                        ).As()
                    )
            );
            var repairs = Repairs.Of(layout, references, [], []);
            var plan = FixPlan.Of(
                layout,
                ModerationChanges.Of(layout, MuteRoleState.Of(Some(MuteRole), layout))
                    + Repairs.Changes(layout, repairs)
            );

            plan.Edits.GroupBy(edit => (edit.Channel.Id, edit.Target))
                .Where(group => group.Count() > 1)
                .ShouldBeEmpty($"seed {seed}: one edit per overwrite");
            FixSteps
                .Of(plan)
                .Bind(group => group.Channels)
                .Map(channel => channel.Channel.Id)
                .Distinct()
                .Count.ShouldBe(plan.Channels, $"seed {seed}");

            var after = GuildState.Applied(layout, plan);
            var edited = toSet(plan.Edits.Map(edit => edit.Channel.Id));
            SettingsDiagnostics
                .Check(layout, after, references, [])
                .Findings.Choose(finding =>
                    finding is SettingFinding.LogChannelCannotPost { Remedy: Remedy.Automatic } post
                        ? Some(post.Channel.Id)
                        : None
                )
                .Filter(channel => !edited.Contains(channel))
                .ShouldBeEmpty($"seed {seed}: every automatic finding has an edit");
            var trimmed = plan.Trimmed.Map(bit => (bit.Channel.Id, bit.Permission));
            var blocked = toSet(plan.Blocked.Map(entry => entry.Channel.Id));
            foreach (
                var log in references.Choose(reference =>
                    reference is SettingReference.Log found ? Some(found) : None
                )
            )
            {
                var channel = after
                    .Channel(log.Channel)
                    .Map(found => found.Channel)
                    .IfNone(() =>
                        throw new InvalidOperationException("A log channel is in the layout.")
                    );
                if (blocked.Contains(channel.Id))
                    continue;

                var needs = LogChannelRules.Needs(log.Type, channel.Type);
                var groupTrimmed = toSet(trimmed.Map(entry => entry.Permission));
                LogChannelRules
                    .Lacks(after, channel, needs)
                    .Filter(bit =>
                        !groupTrimmed.Contains(bit)
                        && !LogChannelRules.Lacks(layout, channel, needs).IsEmpty
                        && bit is not (DiscordPermission.ViewChannel or DiscordPermission.Connect)
                    )
                    .ShouldBeEmpty($"seed {seed}: {log}");
            }
        }
    }
}

public sealed class RecentProblemsWordingTests
{
    private static RecentProblem Problem(bool automatic, int count = 4) =>
        new(
            SettingsData.Recorded(new IssueCheck.None()) with
            {
                Summary = "I can't post the delete log in <#300>.",
                Count = count,
                LastSeen = new DateTimeOffset(2026, 12, 13, 14, 5, 0, TimeSpan.Zero),
            },
            IssueStatus.Holds,
            automatic
        );

    [Fact]
    public void An_automatic_problem_says_to_run_fix_with_when_and_how_often() =>
        DiagnosticsEmbeds
            .RecentLine(Problem(true), TextStyle.Markdown, false)
            .ShouldBe(
                "I can't post the delete log in <#300>. *Fix automatically:* run `/Diagnostics Fix`. — last seen "
                    + "<t:1797170700:R>, 4 times."
            );

    [Fact]
    public void A_by_hand_problem_gives_its_fix_and_the_file_gives_the_date() =>
        DiagnosticsEmbeds
            .RecentLine(Problem(false, 1), TextStyle.Markdown, true)
            .ShouldBe(
                "I can't post the delete log in <#300>. *Fix by hand:* give my role **Manage Messages**. — last "
                    + "seen 2026-12-13 14:05 UTC."
            );

    [Fact]
    public void The_section_says_how_many_were_cleared()
    {
        var cleared = SettingsData.Recorded(new IssueCheck.None());

        DiagnosticsEmbeds
            .Recent(new RecentProblems([], [cleared, cleared]), TextStyle.Markdown, false)
            .ShouldBe("### Recent problems\nCleared 2 problems that are fixed now.");
        DiagnosticsEmbeds
            .Recent(new RecentProblems([Problem(true)], [cleared]), TextStyle.Markdown, false)
            .ShouldStartWith(
                "### Recent problems\nProblems I ran into in the past week that are still there, newest "
                    + "first. I cleared 1 that is fixed now.\n- I can't post"
            );
        DiagnosticsEmbeds.Recent(RecentProblems.None, TextStyle.Markdown, false).ShouldBeEmpty();
    }

    [Fact]
    public void Recent_problems_make_the_report_yellow_and_leftovers_alone_do_not()
    {
        var section = new DiagnosticsSection(
            Module.General,
            0,
            0,
            [],
            "- 1 setting names …",
            string.Empty
        );
        var report = new Diagnosis(
            Guild([]),
            [new ModuleDiagnosis(section, section)],
            [],
            FixPlan.Empty
        );

        CheckDiagnostics.Summary(report).Color!.Value.ShouldBe(GrimoireColor.Green);
        CheckDiagnostics
            .Summary(report with { Recent = new RecentProblems([Problem(false)], []) })
            .Color!.Value.ShouldBe(GrimoireColor.Yellow);
    }
}

public sealed class SettingsDiagnosticsWordingTests
{
    private static readonly ChannelSnapshot _logChannel = new(
        SettingsData.Logs,
        Some(TestGuild),
        "mod-logs",
        DiscordChannelType.Text,
        None
    );

    [Fact]
    public void A_log_the_bot_cannot_post_in_by_hand() =>
        SettingsDiagnosticsEmbeds
            .Line(
                new SettingFinding.LogChannelCannotPost(
                    SettingsData.Log(GuildLogType.BulkMessageDeleted, SettingsData.Logs),
                    _logChannel,
                    [DiscordPermission.AttachFiles],
                    new Remedy.GrantIn(SettingsData.Logs, [DiscordPermission.AttachFiles])
                ),
                TextStyle.Markdown
            )
            .ShouldBe(
                "I can't post the bulk delete log in <#300>: I need **Attach Files** there. *Fix by hand:* in <#300>, "
                    + "open **Edit Channel > Permissions**, select my role, adding it with **+** if it isn't listed, and "
                    + "set **Attach Files** to allow (**✓**)."
            );

    [Fact]
    public void An_automatic_log_finding() =>
        SettingsDiagnosticsEmbeds
            .Line(
                new SettingFinding.LogChannelCannotPost(
                    SettingsData.Log(GuildLogType.MessageDeleted, SettingsData.Logs),
                    _logChannel,
                    [DiscordPermission.EmbedLinks, DiscordPermission.AttachFiles],
                    new Remedy.Automatic()
                ),
                TextStyle.Markdown
            )
            .ShouldBe(
                "I can't post the delete log in <#300>: I need **Embed Links** and **Attach Files** there. "
                    + "*Fix automatically:* run `/Diagnostics Fix`."
            );

    [Fact]
    public void A_gone_log_and_the_user_command_channel_are_chosen_again()
    {
        SettingsDiagnosticsEmbeds
            .Line(
                new SettingFinding.LogChannelGone(
                    SettingsData.Log(GuildLogType.Leveling, SettingsData.Deleted)
                ),
                TextStyle.Markdown
            )
            .ShouldBe(
                "The level-up log's channel no longer exists. *Fix by hand:* choose another channel with "
                    + "`/LevelSettings LogSet`, or turn the setting off."
            );
        SettingsDiagnosticsEmbeds
            .Line(
                new SettingFinding.UserCommandChannelGone(
                    new SettingReference.UserCommandChannel(SettingsData.Deleted)
                ),
                TextStyle.Markdown
            )
            .ShouldBe(
                "The user command channel no longer exists. *Fix by hand:* choose another channel with "
                    + "`/GeneralSettings UserCommands`, or turn the setting off."
            );
    }

    [Fact]
    public void Reward_roles()
    {
        var veteran = RoleOf(SettingsData.Veteran, "Veteran", 4, DiscordPermissions.None);
        var reward = new SettingReference.Reward(SettingsData.Veteran, 20);

        SettingsDiagnosticsEmbeds
            .Line(new SettingFinding.RewardRoleAboveBot(reward, veteran), TextStyle.Markdown)
            .ShouldBe(
                "I can't give <@&60> (the level 20 reward): it's at or above my highest role. *Fix by hand:* in **Server "
                    + "Settings > Roles**, drag my role above **<@&60>**."
            );
        SettingsDiagnosticsEmbeds
            .Line(new SettingFinding.RewardRoleManaged(reward, veteran), TextStyle.Markdown)
            .ShouldBe(
                "<@&60> (the level 20 reward) is managed by an integration, so nobody can give it. *Fix by hand:* "
                    + "remove the reward with `/Rewards Remove`."
            );
    }

    [Fact]
    public void Leftovers_in_one_line_and_by_id_in_the_file()
    {
        Seq<SettingReference> leftovers =
        [
            new SettingReference.Reward(new RoleId(123456), 20),
            new SettingReference.Entry(
                SettingsCollection.XpExclusions,
                new EntryTarget.Channel(new ChannelId(77))
            ),
        ];

        SettingsDiagnosticsEmbeds
            .LeftoverLine(leftovers)
            .ShouldBe(
                "2 settings name channels or roles that no longer exist: 1 reward, 1 XP exclusion. They do nothing."
            );
        SettingsDiagnosticsEmbeds
            .Leftover(leftovers[0], TextStyle.Markdown)
            .ShouldBe("Reward at level 20: role `123456` (deleted)");
        SettingsDiagnosticsEmbeds
            .Leftover(leftovers[1], TextStyle.Markdown)
            .ShouldBe("XP exclusion: channel `77` (deleted)");
    }

    [Fact]
    public void Append_joins_counts_kinds_summaries_and_details()
    {
        var first = new DiagnosticsSection(Module.Moderation, 1, 1, ["a"], "one", "d1\n");
        var second = new DiagnosticsSection(Module.Moderation, 2, 0, ["b", "c"], "two", "d2\n");

        first
            .Append(second)
            .ShouldBe(
                new DiagnosticsSection(
                    Module.Moderation,
                    3,
                    1,
                    ["a", "b", "c"],
                    "one\n\ntwo",
                    "d1\nd2\n"
                )
            );
        first.Append(second with { Summary = string.Empty }).Summary.ShouldBe("one");
    }
}

public sealed class SettingsReportTests
{
    private static readonly ConfiguredSettings _off = new(
        GeneralConfig.Empty,
        None,
        None,
        None,
        None,
        None,
        None
    );

    private static readonly ConfiguredSettings _levelingOn = _off with
    {
        Leveling = Some((LevelingConfig.Empty, LevelRewards.Empty, XpExclusions.Empty)),
    };

    private static readonly SettingReference.Reward _gone = new(new RoleId(999), 30);

    private static GuildState State(
        ConfiguredSettings settings,
        params SettingReference[] references
    ) =>
        new(
            SettingsData.Layout(SettingsData.PostsLogs),
            settings,
            toSeq(references),
            HashMap<ChannelId, ChannelLookup>(),
            []
        );

    [Fact]
    public void A_module_without_settings_has_nothing_set_up_and_one_with_them_no_problems()
    {
        var state = State(_levelingOn, new SettingReference.Reward(SettingsData.Veteran, 5));

        SettingsDiagnosticsEmbeds
            .Module(Module.General, state, SettingsResult.Empty)
            .Embed.Summary.ShouldBe(SettingsDiagnosticsEmbeds.NothingSetUp);
        SettingsDiagnosticsEmbeds
            .Module(Module.Leveling, state, SettingsResult.Empty)
            .Embed.Summary.ShouldBe(SettingsDiagnosticsEmbeds.NoProblems);
        SettingsDiagnosticsEmbeds
            .Module(Module.Leveling, state, SettingsResult.Empty)
            .Embed.Details.ShouldBeEmpty();
    }

    [Fact]
    public void A_section_lists_its_problems_then_its_leftovers_and_the_file_lists_them_by_id()
    {
        var booster = new RoleSnapshot(
            SettingsData.Booster,
            TestGuild,
            "Booster",
            6,
            DiscordPermissions.None,
            true
        );
        var reward = new SettingReference.Reward(SettingsData.Booster, 10);
        var result = new SettingsResult(
            [],
            [new SettingFinding.RewardRoleManaged(reward, booster)],
            [_gone]
        );

        var section = SettingsDiagnosticsEmbeds
            .Module(Module.Leveling, State(_levelingOn, reward, _gone), result)
            .Embed;

        section.Summary.ShouldBe(
            "- <@&61> (the level 10 reward) is managed by an integration, so nobody can give it. "
                + "*Fix by hand:* remove the reward with `/Rewards Remove`.\n"
                + "- 1 setting names a channel or role that no longer exists: 1 reward. It does nothing."
        );
        section.Details.ShouldBe(
            "### Leveling: left over\n\n- Reward at level 30: role `999` (deleted)\n\n"
        );
        section.Kinds.ShouldBe(["reward_role_managed"]);
    }

    [Fact]
    public void Moderations_section_is_kept_as_it_is_without_settings_problems_and_gains_them_otherwise()
    {
        var moderation = new DiagnosticsSection(
            Module.Moderation,
            0,
            0,
            [],
            "Mute role fine.",
            string.Empty
        );
        var diagnosis = new ModuleDiagnosis(moderation, moderation);
        var ignored = new SettingReference.Entry(
            SettingsCollection.DiagnosticsIgnores,
            new EntryTarget.Role(new RoleId(999))
        );

        GuildDiagnostics
            .WithPart(Module.Moderation, diagnosis, State(_off), SettingsResult.Empty)
            .ShouldBeSameAs(diagnosis);
        GuildDiagnostics
            .WithPart(
                Module.Moderation,
                diagnosis,
                State(_off, ignored),
                new SettingsResult([], [], [ignored])
            )
            .Embed.Summary.ShouldBe(
                "Mute role fine.\n\n- 1 setting names a channel or role that no longer exists: 1 "
                    + "ignored role. It does nothing."
            );
    }

    [Fact]
    public void The_leveling_setup_problem() =>
        SettingsDiagnosticsEmbeds
            .Lines(
                new SettingsResult([SettingsSetupFinding.LevelingBotMissingManageRoles], [], []),
                TextStyle.Markdown
            )
            .ShouldBe([
                "I don't have **Manage Roles**, so I can't give the level rewards. *Fix by hand:* in "
                    + "**Server Settings > Roles**, open my role, then **Permissions**, and turn on **Manage Roles**.",
            ]);

    [Theory]
    [InlineData(DiscordChannelType.Category, "category")]
    [InlineData(DiscordChannelType.GuildForum, "forum")]
    [InlineData(DiscordChannelType.GuildMedia, "media channel")]
    [InlineData(DiscordChannelType.Directory, "directory channel")]
    [InlineData(DiscordChannelType.Group, "channel")]
    public void A_log_that_cannot_hold_messages_names_the_kind_of_channel(
        DiscordChannelType type,
        string kind
    ) =>
        SettingsDiagnosticsEmbeds
            .Line(
                new SettingFinding.LogChannelCannotHoldMessages(
                    SettingsData.Log(GuildLogType.MessageDeleted, SettingsData.Logs),
                    new ChannelSnapshot(SettingsData.Logs, Some(TestGuild), "x", type, None)
                ),
                TextStyle.Markdown
            )
            .ShouldStartWith(
                $"The delete log is set to <#300>, a {kind}, which can't hold messages. *Fix by hand:* choose "
                    + "another channel with "
            );

    [Theory]
    [InlineData(
        SettingsCollection.MessageLogOverrides,
        "message log override",
        "Message log override"
    )]
    [InlineData(
        SettingsCollection.SpamFilterOverrides,
        "spam filter override",
        "Spam filter override"
    )]
    [InlineData(SettingsCollection.XpExclusions, "XP exclusion", "XP exclusion")]
    [InlineData(
        SettingsCollection.DiagnosticsIgnores,
        "ignored role",
        "Ignored by the diagnostics"
    )]
    public void Each_collections_leftover_is_named(
        SettingsCollection collection,
        string noun,
        string title
    )
    {
        var channel = new SettingReference.Entry(
            collection,
            new EntryTarget.Channel(new ChannelId(5))
        );
        var role = new SettingReference.Entry(collection, new EntryTarget.Role(new RoleId(6)));

        SettingsDiagnosticsEmbeds
            .LeftoverLine([channel])
            .ShouldBe(
                $"1 setting names a channel or role that no longer exists: 1 {noun}. It does nothing."
            );
        SettingsDiagnosticsEmbeds
            .Leftover(channel, TextStyle.Markdown)
            .ShouldBe($"{title}: channel `5` (deleted)");
        SettingsDiagnosticsEmbeds
            .Leftover(role, TextStyle.Markdown)
            .ShouldBe($"{title}: role `6` (deleted)");
        SettingsDiagnosticsEmbeds.LeftoverLine([]).ShouldBeEmpty();
    }

    [Fact]
    public void The_report_totals_add_up_every_modules_problems()
    {
        var section = new DiagnosticsSection(Module.General, 3, 1, [], "x", string.Empty);
        var diagnosis = new Diagnosis(
            Guild([]),
            [
                new ModuleDiagnosis(section, section),
                new ModuleDiagnosis(section with { Module = Module.Leveling }, section),
            ],
            [],
            FixPlan.Empty
        );

        diagnosis.Automatic.ShouldBe(2);
        section.Append(section).Automatic.ShouldBe(2);
        DiagnosticsTelemetry
            .Tags(State(_off), diagnosis)
            .Items.Map(tag => $"{tag.Name}={tag.Value}")
            .ShouldContain("grimoire.diagnostics.by_hand=4");
    }

    [Fact]
    public void A_log_is_repaired_in_its_own_channel_unless_it_is_a_thread()
    {
        var inCategory = Channel(
            SettingsData.Logs,
            DiscordChannelType.Text,
            Some(SettingsData.Category),
            Role(BotRole, deny: Only(DiscordPermission.EmbedLinks))
        );
        var layout = Guild(
            [Channel(SettingsData.Category, DiscordChannelType.Category, None), inCategory],
            SettingsData.WithRewards,
            SettingsData.PostsLogs
        );
        var thread = new ChannelSnapshot(
            SettingsData.Thread,
            Some(TestGuild),
            "t",
            DiscordChannelType.PublicThread,
            Some(SettingsData.Logs)
        );
        var state = new GuildState(
            layout,
            _off,
            [
                SettingsData.Log(GuildLogType.MessageDeleted, SettingsData.Logs),
                SettingsData.Log(GuildLogType.MessageEdited, SettingsData.Thread),
            ],
            HashMap((SettingsData.Thread, new ChannelLookup.Found(thread).As())),
            []
        );

        state.Logs.Map(log => log.At).ShouldBe([SettingsData.Logs, SettingsData.Logs]);
        SettingsDiagnostics.Where(layout, inCategory.Channel).ShouldBe(SettingsData.Logs);
    }

    [Fact]
    public void A_user_command_channel_that_exists_is_neither_a_problem_nor_a_leftover() =>
        SettingsData
            .Checked(
                SettingsData.Layout(DiscordPermissions.None),
                [new SettingReference.UserCommandChannel(SettingsData.Logs)]
            )
            .ShouldBe(SettingsResult.Empty);
}
