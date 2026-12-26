// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Utilities;
using static Grimoire.UnitTests.Features.Moderation.Diagnostics.DiagnosticsTestData;

namespace Grimoire.UnitTests.Features.Moderation.Diagnostics;

/// <summary>Moderation's section of the report: the summary lines and the attached details.</summary>
public sealed class ModerationDiagnosticsEmbedsTests
{
    private static readonly ChannelId _second = new(101);
    private static readonly ChannelId _category = new(200);
    private static readonly ChannelId _inside = new(201);

    private static string Table(params string[] cells) => MarkdownText.Table(cells, 3);

    private static ModuleDiagnosis Module(GuildLayout layout, DiagnosticsIgnoreList? ignores = null)
    {
        var result = Analyze(layout, ignores);
        return ModerationDiagnostics.ModuleSection(
            layout,
            result,
            FixPlan.Of(
                layout,
                ModerationChanges.Of(layout, MuteRoleState.Of(Some(MuteRole), layout))
            )
        );
    }

    [Fact]
    public void A_healthy_guild_says_no_problems_after_the_roles_left_out() =>
        Module(Guild([Channel(overwrites: MuteDeny)]))
            .Embed.Summary.ShouldBe(
                $"**Administrator roles (excluded):** <@&{AdminRole.Value}>  \n"
                    + $"**Bot roles (excluded):** <@&{BotRole.Value}>\n\n"
                    + "No problems found."
            );

    [Fact]
    public void The_file_names_roles_and_gives_members_ids() =>
        Module(
            Guild([Channel(overwrites: MuteDeny)]),
            Ignoring(
                new DiagnosticsTarget.Role(ModeratorRole),
                new DiagnosticsTarget.Member(new UserId(999))
            )
        )
            .File.Summary.ShouldStartWith(
                "**Administrator roles (excluded):** Admin  \n**Bot roles (excluded):** Grimoire  \n"
                    + "**Ignored roles:** Moderator  \n**Ignored members:** 999\n\n"
            );

    [Fact]
    public void The_embed_mentions_ignored_members() =>
        Module(
            Guild([Channel(overwrites: MuteDeny)]),
            Ignoring(new DiagnosticsTarget.Member(new UserId(999)))
        )
            .Embed.Summary.ShouldContain("**Ignored members:** <@999>");

    [Fact]
    public void Each_kind_is_one_line_with_its_channels_and_who_can_fix_it()
    {
        var summary = Module(
            Guild(
                [
                    Channel(General, DiscordChannelType.Text, None),
                    Channel(
                        _second,
                        DiscordChannelType.Text,
                        None,
                        MuteDeny,
                        Role(MemberRole, Speak)
                    ),
                ],
                bot: Lockable
            )
        ).Embed.Summary;

        summary.ShouldContain(
            "**Mutes may not work in 2 channels**\n"
                + "- 1 channel: the mute role doesn't stop muted members there. *Fix automatically*\n"
                + "- 1 channel: roles can still post while muted. *Fix by hand*\n"
        );
        summary.ShouldContain(
            "- 1 channel: roles can still post once they're locked. *Fix by hand*"
        );
    }

    [Fact]
    public void A_kind_with_some_channels_of_each_says_how_many_are_automatic()
    {
        var hidden = Role(BotRole, deny: See);
        var summary = Module(
            Guild(
                [
                    Channel(General, DiscordChannelType.Text, None),
                    Channel(_second, DiscordChannelType.Text, None, hidden),
                ],
                bot: Lockable
            )
        ).Embed.Summary;

        summary.ShouldContain(
            "- 2 channels, 1 automatic: the mute role doesn't stop muted members there."
        );
    }

    [Fact]
    public void A_setup_problem_is_by_hand() =>
        Module(Guild([Channel(overwrites: MuteDeny)], Roles(muteRolePosition: 10), Lockable))
            .Embed.Summary.ShouldContain(
                "**Setup problems**\n- The mute role is at or above my highest role, so I can't give it. "
                    + $"*Fix by hand:* in **Server Settings > Roles**, drag **<@&{BotRole.Value}>** (my role) above the mute "
                    + "role."
            );

    [Fact]
    public void The_details_group_by_issue_then_by_how_each_channel_is_fixed()
    {
        const string grant =
            "in each channel listed, open **Edit Channel > Permissions**, select **Grimoire** (my role), adding it with "
            + "**+** if it isn't listed, and set each permission named to allow (**✓**).";
        const string viewChannel = "- #c101\n  - **Grimoire** (my role)\n    - View Channel\n\n";

        Module(
            Guild(
                [
                    Channel(overwrites: Role(MemberRole, Speak)),
                    Channel(_second, DiscordChannelType.Text, None, Role(BotRole, deny: See)),
                    Channel(new ChannelId(102), DiscordChannelType.Text, None),
                ],
                bot: Lockable
            )
        )
            .File.Details.ShouldStartWith(
                "### Mutes may not work\n\n"
                    + "**The mute role doesn't stop muted members posting** (3 channels)\n\n"
                    + "*Fix automatically:* run `/Diagnostics Fix`.\n\n"
                    + Table("#c100", "#c102")
                    + "\n"
                    + $"*Fix by hand:* {grant}\n\n"
                    + viewChannel
                    + "### Locks may not work\n\n"
                    + "**I can't lock these channels** (1 channel)\n\n"
                    + $"*Fix by hand:* {grant}\n\n{viewChannel}"
                    + "**I can't lock threads in these channels** (1 channel)\n\n"
                    + $"*Fix by hand:* {grant}\n\n{viewChannel}"
                    + "**I couldn't reply in these channels once they're locked** (2 channels)\n\n"
                    + "*Fix automatically:* run `/Diagnostics Fix`.\n\n"
                    + "- #c100: would lose Send Messages\n- #c102: would lose Send Messages\n\n"
                    + "**Roles can still post once these channels are locked** (1 channel)\n\n"
                    + "*Fix by hand:* in each channel listed, open **Edit Channel > Permissions**, select each role "
                    + "named, and set each permission named to neutral (**/**). If a role should keep posting once the "
                    + "channel is locked, ignore it instead with `/Diagnostics Ignore`.\n\n"
                    + "- #c100\n  - Member\n    - Add Reactions\n    - Send Messages\n"
                    + "    - Send Text-to-Speech Messages\n    - Send Messages in Threads\n\n"
            );
    }

    [Fact]
    public void The_details_list_what_fix_would_change_by_purpose_with_a_category_then_its_synced_channels() =>
        Module(
            Guild(
                [
                    Channel(_category, DiscordChannelType.Category, None),
                    Channel(_inside, DiscordChannelType.Text, Some(_category)),
                    Channel(_second, DiscordChannelType.Text, None, BotMember(BotOverwrite())),
                ],
                Roles(See),
                Lockable
            )
        )
            .File.Details.ShouldContain(
                "### What /Diagnostics Fix would change\n\n"
                    + "**Block muted members from posting** (3 channels)\n\n"
                    + "- #c200 (category): Muted: deny **Add Reactions**, **Send Messages**, **Send Text-to-Speech Messages**, "
                    + "**Connect**, **Speak** and **Send Messages in Threads**\n"
                    + "  - Synced, same change: #c201\n"
                    + "- #c101: Muted: deny **Add Reactions**, **Send Messages**, **Send Text-to-Speech Messages** and "
                    + "**Send Messages in Threads**\n\n"
                    + "In 2 of these, muted members already can't post; the deny keeps it that way if permissions change later.\n\n"
                    + "**Make sure I can lock channels and still reply in them once they're locked** (2 channels)\n\n"
                    + "- #c200 (category): grimoire (me): allow **Add Reactions**, **View Channel**, **Send Messages**, "
                    + "**Manage Messages** and **Embed Links**\n"
                    + "  - Synced, same change: #c201\n\n"
            );

    [Fact]
    public void Channel_lists_fill_a_table_three_to_a_row() =>
        Module(
            Guild(
                Enumerable
                    .Range(0, 5)
                    .Select(index =>
                        Channel(new ChannelId(110 + (ulong)index), DiscordChannelType.Text, None)
                    ),
                bot: Lockable
            )
        )
            .File.Details.ShouldStartWith(
                "### Mutes may not work\n\n**The mute role doesn't stop muted members posting** (5 channels)\n\n"
                    + "*Fix automatically:* run `/Diagnostics Fix`.\n\n"
                    + "|   |   |   |\n|---|---|---|\n| #c110 | #c111 | #c112 |\n| #c113 | #c114 |  |\n\n"
            );

    [Fact]
    public void A_channel_fixed_at_its_category_says_so()
    {
        var hidden = Role(BotRole, deny: See);

        Module(
            Guild(
                [
                    Channel(_category, DiscordChannelType.Category, None, hidden),
                    Channel(_inside, DiscordChannelType.Text, Some(_category), hidden),
                ],
                bot: Lockable
            )
        )
            .File.Details.ShouldContain(
                "- #c201 (synced: change it in #c200)\n  - **Grimoire** (my role)\n    - View Channel\n"
            );
    }

    [Fact]
    public void The_details_list_the_channels_fix_cant_change_by_what_to_grant() =>
        Module(
            Guild(
                [Channel(overwrites: Role(BotRole, deny: Only(DiscordPermission.ManageRoles)))],
                bot: Lockable
            )
        )
            .File.Details.ShouldEndWith(
                "### Fix can't change these channels\n\n"
                    + "*Fix by hand:* in each channel listed, open **Edit Channel > Permissions**, select **Grimoire** "
                    + "(my role), adding it with **+** if it isn't listed, and set each permission named to allow "
                    + "(**✓**).\n\n"
                    + "- #c100\n  - **Grimoire** (my role)\n    - Manage Permissions\n\n"
            );

    [Fact]
    public void Names_in_the_file_are_escaped_so_they_cant_change_its_formatting()
    {
        var layout = Guild(
            [
                new ChannelLayout(
                    new ChannelSnapshot(
                        General,
                        Some(TestGuild),
                        "a|b*c",
                        DiscordChannelType.Text,
                        None
                    ),
                    []
                ),
            ],
            bot: Lockable
        );

        ModerationDiagnostics
            .ModuleSection(layout, Analyze(layout), FixPlan.Empty)
            .File.Details.ShouldContain(@"#a\|b\*c");
    }

    [Fact]
    public void The_section_counts_its_problems_and_names_their_kinds()
    {
        var section = Module(Guild([Channel()], bot: Lockable)).Embed;

        section.Problems.ShouldBe(2);
        section.Automatic.ShouldBe(2);
        section.Kinds.ShouldBe(["mute_role_not_denied", "cannot_reply_when_locked"]);
        section.FixChanges.ShouldBe([
            "block muted members from posting in 1 channel",
            "make sure I can lock 1 channel and still reply in it once it's locked",
        ]);
        section.FixChanges.Count.ShouldBeGreaterThan(0);
    }

    private static DiscordPermissions BotOverwrite() =>
        Grimoire.Features.Shared.Diagnostics.BotOverwrite.Allows;
}
