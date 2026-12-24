// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Settings.Domain.Documents;

namespace Grimoire.UnitTests.Features.Shared.SettingsCleanup;

public sealed class CleanupTests
{
    private static readonly ChannelId _deleted = new(1);
    private static readonly ChannelId _kept = new(2);
    private static readonly RoleId _gone = new(3);
    private static readonly RoleId _stays = new(4);

    [Fact]
    public void Every_log_on_the_channel_goes_and_the_others_stay()
    {
        var (document, removed) = Cleanup.WithoutChannel(
            new MessageLogConfig
            {
                DeleteLogChannel = _deleted,
                EditLogChannel = _deleted,
                BulkDeleteLogChannel = _kept,
            },
            _deleted
        );

        document.ShouldBe(new MessageLogConfig { BulkDeleteLogChannel = _kept });
        removed.ShouldBe([
            new RemovedSetting.Log(GuildLogType.MessageDeleted),
            new RemovedSetting.Log(GuildLogType.MessageEdited),
        ]);
    }

    [Fact]
    public void The_moderation_log_and_the_user_command_channel_both_go()
    {
        var (document, removed) = Cleanup.WithoutChannel(
            new GeneralConfig { ModerationLogChannel = _deleted, UserCommandChannel = _deleted },
            _deleted
        );

        document.ShouldBe(GeneralConfig.Empty);
        removed.ShouldBe([
            new RemovedSetting.Log(GuildLogType.Moderation),
            new RemovedSetting.UserCommandChannel(),
        ]);
    }

    [Fact]
    public void A_channel_rule_goes_and_is_reported_as_an_entry_of_its_collection()
    {
        Cleanup
            .WithoutChannel(MessageLogOverrides.Empty.With(_deleted, ChannelRule.Never), _deleted)
            .ShouldBe(
                (
                    MessageLogOverrides.Empty,
                    [new RemovedSetting.Entry(SettingsCollection.MessageLogOverrides)]
                )
            );
        Cleanup
            .WithoutChannel(SpamFilterOverrides.Empty.With(_deleted, ChannelRule.Always), _deleted)
            .ShouldBe(
                (
                    SpamFilterOverrides.Empty,
                    [new RemovedSetting.Entry(SettingsCollection.SpamFilterOverrides)]
                )
            );
        Cleanup
            .WithoutChannel(XpExclusions.Empty.With(_deleted, ChannelRule.Never), _deleted)
            .ShouldBe(
                (XpExclusions.Empty, [new RemovedSetting.Entry(SettingsCollection.XpExclusions)])
            );
    }

    [Fact]
    public void A_channel_rule_document_without_the_channel_comes_back_the_same()
    {
        var overrides = MessageLogOverrides.Empty.With(_kept, ChannelRule.Never);
        Cleanup.WithoutChannel(overrides, _deleted).ShouldBe((overrides, Seq<RemovedSetting>()));
    }

    [Fact]
    public void A_document_that_does_not_name_it_comes_back_the_same()
    {
        var general = new GeneralConfig
        {
            ModerationLogChannel = _kept,
            UserCommandChannel = _kept,
        };
        Cleanup.WithoutChannel(general, _deleted).ShouldBe((general, Seq<RemovedSetting>()));

        var moderation = new ModerationConfig { MuteRole = _stays };
        Cleanup.WithoutRole(moderation, _gone).ShouldBe((moderation, Seq<RemovedSetting>()));

        var rewards = LevelRewards
            .Empty.Set(new RewardEntry(_stays, Level.FromDatabase(5), None))
            .Document;
        Cleanup.WithoutRole(rewards, _gone).ShouldBe((rewards, Seq<RemovedSetting>()));
    }

    [Fact]
    public void A_reward_reports_its_level()
    {
        var rewards = LevelRewards
            .Empty.Set(new RewardEntry(_gone, Level.FromDatabase(20), None))
            .Document.Set(new RewardEntry(_stays, Level.FromDatabase(5), None))
            .Document;

        var (document, removed) = Cleanup.WithoutRole(rewards, _gone);

        document.Roles.Keys.ShouldBe([_stays]);
        removed.ShouldBe([new RemovedSetting.Reward(20)]);
    }

    [Fact]
    public void Members_never_go()
    {
        var exclusions = XpExclusions
            .Empty.Add([new XpTarget.Member(new UserId(_gone.Value)), new XpTarget.Role(_gone)])
            .Document;
        var ignores = DiagnosticsIgnoreList
            .Empty.Add([
                new DiagnosticsTarget.Member(new UserId(_gone.Value)),
                new DiagnosticsTarget.Role(_gone),
            ])
            .Document;

        Cleanup.WithoutRole(exclusions, _gone).Document.Members.ShouldBe([new UserId(_gone.Value)]);
        Cleanup.WithoutRole(ignores, _gone).Document.Members.ShouldBe([new UserId(_gone.Value)]);
        Cleanup
            .WithoutChannel(exclusions, new ChannelId(_gone.Value))
            .Document.ShouldBe(exclusions);
    }

    [Fact]
    public void Only_logs_the_user_command_channel_and_the_mute_role_need_setting_again()
    {
        new RemovedSetting.Log(GuildLogType.Leveling).NeedsSettingAgain.ShouldBeTrue();
        new RemovedSetting.UserCommandChannel().NeedsSettingAgain.ShouldBeTrue();
        new RemovedSetting.MuteRole().NeedsSettingAgain.ShouldBeTrue();
        new RemovedSetting.Reward(5).NeedsSettingAgain.ShouldBeFalse();
        Enum.GetValues<SettingsCollection>()
            .ShouldAllBe(collection => !new RemovedSetting.Entry(collection).NeedsSettingAgain);
    }

    [Fact]
    public void The_log_order_holds_every_log_once() =>
        SettingReferences.LogOrder.Order().ShouldBe(Enum.GetValues<GuildLogType>().Order());

    [Fact]
    public void Each_setting_is_tagged() =>
        Seq<RemovedSetting>(
                new RemovedSetting.Log(GuildLogType.Leveling),
                new RemovedSetting.UserCommandChannel(),
                new RemovedSetting.MuteRole(),
                new RemovedSetting.Reward(1),
                new RemovedSetting.Entry(SettingsCollection.MessageLogOverrides),
                new RemovedSetting.Entry(SettingsCollection.SpamFilterOverrides),
                new RemovedSetting.Entry(SettingsCollection.XpExclusions),
                new RemovedSetting.Entry(SettingsCollection.DiagnosticsIgnores)
            )
            .Map(SettingsCleanupTelemetry.SettingOf)
            .ShouldBe([
                "log",
                "user_command_channel",
                "mute_role",
                "reward",
                "message_log_override",
                "spam_filter_override",
                "xp_exclusion",
                "diagnostics_ignore",
            ]);

    [Fact]
    public void A_deleted_channel_loses_its_xp_rule_whichever_it_is()
    {
        var exclusions = XpExclusions
            .Empty.With(new ChannelId(1), ChannelRule.Always)
            .With(new ChannelId(2), ChannelRule.Never);

        var (document, removed) = Cleanup.Without(
            exclusions,
            new DeletedTargets([new ChannelId(1), new ChannelId(2), new ChannelId(3)], []),
            Cleanup.WithoutChannel,
            Cleanup.WithoutRole
        );

        document.ShouldBe(XpExclusions.Empty);
        removed.ShouldBe([
            new RemovedSetting.Entry(SettingsCollection.XpExclusions),
            new RemovedSetting.Entry(SettingsCollection.XpExclusions),
        ]);
    }

    [Fact]
    public void Without_removes_every_deleted_channel_and_role_in_one_pass()
    {
        var exclusions = XpExclusions
            .Empty.Add([
                new XpTarget.Channel(new ChannelId(1)),
                new XpTarget.Role(new RoleId(2)),
                new XpTarget.Channel(new ChannelId(3)),
            ])
            .Document;

        var (document, removed) = Cleanup.Without(
            exclusions,
            new DeletedTargets([new ChannelId(1)], [new RoleId(2)]),
            Cleanup.WithoutChannel,
            Cleanup.WithoutRole
        );

        document.ShouldBe(
            XpExclusions.Empty.Add([new XpTarget.Channel(new ChannelId(3))]).Document
        );
        removed.Count.ShouldBe(2);
    }

    [Fact]
    public void Without_nothing_deleted_is_the_same_document()
    {
        var config = new MessageLogConfig { DeleteLogChannel = new ChannelId(1) };

        Cleanup
            .Without(config, new DeletedTargets([], []), Cleanup.WithoutChannel, (same, _) =>
                (same, Seq<RemovedSetting>())
            )
            .ShouldBe((config, Seq<RemovedSetting>()));
    }
}
