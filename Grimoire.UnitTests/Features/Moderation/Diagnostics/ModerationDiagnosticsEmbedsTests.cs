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

/// <summary>Moderation's section of the report: the summary lines and the attached details.</summary>
public sealed class ModerationDiagnosticsEmbedsTests
{
    private static readonly ChannelId Second = new(101);
    private static readonly ChannelId Category = new(200);
    private static readonly ChannelId Inside = new(201);

    private static ModuleDiagnosis Module(GuildLayout layout, DiagnosticsIgnoreList? ignores = null)
    {
        var result = Analyze(layout, ignores);
        return ModerationDiagnosticsEmbeds.Module(layout, result, FixPlan.Of(layout, MuteRoleState.Of(Some(MuteRole), layout)));
    }

    [Fact]
    public void A_healthy_guild_says_no_problems_after_the_roles_left_out()
        => Module(Guild([Channel(overwrites: MuteDeny)])).Embed.Summary.ShouldBe(
            $"Administrator roles (excluded): <@&{AdminRole.Value}> · Bot roles (excluded): <@&{BotRole.Value}>\n\n"
            + "No problems found.");

    [Fact]
    public void The_file_names_roles_and_gives_members_ids()
        => Module(Guild([Channel(overwrites: MuteDeny)]), Ignoring(new DiagnosticsTarget.Role(ModeratorRole),
                new DiagnosticsTarget.Member(new UserId(999))))
            .File.Summary.ShouldStartWith(
                "Administrator roles (excluded): Admin · Bot roles (excluded): Grimoire · Ignored roles: Moderator · "
                + "Ignored members: 999");

    [Fact]
    public void The_embed_mentions_ignored_members()
        => Module(Guild([Channel(overwrites: MuteDeny)]), Ignoring(new DiagnosticsTarget.Member(new UserId(999))))
            .Embed.Summary.ShouldContain("Ignored members: <@999>");

    [Fact]
    public void Each_kind_is_one_line_with_its_channels_and_who_can_fix_it()
    {
        var summary = Module(Guild([
            Channel(General, DiscordChannelType.Text, None),
            Channel(Second, DiscordChannelType.Text, None, MuteDeny, Role(MemberRole, allow: Speak))
        ], bot: Lockable)).Embed.Summary;

        summary.ShouldContain("**Mutes may not work in 2 channels**\n"
                              + "- 1 channel: the mute role doesn't stop muted members there. *Automatic*\n"
                              + "- 1 channel: roles can still post while muted. *By hand*\n");
        summary.ShouldContain("- 1 channel: roles can still post once they're locked. *By hand*");
    }

    [Fact]
    public void A_kind_with_some_channels_of_each_says_how_many_are_automatic()
    {
        var hidden = Role(BotRole, deny: See);
        var summary = Module(Guild([
            Channel(General, DiscordChannelType.Text, None),
            Channel(Second, DiscordChannelType.Text, None, hidden)
        ], bot: Lockable)).Embed.Summary;

        summary.ShouldContain("- 2 channels, 1 automatic: the mute role doesn't stop muted members there.");
    }

    [Fact]
    public void A_setup_problem_is_by_hand()
        => Module(Guild([Channel(overwrites: MuteDeny)], Roles(muteRolePosition: 10), Lockable, botTop: 10)).Embed.Summary
            .ShouldContain("**Setup problems**\n- The mute role is at or above my highest role, so I can't give it. "
                           + "*By hand:* in Server Settings > Roles, drag my role above it.");

    [Fact]
    public void The_details_mark_each_fix_automatic_or_by_hand()
    {
        var details = Module(Guild([Channel(overwrites: Role(MemberRole, allow: Speak))], bot: Lockable)).File.Details;

        details.ShouldContain("Mutes may not work in these channels\n------------------------------------\n#c100\n"
                              + "  - The mute role doesn't deny the needed permissions here, so muted members can still "
                              + "post or speak.\n    Fix (automatic): run /Diagnostics Fix.\n");
        details.ShouldContain("  - Members with these roles can still post or speak while it's locked: Member.\n"
                              + "    Fix (by hand): remove the allow for those roles in this channel, or ignore the "
                              + "roles if that is intended.\n");
        details.ShouldContain("  - Once it's locked, I can't reply here: I'd lose Send Messages.\n"
                              + "    Fix (automatic): run /Diagnostics Fix.\n");
    }

    [Fact]
    public void The_details_list_what_fix_would_change_with_synced_channels_under_their_category()
    {
        var details = Module(Guild([
            Channel(Category, DiscordChannelType.Category, None),
            Channel(Inside, DiscordChannelType.Text, Some(Category)),
            Channel(Second, DiscordChannelType.Text, None, BotMember(BotOverwrite())),
        ], Roles(See), Lockable)).File.Details;

        details.ShouldContain("What /Diagnostics Fix would change\n----------------------------------\n"
                              + "- #c200 (category) and its 1 synced channel: mute role deny, my permissions "
                              + "(prevents a later leak)\n- #c101: mute role deny (prevents a later leak)\n");
    }

    [Fact]
    public void The_details_list_the_channels_fix_cant_change_and_what_to_grant()
        => Module(Guild([Channel(overwrites: Role(BotRole, deny: Only(DiscordPermission.ManageRoles)))], bot: Lockable))
            .File.Details.ShouldContain("Fix can't change these channels\n-------------------------------\n"
                                        + "- #c100: give my role Manage Roles in #c100's permissions, or remove the "
                                        + "deny that takes it away.\n");

    [Fact]
    public void The_section_counts_its_problems_and_names_their_kinds()
    {
        var section = Module(Guild([Channel()], bot: Lockable)).Embed;

        section.Problems.ShouldBe(2);
        section.Automatic.ShouldBe(2);
        section.Kinds.ShouldBe(["mute_role_not_denied", "cannot_reply_when_locked"]);
        section.FixChanges.ShouldBe(["the mute role's deny on 1 channel", "my own permissions on 1 channel"]);
        section.FixChannels.ShouldBe(1);
    }

    private static DiscordPermissions BotOverwrite() => Grimoire.Features.Moderation.Lock.BotOverwrite.Allows;
}
