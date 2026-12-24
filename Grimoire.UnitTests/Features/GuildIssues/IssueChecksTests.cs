// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json;
using DSharpPlus.Entities;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Features.Shared.SettingsCleanup;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Diagnostics.DiagnosticsTestData;

namespace Grimoire.UnitTests.Features.GuildIssues;

public sealed class IssueChecksTests
{
    private static readonly RoleId _highRole = new(60);
    private static readonly RoleId _managedRole = new(70);

    private static readonly DiscordPermissions _poster = Only(
        DiscordPermission.ViewChannel,
        DiscordPermission.SendMessages,
        DiscordPermission.EmbedLinks,
        DiscordPermission.AttachFiles,
        DiscordPermission.ManageRoles
    );

    public static readonly TheoryData<IssueCheck> EveryCheck =
    [
        new IssueCheck.LogPostable(GuildLogType.AvatarUpdated),
        new IssueCheck.PermissionsIn(
            new ChannelId(18446744073709551615),
            [DiscordPermission.ViewChannel, DiscordPermission.SendThreadMessages]
        ),
        new IssueCheck.PermissionInServer(DiscordPermission.ViewAuditLog),
        new IssueCheck.CanLock(new ChannelId(123)),
        new IssueCheck.MuteRoleUsable(),
        new IssueCheck.RewardsGiveable(),
        new IssueCheck.SetAgain([
            new RemovedSetting.Log(GuildLogType.Moderation),
            new RemovedSetting.UserCommandChannel(),
            new RemovedSetting.MuteRole(),
            new RemovedSetting.Reward(20),
            new RemovedSetting.Entry(SettingsCollection.XpExclusions),
        ]),
        new IssueCheck.SetAgain([]),
        new IssueCheck.None(),
    ];

    private static Seq<RoleSnapshot> WithRewardRoles =>
        Roles()
        + Seq(
            RoleOf(_highRole, "High", 12, DiscordPermissions.None),
            RoleOf(_managedRole, "Booster", 3, DiscordPermissions.None) with
            {
                IsManaged = true,
            }
        );

    private static ConfiguredSettings AllOn => SettingSamples.With(GeneralConfig.Empty);

    private static GuildLayout Layout(
        DiscordPermissions bot,
        params OverwriteSnapshot[] overwrites
    ) => Guild([Channel(DiscordChannelType.Text, overwrites)], WithRewardRoles, bot);

    private static ConfiguredSettings DeleteLogIn(ChannelId channel) =>
        SettingSamples.With(
            MessageLogConfig.Empty.WithLogChannel(GuildLogType.MessageDeleted, channel)
        );

    private static IssueStatus Status(
        IssueCheck check,
        GuildLayout layout,
        ConfiguredSettings settings
    ) => IssueChecks.StillHolds(check, layout, settings);

    [Fact]
    public void A_server_permission_holds_until_the_bot_has_it()
    {
        var check = new IssueCheck.PermissionInServer(DiscordPermission.ViewAuditLog);

        Status(check, Layout(_poster), AllOn).ShouldBe(IssueStatus.Holds);
        Status(check, Layout(_poster | Only(DiscordPermission.ViewAuditLog)), AllOn)
            .ShouldBe(IssueStatus.Resolved);
        Status(check, Layout(Only(DiscordPermission.Administrator)), AllOn)
            .ShouldBe(IssueStatus.Resolved);
    }

    [Fact]
    public void A_channel_permission_holds_until_the_bot_has_it_there()
    {
        var check = new IssueCheck.PermissionsIn(General, [DiscordPermission.ManageMessages]);

        Status(check, Layout(_poster), AllOn).ShouldBe(IssueStatus.Holds);
        Status(check, Layout(_poster, BotMember(Only(DiscordPermission.ManageMessages))), AllOn)
            .ShouldBe(IssueStatus.Resolved);
    }

    [Fact]
    public void A_channel_the_layout_does_not_hold_is_unknown() =>
        Status(
                new IssueCheck.PermissionsIn(new ChannelId(999), [DiscordPermission.ViewChannel]),
                Layout(_poster),
                AllOn
            )
            .ShouldBe(IssueStatus.Unknown);

    [Fact]
    public void A_log_holds_while_the_bot_cannot_post_in_its_channel()
    {
        var check = new IssueCheck.LogPostable(GuildLogType.MessageDeleted);

        Status(
                check,
                Layout(_poster, Role(BotRole, deny: Only(DiscordPermission.EmbedLinks))),
                DeleteLogIn(General)
            )
            .ShouldBe(IssueStatus.Holds);
        Status(check, Layout(_poster), DeleteLogIn(General)).ShouldBe(IssueStatus.Resolved);
    }

    [Fact]
    public void A_log_that_is_off_or_whose_module_is_off_is_resolved()
    {
        var check = new IssueCheck.LogPostable(GuildLogType.MessageDeleted);
        var hidden = Layout(_poster, Role(Everyone, deny: See), Role(BotRole, deny: See));

        Status(check, hidden, AllOn).ShouldBe(IssueStatus.Resolved);
        Status(check, hidden, DeleteLogIn(General) with { MessageLog = None })
            .ShouldBe(IssueStatus.Resolved);
    }

    [Fact]
    public void A_log_in_a_channel_the_layout_does_not_hold_is_unknown() =>
        Status(
                new IssueCheck.LogPostable(GuildLogType.MessageDeleted),
                Layout(_poster),
                DeleteLogIn(new ChannelId(999))
            )
            .ShouldBe(IssueStatus.Unknown);

    [Fact]
    public void A_lock_holds_until_the_bot_can_lock_the_channel()
    {
        var check = new IssueCheck.CanLock(General);
        var withoutManageRoles = Only(
            DiscordPermission.ViewChannel,
            DiscordPermission.SendMessages
        );

        Status(check, Layout(withoutManageRoles), AllOn).ShouldBe(IssueStatus.Holds);
        Status(check, Layout(Only(DiscordPermission.Administrator)), AllOn)
            .ShouldBe(IssueStatus.Resolved);
        Status(check, Layout(withoutManageRoles), AllOn with { Moderation = None })
            .ShouldBe(IssueStatus.Resolved);
        Status(new IssueCheck.CanLock(new ChannelId(999)), Layout(withoutManageRoles), AllOn)
            .ShouldBe(IssueStatus.Unknown);
    }

    [Fact]
    public void The_mute_role_holds_until_it_is_set_exists_and_can_be_given()
    {
        var check = new IssueCheck.MuteRoleUsable();
        static ConfiguredSettings Mute(RoleId? role) =>
            SettingSamples.With(ModerationConfig.Empty with { MuteRole = role });

        Status(check, Layout(_poster), Mute(null)).ShouldBe(IssueStatus.Holds);
        Status(check, Layout(_poster), Mute(new RoleId(999))).ShouldBe(IssueStatus.Holds);
        Status(check, Layout(_poster), Mute(_highRole)).ShouldBe(IssueStatus.Holds);
        Status(check, Layout(Only(DiscordPermission.ViewChannel)), Mute(MuteRole))
            .ShouldBe(IssueStatus.Holds);
        Status(check, Layout(_poster), Mute(MuteRole)).ShouldBe(IssueStatus.Resolved);
        Status(check, Layout(_poster), Mute(null) with { Moderation = None })
            .ShouldBe(IssueStatus.Resolved);
    }

    [Fact]
    public void Rewards_hold_while_any_existing_reward_role_cannot_be_given()
    {
        var check = new IssueCheck.RewardsGiveable();

        static ConfiguredSettings Rewards(params RoleId[] roles) =>
            SettingSamples.With(
                roles
                    .Select(
                        (role, index) => new RewardEntry(role, Level.FromDatabase(index + 1), None)
                    )
                    .Aggregate(LevelRewards.Empty, (rewards, entry) => rewards.Set(entry).Document)
            );

        Status(check, Layout(_poster), Rewards(MemberRole, _highRole)).ShouldBe(IssueStatus.Holds);
        Status(check, Layout(_poster), Rewards(_managedRole)).ShouldBe(IssueStatus.Holds);
        Status(check, Layout(_poster), Rewards(MemberRole, new RoleId(999)))
            .ShouldBe(IssueStatus.Resolved);
        Status(check, Layout(_poster), Rewards(_highRole) with { Leveling = None })
            .ShouldBe(IssueStatus.Resolved);
    }

    [Fact]
    public void A_cleanup_notice_is_resolved_once_every_setting_is_set_again()
    {
        var check = new IssueCheck.SetAgain([
            new RemovedSetting.Log(GuildLogType.MessageDeleted),
            new RemovedSetting.UserCommandChannel(),
        ]);
        var logSet = DeleteLogIn(new ChannelId(5));

        Status(check, Layout(_poster), logSet).ShouldBe(IssueStatus.Holds);
        Status(
                check,
                Layout(_poster),
                logSet with
                {
                    General = GeneralConfig.Empty with { UserCommandChannel = new ChannelId(6) },
                }
            )
            .ShouldBe(IssueStatus.Resolved);
        Status(
                check,
                Layout(_poster),
                AllOn with
                {
                    MessageLog = None,
                    General = GeneralConfig.Empty with { UserCommandChannel = new ChannelId(6) },
                }
            )
            .ShouldBe(IssueStatus.Resolved);
    }

    [Fact]
    public void A_turned_off_moderation_log_holds_until_it_is_set_again()
    {
        var check = new IssueCheck.SetAgain([new RemovedSetting.Log(GuildLogType.Moderation)]);

        Status(check, Layout(_poster), AllOn).ShouldBe(IssueStatus.Holds);
        Status(
                check,
                Layout(_poster),
                SettingSamples.With(
                    GeneralConfig.Empty.WithLogChannel(GuildLogType.Moderation, new ChannelId(5))
                )
            )
            .ShouldBe(IssueStatus.Resolved);
    }

    [Fact]
    public void A_cleared_mute_role_is_resolved_once_one_is_set()
    {
        var check = new IssueCheck.SetAgain([new RemovedSetting.MuteRole()]);

        Status(check, Layout(_poster), AllOn).ShouldBe(IssueStatus.Holds);
        Status(
                check,
                Layout(_poster),
                SettingSamples.With(ModerationConfig.Empty with { MuteRole = MuteRole })
            )
            .ShouldBe(IssueStatus.Resolved);
    }

    [Fact]
    public void A_notice_with_nothing_to_set_again_ages_out() =>
        Status(new IssueCheck.SetAgain([new RemovedSetting.Reward(20)]), Layout(_poster), AllOn)
            .ShouldBe(IssueStatus.Unknown);

    [Fact]
    public void An_issue_that_cannot_be_checked_is_unknown() =>
        Status(new IssueCheck.None(), Layout(_poster), AllOn).ShouldBe(IssueStatus.Unknown);

    [Theory]
    [MemberData(nameof(EveryCheck))]
    public void Every_check_round_trips_through_json(IssueCheck check) =>
        Parse(Json(check)).ShouldBe(check);

    [Fact]
    public void The_json_names_the_case_and_writes_ids_as_strings_and_enums_by_name() =>
        Json(new IssueCheck.PermissionsIn(new ChannelId(7), [DiscordPermission.ManageMessages]))
            .ShouldBe(
                """{"kind":"PermissionsIn","Channel":"7","Permissions":["ManageMessages"]}"""
            );

    [Fact]
    public void A_check_parses_with_its_discriminator_anywhere_as_jsonb_stores_it() =>
        Parse("""{"Channel": "7", "Permissions": ["ManageMessages"], "kind": "PermissionsIn"}""")
            .ShouldBe(
                new IssueCheck.PermissionsIn(new ChannelId(7), [DiscordPermission.ManageMessages])
            );

    [Fact]
    public void A_removed_setting_is_written_without_its_derived_flag() =>
        Json(new IssueCheck.SetAgain([new RemovedSetting.MuteRole()]))
            .ShouldBe("""{"kind":"SetAgain","Removed":[{"kind":"MuteRole"}]}""");

    [Fact]
    public void A_stored_null_is_a_defect() =>
        Should
            .Throw<InvariantViolationException>(() => Parse("null"))
            .Message.ShouldBe("A stored issue check is null.");

    [Fact]
    public void The_live_options_read_what_they_write() =>
        IssueCheckJson
            .Parse(IssueCheckJson.Serialize(new IssueCheck.CanLock(new ChannelId(7))))
            .ShouldBe(new IssueCheck.CanLock(new ChannelId(7)));

    private static string Json(IssueCheck check) =>
        JsonSerializer.Serialize(check, IssueCheckJson.NewOptions());

    private static IssueCheck Parse(string json) =>
        IssueCheckJson.Parse(json, IssueCheckJson.NewOptions());
}

public sealed class RewardRefusalsTests
{
    private static RoleSnapshot Reward(int position, bool managed = false) =>
        RoleOf(new RoleId(60), "Reward", position, DiscordPermissions.None) with
        {
            IsManaged = managed,
        };

    [Fact]
    public void Without_manage_roles_that_is_the_reason_whatever_else_holds() =>
        RewardRefusals
            .Of(Bot(Only(DiscordPermission.ViewChannel)), Reward(12, true))
            .ShouldBe(RewardRefusal.NoManageRoles);

    [Fact]
    public void A_managed_role_comes_before_its_rank() =>
        RewardRefusals
            .Of(Bot(Only(DiscordPermission.ManageRoles)), Reward(12, true))
            .ShouldBe(RewardRefusal.Managed);

    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    public void A_role_at_or_above_the_bots_highest_is_refused(int position) =>
        RewardRefusals
            .Of(Bot(Only(DiscordPermission.ManageRoles)), Reward(position))
            .ShouldBe(RewardRefusal.AtOrAboveBot);

    [Fact]
    public void Nothing_stopping_it_now_is_unknown() =>
        RewardRefusals
            .Of(Bot(Only(DiscordPermission.ManageRoles)), Reward(9))
            .ShouldBe(RewardRefusal.Unknown);

    [Fact]
    public void An_administrator_has_manage_roles() =>
        RewardRefusals
            .Of(Bot(Only(DiscordPermission.Administrator)), Reward(9))
            .ShouldBe(RewardRefusal.Unknown);
}
