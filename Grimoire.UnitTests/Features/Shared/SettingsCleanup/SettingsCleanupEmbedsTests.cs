// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Shared.SettingsCleanup;

public sealed class SettingsCleanupEmbedsTests
{
    private static readonly GuildId Guild = new(10);
    private static readonly ModeratorId Bot = new(2);

    private static DeletedChannel Channel(Option<string> name, bool thread = false) =>
        new(Guild, new ChannelId(123456), name, Bot, thread);

    private static readonly DeletedRole Veteran = new(Guild, new RoleId(400), "Veteran", Bot);

    [Fact]
    public void Two_logs_and_an_override_are_one_issue_that_names_the_channel_by_id()
    {
        var issue = SettingsCleanupEmbeds.Issue(Channel("old-logs"), [
            new RemovedSetting.Log(GuildLogType.MessageDeleted), new RemovedSetting.Log(GuildLogType.MessageEdited),
            new RemovedSetting.Entry(SettingsCollection.MessageLogOverrides)
        ]);

        issue.GuildId.ShouldBe(Guild);
        issue.Code.ShouldBe("settings.removed:123456");
        issue.Summary.ShouldBe("The channel `123456` was deleted, so I turned off the delete log and the edit log, "
                               + "and removed its message log override.");
        issue.SuggestedFix.ShouldBe("Choose another channel with `/Log Message Set`.");
        issue.Summary.ShouldNotContain("old-logs");
    }

    [Fact]
    public void Logs_of_two_commands_and_the_user_command_channel_name_each_command()
    {
        var removed = Seq<RemovedSetting>(new RemovedSetting.Log(GuildLogType.Moderation),
            new RemovedSetting.UserCommandChannel(), new RemovedSetting.Log(GuildLogType.UserJoined));

        SettingsCleanupEmbeds.Issue(Channel(None), removed).Summary.ShouldBe(
            "The channel `123456` was deleted, so I turned off the moderation log and the join log, and cleared the "
            + "user command channel.");
        SettingsCleanupEmbeds.Fix(removed).ShouldBe("Choose another channel with `/GeneralSettings ModLogChannel`, "
                                                    + "`/GeneralSettings UserCommands` and `/Log User Set`.");
    }

    [Fact]
    public void The_mute_role_alone_says_there_is_none_now()
    {
        var issue = SettingsCleanupEmbeds.Issue(Veteran, [new RemovedSetting.MuteRole()]);

        issue.Summary.ShouldBe("The mute role (`400`) was deleted, so there's no mute role now.");
        issue.SuggestedFix.ShouldBe("Run `/Mutes Create` to make a mute role, or `/Mutes Set` to choose one.");
        issue.Summary.ShouldNotContain("Veteran");
    }

    [Fact]
    public void The_mute_role_with_more_is_listed_with_them()
        => SettingsCleanupEmbeds.Issue(Veteran, [new RemovedSetting.MuteRole(),
                new RemovedSetting.Entry(SettingsCollection.DiagnosticsIgnores)]).Summary
            .ShouldBe("The role `400` was deleted, so I cleared the mute role, and it's no longer ignored by the "
                      + "diagnostics.");

    [Fact]
    public void A_reward_and_an_exclusion_are_one_line_with_the_roles_name()
        => SettingsCleanupEmbeds.Line(Veteran, [new RemovedSetting.Reward(20),
                new RemovedSetting.Entry(SettingsCollection.XpExclusions)])
            .ShouldBe("The role **Veteran** was deleted, so I removed the level 20 reward and its XP exclusion.");

    [Fact]
    public void An_ignored_role_alone_is_no_longer_ignored()
        => SettingsCleanupEmbeds.Line(Veteran with { Name = "Helpers" },
                [new RemovedSetting.Entry(SettingsCollection.DiagnosticsIgnores)])
            .ShouldBe("The role **Helpers** was deleted, so it's no longer ignored by the diagnostics.");

    [Fact]
    public void Channels_and_threads_are_named_when_they_can_be()
    {
        Seq<RemovedSetting> removed = [new RemovedSetting.Entry(SettingsCollection.SpamFilterOverrides),
            new RemovedSetting.Entry(SettingsCollection.XpExclusions)];

        SettingsCleanupEmbeds.Line(Channel("general"), removed).ShouldBe(
            "**#general** was deleted, so I removed its spam filter override and its XP exclusion.");
        SettingsCleanupEmbeds.Line(Channel(None), removed).ShouldStartWith("The channel `123456` was deleted");
        SettingsCleanupEmbeds.Line(Channel("help", thread: true), removed).ShouldStartWith(
            "The thread **help** was deleted");
        SettingsCleanupEmbeds.Line(Channel(None, thread: true), removed).ShouldStartWith(
            "A thread (`123456`) was deleted");
        SettingsCleanupEmbeds.Issue(Channel("help", thread: true), [new RemovedSetting.Log(GuildLogType.Leveling)])
            .Summary.ShouldBe("A thread (`123456`) was deleted, so I turned off the level log.");
    }

    [Fact]
    public void Three_parts_take_commas()
        => SettingsCleanupEmbeds.Sentence("X", [new RemovedSetting.Log(GuildLogType.UserJoined),
                new RemovedSetting.Log(GuildLogType.UserLeft), new RemovedSetting.Log(GuildLogType.AvatarUpdated)])
            .ShouldBe("X was deleted, so I turned off the join log, the leave log and the avatar log.");
}
