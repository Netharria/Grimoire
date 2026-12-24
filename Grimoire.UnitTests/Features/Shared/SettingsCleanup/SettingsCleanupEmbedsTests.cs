// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.SettingsCleanup;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Shared.SettingsCleanup;

public sealed class SettingsCleanupEmbedsTests
{
    private static readonly GuildId _guild = new(10);
    private static readonly ModeratorId _bot = new(2);

    private static DeletedChannel Channel(Option<string> name, bool thread = false) =>
        new(_guild, new ChannelId(123456), name, _bot, thread);

    private static DeletedRole Role(Option<string> name) =>
        new(_guild, new RoleId(400), name, _bot);

    private static Seq<RemovedSetting> Entries(params SettingsCollection[] collections) =>
        toSeq(collections).Map(collection => new RemovedSetting.Entry(collection).As());

    [Fact]
    public void One_log_is_the_subject_with_the_channels_name()
    {
        var issue = SettingsCleanupEmbeds.Issue(
            Channel("old-logs"),
            [new RemovedSetting.Log(GuildLogType.MessageDeleted)]
        );

        issue.GuildId.ShouldBe(_guild);
        issue.Code.ShouldBe("settings.removed:123456");
        issue.Summary.ShouldBe(
            "The delete log channel (#old-logs) was deleted, so I turned off the delete log."
        );
        issue.SuggestedFix.ShouldBe("Choose another channel with `/Log Message Set`.");
    }

    [Fact]
    public void Two_logs_and_an_override_name_the_channel_for_both() =>
        SettingsCleanupEmbeds
            .Issue(
                Channel("old-logs"),
                [
                    new RemovedSetting.Log(GuildLogType.MessageDeleted),
                    new RemovedSetting.Log(GuildLogType.MessageEdited),
                    new RemovedSetting.Entry(SettingsCollection.MessageLogOverrides),
                ]
            )
            .Summary.ShouldBe(
                "The channel for the delete log and the edit log (#old-logs) was deleted, so I turned off the "
                    + "delete log and the edit log, and removed its message log override."
            );

    [Fact]
    public void Without_a_name_there_are_no_parentheses() =>
        SettingsCleanupEmbeds
            .Line(Channel(None), [new RemovedSetting.Log(GuildLogType.Leveling)])
            .ShouldBe("The level-up log channel was deleted, so I turned off the level-up log.");

    [Fact]
    public void A_thread_is_called_a_thread() =>
        SettingsCleanupEmbeds
            .Line(Channel("help", true), [new RemovedSetting.Log(GuildLogType.Leveling)])
            .ShouldBe(
                "The level-up log thread (#help) was deleted, so I turned off the level-up log."
            );

    [Fact]
    public void Logs_of_two_commands_and_the_user_command_channel_name_each_command()
    {
        Seq<RemovedSetting> removed =
        [
            new RemovedSetting.Log(GuildLogType.Moderation),
            new RemovedSetting.UserCommandChannel(),
            new RemovedSetting.Log(GuildLogType.UserJoined),
        ];

        SettingsCleanupEmbeds
            .Line(Channel("mod"), removed)
            .ShouldBe(
                "The channel for the moderation log and the join log (#mod) was deleted, so I turned off the moderation "
                    + "log and the join log, and cleared the user command channel."
            );
        SettingsCleanupEmbeds
            .Fix(removed)
            .ShouldBe(
                "Choose another channel with `/GeneralSettings ModLogChannel`, "
                    + "`/GeneralSettings UserCommands` and `/Log User Set`."
            );
    }

    [Fact]
    public void The_user_command_channel_alone_is_the_subject() =>
        SettingsCleanupEmbeds
            .Line(Channel("bot"), [new RemovedSetting.UserCommandChannel()])
            .ShouldBe("The user command channel (#bot) was deleted, so I cleared that setting.");

    [Fact]
    public void The_mute_role_alone_says_there_is_none_now()
    {
        var issue = SettingsCleanupEmbeds.Issue(Role("Muted"), [new RemovedSetting.MuteRole()]);

        issue.Summary.ShouldBe("The mute role (@Muted) was deleted, so there's no mute role now.");
        issue.SuggestedFix.ShouldBe(
            "Run `/Mutes Create` to make a mute role, or `/Mutes Set` to choose one."
        );
    }

    [Fact]
    public void The_mute_role_with_more_lists_them() =>
        SettingsCleanupEmbeds
            .Line(
                Role("Muted"),
                [new RemovedSetting.MuteRole(), .. Entries(SettingsCollection.DiagnosticsIgnores)]
            )
            .ShouldBe(
                "The mute role (@Muted) was deleted, so I cleared the mute role, and it's no longer ignored by "
                    + "the diagnostics."
            );

    [Fact]
    public void A_reward_is_the_subject_by_its_level()
    {
        SettingsCleanupEmbeds
            .Line(Role("Veteran"), [new RemovedSetting.Reward(20)])
            .ShouldBe(
                "The reward role for level 20 (@Veteran) was deleted, so I removed the reward."
            );
        SettingsCleanupEmbeds
            .Line(
                Role(None),
                [new RemovedSetting.Reward(20), .. Entries(SettingsCollection.XpExclusions)]
            )
            .ShouldBe(
                "The reward role for level 20 was deleted, so I removed the reward and its XP exclusion."
            );
    }

    [Fact]
    public void A_reward_that_was_also_ignored_ends_with_the_ignore_clause() =>
        SettingsCleanupEmbeds
            .Line(
                Role("Temporary"),
                [new RemovedSetting.Reward(20), .. Entries(SettingsCollection.DiagnosticsIgnores)]
            )
            .ShouldBe(
                "The reward role for level 20 (@Temporary) was deleted, so I removed the reward, and it's no "
                    + "longer ignored by the diagnostics."
            );

    [Fact]
    public void One_entry_alone_is_described_and_removed_in_short()
    {
        SettingsCleanupEmbeds
            .Line(Channel("general"), Entries(SettingsCollection.SpamFilterOverrides))
            .ShouldBe(
                "A channel with a spam filter override (#general) was deleted, so I removed the override."
            );
        SettingsCleanupEmbeds
            .Line(Channel(None), Entries(SettingsCollection.XpExclusions))
            .ShouldBe("A channel excluded from XP was deleted, so I removed the exclusion.");
        SettingsCleanupEmbeds
            .Line(Role("Helpers"), Entries(SettingsCollection.DiagnosticsIgnores))
            .ShouldBe(
                "A role ignored by the diagnostics (@Helpers) was deleted, so I removed it from the list."
            );
    }

    [Fact]
    public void Several_entries_alone_are_all_described()
    {
        SettingsCleanupEmbeds
            .Line(
                Channel("general"),
                Entries(SettingsCollection.SpamFilterOverrides, SettingsCollection.XpExclusions)
            )
            .ShouldBe(
                "A channel with a spam filter override and excluded from XP (#general) was deleted, so I "
                    + "removed its spam filter override and its XP exclusion."
            );
        SettingsCleanupEmbeds
            .Line(
                Role("Staff"),
                Entries(SettingsCollection.XpExclusions, SettingsCollection.DiagnosticsIgnores)
            )
            .ShouldBe(
                "A role excluded from XP and ignored by the diagnostics (@Staff) was deleted, so I removed its "
                    + "XP exclusion, and it's no longer ignored by the diagnostics."
            );
    }

    [Fact]
    public void Three_logs_take_commas() =>
        SettingsCleanupEmbeds
            .Sentence(
                "channel",
                None,
                [
                    new RemovedSetting.Log(GuildLogType.UserJoined),
                    new RemovedSetting.Log(GuildLogType.UserLeft),
                    new RemovedSetting.Log(GuildLogType.AvatarUpdated),
                ]
            )
            .ShouldBe(
                "The channel for the join log, the leave log and the avatar log was deleted, so I turned off the "
                    + "join log, the leave log and the avatar log."
            );

    [Fact]
    public void A_scan_line_lists_logs_cleared_settings_rewards_and_counted_entries_in_order() =>
        SettingsScan
            .ScanLine([
                new RemovedSetting.Entry(SettingsCollection.XpExclusions),
                new RemovedSetting.Reward(10),
                new RemovedSetting.Log(GuildLogType.MessageDeleted),
                new RemovedSetting.MuteRole(),
                new RemovedSetting.Entry(SettingsCollection.XpExclusions),
                new RemovedSetting.Reward(5),
                new RemovedSetting.Entry(SettingsCollection.DiagnosticsIgnores),
            ])
            .ShouldBe(
                "Some channels and roles my settings named were deleted while I was offline or their module "
                    + "was off, so I turned off the delete log, cleared the mute role, and removed the level 5 and "
                    + "level 10 rewards, 2 XP exclusions and 1 role ignored by the diagnostics."
            );

    [Fact]
    public void A_scan_line_with_one_entry_is_singular() =>
        SettingsScan
            .ScanLine([new RemovedSetting.Entry(SettingsCollection.SpamFilterOverrides)])
            .ShouldEndWith("so I removed 1 spam filter override.");
}
