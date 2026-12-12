// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Diagnostics.DiagnosticsTestData;

namespace Grimoire.UnitTests.Features.Moderation.Diagnostics;

/// <summary>Every piece of Moderation's wording, pinned exactly.</summary>
public sealed class ModerationDiagnosticsWordingTests
{
    private static readonly ChannelSnapshot General_ = Channel().Channel;

    [Theory]
    [InlineData(GuildFinding.MuteRoleNotConfigured, "No mute role is set.",
        "run `/Mutes Create` to make one, or `/Mutes Set` to choose an existing role.")]
    [InlineData(GuildFinding.MuteRoleMissing, "The mute role no longer exists.",
        "run `/Mutes Create` to make a new one, or `/Mutes Set` to choose another role.")]
    [InlineData(GuildFinding.BotMissingManageRoles, "I don't have Manage Roles, so I can't mute, unmute or lock.",
        "give my role Manage Roles.")]
    [InlineData(GuildFinding.MuteRoleAboveBot, "The mute role is at or above my highest role, so I can't give it.",
        "in Server Settings > Roles, drag my role above it.")]
    [InlineData(GuildFinding.BotMissingManageChannels, "I don't have Manage Channels, so `/Lock` refuses.",
        "give my role Manage Channels.")]
    public void Each_setup_problem_and_its_fix(GuildFinding finding, string problem, string fix)
        => ModerationDiagnosticsEmbeds.Describe(finding, TextStyle.Markdown).ShouldBe((problem, fix));

    [Fact]
    public void Each_channel_finding_says_what_it_is()
    {
        var remedy = new Remedy.Automatic();
        var role = RoleOf(MemberRole, "Member", 2, DiscordPermissions.None);
        string Describe(ChannelFinding finding) => ModerationDiagnosticsEmbeds.Describe(finding, TextStyle.Markdown);

        Describe(new ChannelFinding.RolesLeak(General_, Affects.Mutes, [role, role], remedy))
            .ShouldBe($"Members with these roles can still post or speak while muted: <@&{MemberRole.Value}>, <@&{MemberRole.Value}>.");
        Describe(new ChannelFinding.MembersLeak(General_, Affects.Locks, [new UserId(7), new UserId(8)], remedy))
            .ShouldBe("These members' own permission overwrites let them post or speak while it's locked (user IDs): <@7>, <@8>.");
        Describe(new ChannelFinding.BotCannotLock(General_, DiscordPermission.ManageRoles, remedy))
            .ShouldBe("I can't lock this channel: I need **Manage Roles** here.");
        Describe(new ChannelFinding.BotCannotLockThreads(General_, DiscordPermission.ManageMessages, remedy))
            .ShouldBe("I can't lock threads in this channel: I need **Manage Messages** here.");
    }

    [Fact]
    public void A_members_leak_is_fixed_by_removing_their_overwrite()
        => ModerationDiagnosticsEmbeds.FixLine(new ChannelFinding.MembersLeak(General_, Affects.Mutes, [new UserId(7)],
                new Remedy.AllowOrIgnore(General)), TextStyle.Markdown)
            .ShouldBe("Fix (by hand): remove their overwrite in this channel, or ignore them.");

    [Fact]
    public void Every_kind_has_its_summary_line()
    {
        var hidden = Role(BotRole, deny: Only(DiscordPermission.ManageRoles));
        var summary = ModerationDiagnosticsEmbeds.Module(Guild([
                Channel(General, DiscordChannelType.Text, None, MuteDeny, Member(7, Speak), hidden),
                Channel(new ChannelId(101), DiscordChannelType.Text, None, MuteDeny, Role(MemberRole, allow: Speak),
                    BotMember(Speak | Only(DiscordPermission.EmbedLinks)))
            ], bot: Lockable & ~Only(DiscordPermission.ManageMessages)), Analyze(Guild([
                Channel(General, DiscordChannelType.Text, None, MuteDeny, Member(7, Speak), hidden),
                Channel(new ChannelId(101), DiscordChannelType.Text, None, MuteDeny, Role(MemberRole, allow: Speak),
                    BotMember(Speak | Only(DiscordPermission.EmbedLinks)))
            ], bot: Lockable & ~Only(DiscordPermission.ManageMessages))), FixPlan.Empty)
            .Embed.Summary;

        summary.ShouldBe(
            $"Administrator roles (excluded): <@&{AdminRole.Value}> · Bot roles (excluded): <@&{BotRole.Value}>\n\n"
            + "**Mutes may not work in 2 channels**\n"
            + "- 1 channel: roles can still post while muted. *By hand*\n"
            + "- 1 channel: members' own permissions let them post while muted. *By hand*\n\n"
            + "**Locks may not work in 2 channels**\n"
            + "- 1 channel: I can't lock them. *By hand*\n"
            + "- 2 channels, 1 automatic: I can't lock their threads.\n"
            + "- 1 channel: roles can still post once they're locked. *By hand*\n"
            + "- 1 channel: members' own permissions let them post once they're locked. *By hand*");
    }

    [Fact]
    public void Reply_kind_and_setup_problems_sit_in_their_own_blocks()
        => ModerationDiagnosticsEmbeds.Module(Guild([Channel(overwrites: MuteDeny)], bot: Lockable & ~Only(DiscordPermission.ManageChannels)),
                Analyze(Guild([Channel(overwrites: MuteDeny)], bot: Lockable & ~Only(DiscordPermission.ManageChannels))),
                FixPlan.Empty)
            .Embed.Summary.ShouldBe(
                $"Administrator roles (excluded): <@&{AdminRole.Value}> · Bot roles (excluded): <@&{BotRole.Value}>\n\n"
                + "**Setup problems**\n- I don't have Manage Channels, so `/Lock` refuses. *By hand:* give my role "
                + "Manage Channels.\n\n**Locks may not work in 1 channel**\n"
                + "- 1 channel: I couldn't reply once they're locked. *Automatic*");

    [Fact]
    public void With_nothing_left_out_the_summary_starts_with_the_findings()
        => ModerationDiagnosticsEmbeds.Module(Guild([], Roles().Filter(role => role.Id == Everyone || role.Id == MuteRole)),
                Analyze(Guild([], Roles().Filter(role => role.Id == Everyone || role.Id == MuteRole))), FixPlan.Empty)
            .Embed.Summary.ShouldBe("No problems found.");

    [Fact]
    public void The_preventive_sentence_counts_channels_nobody_muted_can_post_in()
    {
        var layout = Guild([Channel(), Channel(new ChannelId(101), DiscordChannelType.Text, None)], Roles(See));
        var plan = FixPlan.Of(layout, MuteRoleState.Of(Some(MuteRole), layout));

        ModerationDiagnosticsEmbeds.Module(layout, Analyze(layout), plan).Embed.Also.ShouldBe(
            "It would also add the mute role's deny on 2 channels where nobody muted can post yet, so a later change "
            + "can't open them.");
        ModerationDiagnosticsEmbeds.Module(layout, Analyze(layout), FixPlan.Empty).Embed.Also.ShouldBeEmpty();
    }

    [Fact]
    public void Ignored_members_are_listed_by_id_order()
        => Analyze(Guild([]), Ignoring(new DiagnosticsTarget.Member(new UserId(9)), new DiagnosticsTarget.Member(new UserId(3))))
            .IgnoredMembers.ShouldBe([new UserId(3), new UserId(9)]);

    [Fact]
    public void Manage_channels_alone_missing_is_its_own_setup_problem()
    {
        Analyze(Guild([], bot: Lockable & ~Only(DiscordPermission.ManageChannels))).Setup
            .ShouldBe([GuildFinding.BotMissingManageChannels]);
        Analyze(Guild([], bot: Lockable)).Setup.ShouldBeEmpty();
    }

    [Fact]
    public void The_channels_affected_count_each_action_separately()
    {
        var result = Analyze(Guild([
            Channel(),
            Channel(new ChannelId(101), DiscordChannelType.Text, None, MuteDeny, Role(MemberRole, allow: Speak))
        ]));

        result.ChannelsAffected(Affects.Mutes).ShouldBe(2);
        result.ChannelsAffected(Affects.Locks).ShouldBe(1);
    }

    [Fact]
    public void The_plan_counts_each_purposes_channels_and_bot_edits_are_never_preventive()
    {
        var layout = Guild([Channel(overwrites: MuteDeny), Channel(new ChannelId(101), DiscordChannelType.Text, None)], Roles(See));
        var plan = FixPlan.Of(layout, MuteRoleState.Of(Some(MuteRole), layout));

        plan.ChannelsFor(FixPurpose.BotOverwrite).ShouldBe(2);
        plan.ChannelsFor(FixPurpose.MuteRoleDeny).ShouldBe(1);
        plan.PreventiveChannels(Analyze(layout)).ShouldBe([new ChannelId(101)]);
    }
}
