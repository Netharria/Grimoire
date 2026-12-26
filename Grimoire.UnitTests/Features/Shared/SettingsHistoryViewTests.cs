// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.SettingsHistory;
using Grimoire.Functional.Boundary;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Grimoire.Utilities;

namespace Grimoire.UnitTests.Features.Shared;

/// <summary>The <c>/settings history</c> page.</summary>
public sealed class SettingsHistoryViewTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 19, 9, 0, 0, TimeSpan.Zero);
    private static readonly Provenance _byMod = new Provenance.SetBy(new ModeratorId(30), _at);

    private static SettingsVersion<T> V<T>(int version, T document, Provenance? by = null) =>
        new(version, document, by ?? _byMod);

    private static string Page(Reply reply) => reply.Embed.Description!;

    [Fact]
    public void NoVersions_SaysNothingWasChanged() =>
        Page(
                SettingsHistoryView.Render<ModuleStates>(
                    "Module",
                    new SettingsHistory<ModuleStates>([], 0),
                    SettingsHistoryView.Changes
                )
            )
            .ShouldBe("Nothing has been changed in the module settings yet.");

    [Fact]
    public void EachVersion_ShowsWhoWhenAndWhatChanged_NewestFirst()
    {
        var history = new SettingsHistory<ModuleStates>(
            [
                V(2, new ModuleStates { Leveling = true, Moderation = true }),
                V(1, new ModuleStates { Leveling = true }, new Provenance.Copied()),
            ],
            2
        );

        var reply = SettingsHistoryView.Render("Module", history, SettingsHistoryView.Changes);

        reply.Embed.Author!.Name.ShouldBe("Module settings: 2 versions");
        Page(reply)
            .ShouldBe(
                $"**v2** · <@30> · <t:{_at.ToUnixTimeSeconds()}:R>\n• Moderation turned on\n\n"
                    + "**v1** · carried over from the old settings\n• Leveling turned on"
            );
    }

    [Fact]
    public void TheOldestShown_IsComparedWithTheNextOlderOne_WhenThereIsOne()
    {
        var versions = toSeq(
            Enumerable
                .Range(1, 11)
                .Reverse()
                .Select(version =>
                    V(
                        version,
                        new GeneralConfig { UserCommandChannel = new ChannelId((ulong)version) }
                    )
                )
        );

        var page = Page(
            SettingsHistoryView.Render(
                "General",
                new SettingsHistory<GeneralConfig>(versions, 14),
                SettingsHistoryView.Changes
            )
        );

        page.ShouldContain("**v2** · <@30>");
        page.ShouldNotContain("**v1**");
        page.ShouldContain("User command channel: <#1> → <#2>");
        page.ShouldEndWith("Showing the latest 10 of 14.");
    }

    [Fact]
    public void AVersionWithManyChanges_ListsFive_ThenHowManyMore()
    {
        var after = new XpExclusions
        {
            Channels = toMap(
                Enumerable.Range(1, 8).Select(id => (new ChannelId((ulong)id), ChannelRule.Never))
            ),
        };

        var page = Page(
            SettingsHistoryView.Render(
                "XP ignore",
                new SettingsHistory<XpExclusions>([V(1, after)], 1),
                SettingsHistoryView.Changes
            )
        );

        page.Split('\n')
            .Count(line => line.StartsWith("• <#", StringComparison.Ordinal))
            .ShouldBe(5);
        page.ShouldContain("• and 3 more");
    }

    [Fact]
    public void AVersionThatChangedNothingVisible_SaysSo() =>
        Page(
                SettingsHistoryView.Render(
                    "Module",
                    new SettingsHistory<ModuleStates>([V(1, ModuleStates.Empty)], 1),
                    SettingsHistoryView.Changes
                )
            )
            .ShouldContain("• No visible change");

    [Fact]
    public void ALongHistory_IsSplitIntoPages_AtVersionBoundaries()
    {
        var many = toSet(
            Enumerable.Range(1, 5).Select(id => new UserId((ulong)id * 1_000_000_000_000_000))
        );
        var versions = toSeq(
            Enumerable
                .Range(1, 10)
                .Reverse()
                .Select(version =>
                    V(version, new DiagnosticsIgnoreList { Members = version % 2 == 0 ? many : [] })
                )
        );

        var reply = SettingsHistoryView.Render(
            "Diagnostics ignore",
            new SettingsHistory<DiagnosticsIgnoreList>(versions, 10),
            SettingsHistoryView.Changes
        );

        foreach (var page in reply.FollowUps.Map(embed => embed.Description!).Add(Page(reply)))
        {
            page.Length.ShouldBeLessThanOrEqualTo(4096);
            page.ShouldStartWith("**v");
        }
    }

    [Fact]
    public void AField_SetChangedAndCleared()
    {
        SettingsHistoryView
            .Changes(LevelingConfig.Empty, new LevelingConfig { LogChannel = new ChannelId(5) })
            .ShouldBe(["Level-up log: off → <#5>"]);
        SettingsHistoryView
            .Changes(
                new LevelingConfig { XpGainAmount = XpGainAmount.FromDatabase(5) },
                new LevelingConfig { XpGainAmount = XpGainAmount.FromDatabase(10) }
            )
            .ShouldBe(["XP per message: 5 → 10"]);
        SettingsHistoryView
            .Changes(new ModerationConfig { MuteRole = new RoleId(9) }, ModerationConfig.Empty)
            .ShouldBe(["Mute role: <@&9> → none"]);
    }

    [Fact]
    public void Durations_AreInWholeUnits()
    {
        SettingsHistoryView
            .Changes(
                ModerationConfig.Empty,
                new ModerationConfig
                {
                    AutoPardonAfter = AutoPardonWindow.FromDatabase(TimeSpan.FromDays(30)),
                }
            )
            .ShouldBe(["Auto-pardon after: never → 30 days"]);
        DurationText.Of(TimeSpan.FromHours(1)).ShouldBe("1 hour");
        DurationText.Of(TimeSpan.FromMinutes(3)).ShouldBe("3 minutes");
        DurationText.Of(TimeSpan.FromSeconds(90)).ShouldBe("90 seconds");
    }

    [Fact]
    public void ModuleFlags_TurnOnAndOff() =>
        SettingsHistoryView
            .Changes(new ModuleStates { AntiSpam = true }, new ModuleStates { Commands = true })
            .ShouldBe(["Custom commands turned on", "Spam filter turned off"]);

    [Fact]
    public void Rewards_AddedMovedChangedAndRemoved()
    {
        var role = new RoleId(1);
        var before = new LevelRewards
        {
            Roles = Map(
                (role, new Reward(Level.FromDatabase(5))),
                (new RoleId(2), new Reward(Level.FromDatabase(3))),
                (new RoleId(3), new Reward(Level.FromDatabase(7)))
            ),
        };
        var after = new LevelRewards
        {
            Roles = Map(
                (role, new Reward(Level.FromDatabase(10))),
                (
                    new RoleId(2),
                    new Reward(Level.FromDatabase(3), RewardMessage.FromDatabase("hi"))
                ),
                (
                    new RoleId(4),
                    new Reward(Level.FromDatabase(2), RewardMessage.FromDatabase("hello"))
                )
            ),
        };

        SettingsHistoryView
            .Changes(before, after)
            .ShouldBe([
                "<@&1> moved from level 5 to 10",
                "<@&2> message changed",
                "<@&4> added at level 2 with a message",
                "<@&3> removed",
            ]);
    }

    [Fact]
    public void Exclusions_AddedAndRemoved_ByKind() =>
        SettingsHistoryView
            .Changes(
                new XpExclusions { Roles = Set(new RoleId(1)) },
                new XpExclusions
                {
                    Channels = Map((new ChannelId(2), ChannelRule.Never)),
                    Members = Set(new UserId(3)),
                }
            )
            .ShouldBe([
                "<#2> added never earning XP",
                "<@&1> removed from XP ignored",
                "<@3> added to XP ignored",
            ]);

    [Fact]
    public void XpChannelRules_AddedChangedAndRemoved()
    {
        SettingsHistoryView
            .Changes(
                new XpExclusions { Channels = Map((new ChannelId(1), ChannelRule.Never)) },
                new XpExclusions { Channels = Map((new ChannelId(1), ChannelRule.Always)) }
            )
            .ShouldBe(["<#1> now always earning XP"]);
        SettingsHistoryView
            .Changes(
                new XpExclusions { Channels = Map((new ChannelId(1), ChannelRule.Never)) },
                XpExclusions.Empty
            )
            .ShouldBe(["<#1> removed"]);
    }

    [Fact]
    public void Overrides_AddedChangedAndRemoved()
    {
        SettingsHistoryView
            .Changes(
                new MessageLogOverrides { Channels = Map((new ChannelId(1), ChannelRule.Always)) },
                new MessageLogOverrides { Channels = Map((new ChannelId(1), ChannelRule.Never)) }
            )
            .ShouldBe(["<#1> now never logged"]);
        SettingsHistoryView
            .Changes(
                SpamFilterOverrides.Empty,
                new SpamFilterOverrides { Channels = Map((new ChannelId(2), ChannelRule.Always)) }
            )
            .ShouldBe(["<#2> added always filtered"]);
        SettingsHistoryView
            .Changes(
                new SpamFilterOverrides { Channels = Map((new ChannelId(2), ChannelRule.Never)) },
                SpamFilterOverrides.Empty
            )
            .ShouldBe(["<#2> removed"]);
    }

    [Fact]
    public void TheLogDocuments_NameEachLog()
    {
        SettingsHistoryView
            .Changes(
                MessageLogConfig.Empty,
                new MessageLogConfig
                {
                    DeleteLogChannel = new ChannelId(1),
                    BulkDeleteLogChannel = new ChannelId(2),
                    EditLogChannel = new ChannelId(3),
                }
            )
            .ShouldBe([
                "Delete log: off → <#1>",
                "Bulk delete log: off → <#2>",
                "Edit log: off → <#3>",
            ]);
        SettingsHistoryView
            .Changes(
                MessageLogConfig.Empty,
                new MessageLogConfig
                {
                    ReactionLogChannel = new ChannelId(4),
                    QuickRemoval = QuickRemovalWindow.Create(45).ShouldSucceed(),
                }
            )
            .ShouldBe([
                "Reaction removal log: off → <#4>",
                "Reaction removal window: default → 45 seconds",
            ]);
        SettingsHistoryView
            .Changes(
                UserLogConfig.Empty,
                new UserLogConfig
                {
                    JoinLogChannel = new ChannelId(1),
                    LeaveLogChannel = new ChannelId(2),
                    UsernameLogChannel = new ChannelId(3),
                    NicknameLogChannel = new ChannelId(4),
                    AvatarLogChannel = new ChannelId(5),
                }
            )
            .Count.ShouldBe(5);
        SettingsHistoryView
            .Changes(
                GeneralConfig.Empty,
                new GeneralConfig { ModerationLogChannel = new ChannelId(6) }
            )
            .ShouldBe(["Moderation log: off → <#6>"]);
    }

    [Fact]
    public void TheDiagnosticsIgnores_NameRolesAndMembers() =>
        SettingsHistoryView
            .Changes(
                DiagnosticsIgnoreList.Empty,
                new DiagnosticsIgnoreList
                {
                    Roles = Set(new RoleId(1)),
                    Members = Set(new UserId(2)),
                }
            )
            .ShouldBe(["<@&1> added to Diagnostics ignore", "<@2> added to Diagnostics ignore"]);
}
