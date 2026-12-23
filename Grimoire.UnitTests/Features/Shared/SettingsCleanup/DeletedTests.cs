// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared.SettingsCleanup;

public sealed class ChannelDeletedTests
{
    private static readonly ChannelId Gone = new(500);
    private static readonly ModeratorId Bot = new(BotId.Value);

    private static DeletedChannel Deleted(bool thread = false) =>
        new(Guild, Gone, Some("old-logs"), Bot, thread);

    private static TestEnv Env(ModuleStates? modules = null)
    {
        var env = new TestEnv();
        env.Settings.Has(
            Guild,
            modules
                ?? new ModuleStates
                {
                    MessageLog = true,
                    Leveling = true,
                    AntiSpam = true,
                }
        );
        return env;
    }

    private static Task<Fin<Unit>> Run(TestEnv env, DeletedChannel? deleted = null) =>
        env.Run(ChannelDeleted<GrimoireRuntime>.Run(deleted ?? Deleted()));

    [Fact]
    public async Task A_log_channel_is_turned_off_by_the_bot_and_raises_one_issue()
    {
        var env = Env();
        env.Settings.Has(
                Guild,
                new MessageLogConfig { DeleteLogChannel = Gone, EditLogChannel = new ChannelId(9) }
            )
            .Has(Guild, MessageLogOverrides.Empty.With(Gone, ChannelRule.Never));

        await Run(env).ShouldSucceed();

        var latest = env.Settings.Versions<MessageLogConfig>(Guild).Last();
        latest.Document.ShouldBe(new MessageLogConfig { EditLogChannel = new ChannelId(9) });
        latest.Provenance.ShouldBeOfType<Provenance.SetBy>().Moderator.ShouldBe(Bot);
        env.Settings.Versions<MessageLogOverrides>(Guild)
            .Last()
            .Document.Channels.IsEmpty.ShouldBeTrue();
        var issue = env.GuildIssues.Reported.ShouldHaveSingleItem();
        issue.Code.ShouldBe("settings.removed:500");
        issue.Summary.ShouldBe(
            "The delete log channel (#old-logs) was deleted, so I turned off the delete log, and "
                + "removed its message log override."
        );
        env.GuildLog.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_moderation_log_deleted_still_raises_the_issue()
    {
        var env = Env();
        env.Settings.Has(Guild, new GeneralConfig { ModerationLogChannel = Gone });

        await Run(env).ShouldSucceed();

        env.Settings.Versions<GeneralConfig>(Guild).Last().Document.ShouldBe(GeneralConfig.Empty);
        env.GuildIssues.Reported.ShouldHaveSingleItem()
            .Summary.ShouldContain("turned off the moderation log");
    }

    [Fact]
    public async Task Entries_alone_are_a_plain_line_with_the_channels_name()
    {
        var env = Env();
        env.Settings.Has(Guild, SpamFilterOverrides.Empty.With(Gone, ChannelRule.Never))
            .Has(Guild, XpExclusions.Empty.Add([new XpTarget.Channel(Gone)]).Document);

        await Run(env).ShouldSucceed();

        env.GuildIssues.Reported.ShouldBeEmpty();
        var line = env.GuildLog.Sent.ShouldHaveSingleItem();
        line.Type.ShouldBe(GuildLogType.Moderation);
        line.Message.Embeds.Single()
            .Description.ShouldBe(
                "A channel with a spam filter override and excluded from XP (#old-logs) was deleted, so I removed its spam "
                    + "filter override and its XP exclusion."
            );
    }

    [Fact]
    public async Task A_channel_no_setting_names_writes_and_posts_nothing()
    {
        var env = Env();
        env.Settings.Has(Guild, new MessageLogConfig { DeleteLogChannel = new ChannelId(9) });

        await Run(env).ShouldSucceed();

        env.Journal.Entries.ShouldNotContain(entry =>
            entry.StartsWith("settings.write", StringComparison.Ordinal)
        );
        env.GuildIssues.Reported.ShouldBeEmpty();
        env.GuildLog.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_module_that_is_off_is_neither_read_nor_written()
    {
        var env = Env(new ModuleStates());
        env.Settings.Has(Guild, new MessageLogConfig { DeleteLogChannel = Gone })
            .Has(Guild, new UserLogConfig { JoinLogChannel = Gone });

        await Run(env).ShouldSucceed();

        env.Journal.Entries.Where(entry => entry.StartsWith("settings.", StringComparison.Ordinal))
            .ShouldBe(["settings.read Modules", "settings.read General"]);
        env.Settings.Versions<MessageLogConfig>(Guild)
            .Last()
            .Document.DeleteLogChannel.ShouldBe(Gone);
    }

    [Fact]
    public async Task An_outage_fails_the_handler_and_keeps_the_earlier_writes()
    {
        var env = Env();
        env.Settings.Has(Guild, new GeneralConfig { UserCommandChannel = Gone })
            .Has(Guild, new MessageLogConfig { DeleteLogChannel = Gone })
            .Fails<MessageLogConfig>(FakeDiscord.Outage());

        (await Run(env).ShouldFail()).ShouldBeOfType<Unavailable>();

        env.Settings.Versions<GeneralConfig>(Guild)
            .Last()
            .Document.UserCommandChannel.ShouldBeNull();
        env.GuildIssues.Reported.ShouldBeEmpty();
    }

    [Fact]
    public async Task Each_removed_setting_is_counted_with_its_trigger()
    {
        var env = Env();
        env.Settings.Has(Guild, new LevelingConfig { LogChannel = Gone })
            .Has(Guild, XpExclusions.Empty.Add([new XpTarget.Channel(Gone)]).Document);

        await Run(env, Deleted(true)).ShouldSucceed();

        env.Telemetry.Counts.Filter(count => count.Counter is Counter.SettingsCleanup)
            .Map(count =>
                $"{count.Tags.Find(SettingsCleanupTelemetry.SettingsCleanupSetting).IfNone("")}/"
                + count.Tags.Find(SettingsCleanupTelemetry.SettingsCleanupTrigger).IfNone("")
            )
            .ShouldBe(["log/thread", "xp_exclusion/thread"]);
    }
}

public sealed class RoleDeletedTests
{
    private static readonly RoleId Helpers = new(401);
    private static readonly ModeratorId Bot = new(BotId.Value);
    private static readonly DeletedRole Deleted = new(Guild, Helpers, Some("Helpers"), Bot);

    private static TestEnv Env(bool moderation = true, bool leveling = true)
    {
        var env = new TestEnv();
        env.Settings.Has(Guild, new ModuleStates { Moderation = moderation, Leveling = leveling });
        return env;
    }

    private static Task<Fin<Unit>> Run(TestEnv env) =>
        env.Run(RoleDeleted<GrimoireRuntime>.Run(Deleted));

    [Fact]
    public async Task An_ignored_role_comes_off_written_by_the_bot_and_the_mod_log_is_told()
    {
        var env = Env();
        env.Settings.Has(
            Guild,
            DiagnosticsIgnoreList.Empty.Add([new DiagnosticsTarget.Role(Helpers)]).Document
        );

        await Run(env).ShouldSucceed();

        var latest = env.Settings.Versions<DiagnosticsIgnoreList>(Guild).Last();
        latest.Document.Roles.IsEmpty.ShouldBeTrue();
        latest.Provenance.ShouldBeOfType<Provenance.SetBy>().Moderator.ShouldBe(Bot);
        env.GuildLog.Sent.ShouldHaveSingleItem()
            .Message.Embeds.Single()
            .Description.ShouldBe(
                "A role ignored by the diagnostics (@Helpers) was deleted, so I removed it from the list."
            );
    }

    [Fact]
    public async Task A_role_that_no_setting_names_posts_nothing()
    {
        var env = Env();

        await Run(env).ShouldSucceed();

        env.GuildLog.Sent.ShouldBeEmpty();
        env.GuildIssues.Reported.ShouldBeEmpty();
    }

    [Fact]
    public async Task With_moderation_and_leveling_off_only_the_module_states_are_read()
    {
        var env = Env(false, false);
        env.Settings.Has(Guild, new ModerationConfig { MuteRole = Helpers });

        await Run(env).ShouldSucceed();

        env.Journal.Entries.Where(entry => entry.StartsWith("settings.", StringComparison.Ordinal))
            .ShouldBe(["settings.read Modules"]);
        env.Settings.Versions<ModerationConfig>(Guild).Last().Document.MuteRole.ShouldBe(Helpers);
    }

    [Fact]
    public async Task The_mute_role_is_cleared_and_raises_an_issue()
    {
        var env = Env();
        env.Settings.Has(
            Guild,
            new ModerationConfig
            {
                MuteRole = Helpers,
                AutoPardonAfter = AutoPardonWindow.FromDatabase(TimeSpan.FromDays(3)),
            }
        );

        await Run(env).ShouldSucceed();

        env.Settings.Versions<ModerationConfig>(Guild)
            .Last()
            .Document.ShouldBe(
                new ModerationConfig
                {
                    AutoPardonAfter = AutoPardonWindow.FromDatabase(TimeSpan.FromDays(3)),
                }
            );
        var issue = env.GuildIssues.Reported.ShouldHaveSingleItem();
        issue.Summary.ShouldBe(
            "The mute role (@Helpers) was deleted, so there's no mute role now."
        );
        issue.SuggestedFix.ShouldContain("/Mutes Create");
        env.GuildLog.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_reward_and_its_exclusion_go_in_one_line()
    {
        var env = Env();
        env.Settings.Has(
                Guild,
                LevelRewards
                    .Empty.Set(new RewardEntry(Helpers, Level.FromDatabase(20), None))
                    .Document
            )
            .Has(Guild, XpExclusions.Empty.Add([new XpTarget.Role(Helpers)]).Document);

        await Run(env).ShouldSucceed();

        env.Settings.Versions<LevelRewards>(Guild).Last().Document.Roles.IsEmpty.ShouldBeTrue();
        env.Settings.Versions<XpExclusions>(Guild).Last().Document.Roles.IsEmpty.ShouldBeTrue();
        env.GuildLog.Sent.ShouldHaveSingleItem()
            .Message.Embeds.Single()
            .Description.ShouldBe(
                "The reward role for level 20 (@Helpers) was deleted, so I removed the reward and its XP exclusion."
            );
    }

    [Fact]
    public async Task With_leveling_off_the_reward_stays()
    {
        var env = Env(leveling: false);
        env.Settings.Has(
            Guild,
            LevelRewards.Empty.Set(new RewardEntry(Helpers, Level.FromDatabase(20), None)).Document
        );

        await Run(env).ShouldSucceed();

        env.Settings.Versions<LevelRewards>(Guild)
            .Last()
            .Document.Roles.ContainsKey(Helpers)
            .ShouldBeTrue();
        env.GuildLog.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_outage_fails_the_handler()
    {
        var env = Env();
        env.Settings.Fails<DiagnosticsIgnoreList>(FakeDiscord.Outage());

        (await Run(env).ShouldFail()).ShouldBeOfType<Unavailable>();
    }

    [Fact]
    public async Task A_role_is_counted_as_the_role_trigger()
    {
        var env = Env();
        env.Settings.Has(Guild, new ModerationConfig { MuteRole = Helpers });

        await Run(env).ShouldSucceed();

        env.Telemetry.Counts.Filter(count => count.Counter is Counter.SettingsCleanup)
            .ShouldHaveSingleItem()
            .Tags.Find(SettingsCleanupTelemetry.SettingsCleanupTrigger)
            .Map(value => $"{value}")
            .ShouldBe(Some("role"));
    }
}
