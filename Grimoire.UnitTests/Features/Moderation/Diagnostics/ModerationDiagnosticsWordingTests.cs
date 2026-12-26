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
using Grimoire.Settings.Domain.Documents;
using static Grimoire.UnitTests.Features.Moderation.Diagnostics.DiagnosticsTestData;

namespace Grimoire.UnitTests.Features.Moderation.Diagnostics;

/// <summary>Every piece of Moderation's wording, pinned exactly.</summary>
public sealed class ModerationDiagnosticsWordingTests
{
    [Theory]
    [InlineData(
        SetupKind.MuteRoleNotConfigured,
        "No mute role is set.",
        "run `/Mutes Create` to make one, or `/Mutes Set` to choose an existing role."
    )]
    [InlineData(
        SetupKind.MuteRoleMissing,
        "The mute role no longer exists.",
        "run `/Mutes Create` to make a new one, or `/Mutes Set` to choose another role."
    )]
    [InlineData(
        SetupKind.BotMissingManageRoles,
        "I don't have Manage Roles, so I can't mute, unmute or lock.",
        "in **Server Settings > Roles**, open my role, then **Permissions**, and turn on **Manage Roles**."
    )]
    [InlineData(
        SetupKind.MuteRoleAboveBot,
        "The mute role is at or above my highest role, so I can't give it.",
        "in **Server Settings > Roles**, drag my role above the mute role."
    )]
    [InlineData(
        SetupKind.BotMissingManageChannels,
        "I don't have Manage Channels, so `/Lock` refuses.",
        "in **Server Settings > Roles**, open my role, then **Permissions**, and turn on **Manage Channels**."
    )]
    public void Each_setup_problem_and_its_fix(SetupKind kind, string problem, string fix) =>
        ModerationDiagnosticsEmbeds
            .Describe(Finding(kind), TextStyle.Markdown)
            .ShouldBe((problem, fix));

    private static GuildFinding Finding(SetupKind kind) =>
        kind switch
        {
            SetupKind.MuteRoleNotConfigured => new GuildFinding.MuteRoleNotConfigured(),
            SetupKind.MuteRoleMissing => new GuildFinding.MuteRoleMissing(),
            SetupKind.BotMissingManageRoles => new GuildFinding.BotMissingManageRoles(),
            SetupKind.MuteRoleAboveBot => new GuildFinding.MuteRoleAboveBot(),
            _ => new GuildFinding.BotMissingManageChannels(),
        };

    [Theory]
    [InlineData(FindingKind.MuteRoleNotDenied, "The mute role doesn't stop muted members posting")]
    [InlineData(FindingKind.RolesLeakWhenMuted, "Roles can still post while muted")]
    [InlineData(
        FindingKind.MembersLeakWhenMuted,
        "Members' own permissions let them post while muted"
    )]
    [InlineData(FindingKind.BotCannotLock, "I can't lock these channels")]
    [InlineData(FindingKind.BotCannotLockThreads, "I can't lock threads in these channels")]
    [InlineData(
        FindingKind.CannotReplyWhenLocked,
        "I couldn't reply in these channels once they're locked"
    )]
    [InlineData(
        FindingKind.RolesLeakWhenLocked,
        "Roles can still post once these channels are locked"
    )]
    [InlineData(
        FindingKind.MembersLeakWhenLocked,
        "Members' own permissions let them post once these channels are locked"
    )]
    public void Each_kind_has_its_title(FindingKind kind, string title) =>
        ModerationDiagnostics.Title(kind).ShouldBe(title);

    [Fact]
    public void Each_fix_line_is_worded_for_every_channel_under_it()
    {
        var style = TextStyle.Markdown;
        ModerationDiagnostics
            .FixLine(new Remedy.Automatic(), FindingKind.MuteRoleNotDenied, style)
            .ShouldBe("*Fix automatically:* run `/Diagnostics Fix`.");
        ModerationDiagnostics
            .FixLine(
                new Remedy.GrantIn(General, [DiscordPermission.ManageRoles]),
                FindingKind.BotCannotLock,
                style
            )
            .ShouldBe(
                "*Fix by hand:* in each channel listed, open **Edit Channel > Permissions**, select my role, adding it "
                    + "with **+** if it isn't listed, and set each permission named to allow (**✓**)."
            );
        ModerationDiagnostics
            .FixLine(new Remedy.AllowOrIgnore(General), FindingKind.RolesLeakWhenLocked, style)
            .ShouldBe(
                "*Fix by hand:* in each channel listed, open **Edit Channel > Permissions**, select each role named, "
                    + "and set each permission named to neutral (**/**). If a role should keep posting once the channel "
                    + "is locked, ignore it instead with `/Diagnostics Ignore`."
            );
        ModerationDiagnostics
            .FixLine(new Remedy.AllowOrIgnore(General), FindingKind.MembersLeakWhenMuted, style)
            .ShouldBe(
                "*Fix by hand:* in each channel listed, open **Edit Channel > Permissions**, select each member "
                    + "named, and set each permission named to neutral (**/**). If a member should keep posting while "
                    + "muted, ignore them instead with `/Diagnostics Ignore`."
            );
    }

    [Fact]
    public void Each_change_is_named_by_what_it_is_for()
    {
        ModerationFixReasons.MuteRoleDeny.Heading.ShouldBe("Block muted members from posting");
        ModerationFixReasons.BotOverwrite.Heading.ShouldBe(
            "Make sure I can lock channels and still reply in them once they're locked"
        );
    }

    [Fact]
    public void Every_kind_has_its_summary_line()
    {
        var hidden = Role(BotRole, deny: Only(DiscordPermission.ManageRoles));
        var summary = ModerationDiagnostics
            .ModuleSection(
                Guild(
                    [
                        Channel(
                            General,
                            DiscordChannelType.Text,
                            None,
                            MuteDeny,
                            Member(7, Speak),
                            hidden
                        ),
                        Channel(
                            new ChannelId(101),
                            DiscordChannelType.Text,
                            None,
                            MuteDeny,
                            Role(MemberRole, Speak),
                            BotMember(
                                Speak
                                    | Only(
                                        DiscordPermission.EmbedLinks,
                                        DiscordPermission.ManageRoles
                                    )
                            )
                        ),
                    ],
                    bot: Lockable & ~Only(DiscordPermission.ManageMessages)
                ),
                Analyze(
                    Guild(
                        [
                            Channel(
                                General,
                                DiscordChannelType.Text,
                                None,
                                MuteDeny,
                                Member(7, Speak),
                                hidden
                            ),
                            Channel(
                                new ChannelId(101),
                                DiscordChannelType.Text,
                                None,
                                MuteDeny,
                                Role(MemberRole, Speak),
                                BotMember(
                                    Speak
                                        | Only(
                                            DiscordPermission.EmbedLinks,
                                            DiscordPermission.ManageRoles
                                        )
                                )
                            ),
                        ],
                        bot: Lockable & ~Only(DiscordPermission.ManageMessages)
                    )
                ),
                FixPlan.Empty
            )
            .Embed.Summary;

        summary.ShouldBe(
            $"**Administrator roles (excluded):** <@&{AdminRole.Value}>  \n**Bot roles (excluded):** <@&{BotRole.Value}>\n\n"
                + "**Mutes may not work in 2 channels**\n"
                + "- 1 channel: roles can still post while muted. *Fix by hand*\n"
                + "- 1 channel: members' own permissions let them post while muted. *Fix by hand*\n\n"
                + "**Locks may not work in 2 channels**\n"
                + "- 1 channel: I can't lock them. *Fix by hand*\n"
                + "- 2 channels, 1 automatic: I can't lock their threads.\n"
                + "- 1 channel: roles can still post once they're locked. *Fix by hand*\n"
                + "- 1 channel: members' own permissions let them post once they're locked. *Fix by hand*"
        );
    }

    [Fact]
    public void Reply_kind_and_setup_problems_sit_in_their_own_blocks() =>
        ModerationDiagnostics
            .ModuleSection(
                Guild(
                    [Channel(overwrites: MuteDeny)],
                    bot: Lockable & ~Only(DiscordPermission.ManageChannels)
                ),
                Analyze(
                    Guild(
                        [Channel(overwrites: MuteDeny)],
                        bot: Lockable & ~Only(DiscordPermission.ManageChannels)
                    )
                ),
                FixPlan.Empty
            )
            .Embed.Summary.ShouldBe(
                $"**Administrator roles (excluded):** <@&{AdminRole.Value}>  \n**Bot roles (excluded):** <@&{BotRole.Value}>\n\n"
                    + "**Setup problems**\n- I don't have Manage Channels, so `/Lock` refuses. *Fix by hand:* in "
                    + $"**Server Settings > Roles**, open **<@&{BotRole.Value}>** (my role), then **Permissions**, and "
                    + "turn on **Manage Channels**.\n\n**Locks may not work in 1 channel**\n"
                    + "- 1 channel: I couldn't reply once they're locked. *Fix automatically*"
            );

    [Fact]
    public void With_nothing_left_out_the_summary_starts_with_the_findings() =>
        ModerationDiagnostics
            .ModuleSection(
                Guild([], Roles().Filter(role => role.Id == Everyone || role.Id == MuteRole)),
                Analyze(
                    Guild([], Roles().Filter(role => role.Id == Everyone || role.Id == MuteRole))
                ),
                FixPlan.Empty
            )
            .Embed.Summary.ShouldBe("No problems found.");

    [Fact]
    public void The_changes_say_what_each_is_for_and_where_muted_members_already_cant_post()
    {
        var layout = Guild([
            Channel(),
            Channel(new ChannelId(101), DiscordChannelType.Text, None, Role(Everyone, deny: Speak)),
            Channel(new ChannelId(102), DiscordChannelType.Text, None, MuteDeny),
        ]);
        var plan = FixPlan.Of(
            layout,
            ModerationChanges.Of(layout, MuteRoleState.Of(Some(MuteRole), layout))
        );

        ModerationDiagnostics
            .ModuleSection(layout, Analyze(layout), plan)
            .Embed.FixChanges.ShouldBe([
                "block muted members from posting in 2 channels (in 1 of them they already can't, and this keeps it that "
                    + "way if permissions change later)",
                "make sure I can lock all 3 channels and still reply in them once they're locked",
            ]);
    }

    [Fact]
    public void Where_muted_members_already_cant_post_anywhere_it_isnt_said_and_two_channels_are_both()
    {
        var layout = Guild(
            [Channel(), Channel(new ChannelId(101), DiscordChannelType.Text, None)],
            Roles(See)
        );
        var plan = FixPlan.Of(
            layout,
            ModerationChanges.Of(layout, MuteRoleState.Of(Some(MuteRole), layout))
        );

        ModerationDiagnostics
            .ModuleSection(layout, Analyze(layout), plan)
            .Embed.FixChanges.ShouldBe([
                "block muted members from posting in 2 channels",
                "make sure I can lock both channels and still reply in them once they're locked",
            ]);
    }

    [Fact]
    public void Ignored_members_are_listed_by_id_order() =>
        Analyze(
            Guild([]),
            Ignoring(
                new DiagnosticsTarget.Member(new UserId(9)),
                new DiagnosticsTarget.Member(new UserId(3))
            )
        )
            .IgnoredMembers.ShouldBe([new UserId(3), new UserId(9)]);

    [Fact]
    public void Manage_channels_alone_missing_is_its_own_setup_problem()
    {
        Analyze(Guild([], bot: Lockable & ~Only(DiscordPermission.ManageChannels)))
            .Setup.ShouldBe([new GuildFinding.BotMissingManageChannels()]);
        Analyze(Guild([], bot: Lockable)).Setup.ShouldBeEmpty();
    }

    [Fact]
    public void The_channels_affected_count_each_action_separately()
    {
        var result = Analyze(
            Guild([
                Channel(),
                Channel(
                    new ChannelId(101),
                    DiscordChannelType.Text,
                    None,
                    MuteDeny,
                    Role(MemberRole, Speak)
                ),
            ])
        );

        result.ChannelsAffected(Affects.Mutes).ShouldBe(2);
        result.ChannelsAffected(Affects.Locks).ShouldBe(1);
    }

    [Fact]
    public void The_plan_counts_each_purposes_channels_and_bot_edits_are_never_preventive()
    {
        var layout = Guild(
            [
                Channel(overwrites: MuteDeny),
                Channel(new ChannelId(101), DiscordChannelType.Text, None),
            ],
            Roles(See)
        );
        var plan = FixPlan.Of(
            layout,
            ModerationChanges.Of(layout, MuteRoleState.Of(Some(MuteRole), layout))
        );

        plan.ChannelsFor(ModerationFixReasons.BotOverwrite).ShouldBe(2);
        plan.ChannelsFor(ModerationFixReasons.MuteRoleDeny).ShouldBe(1);
        ModerationDiagnostics
            .PreventiveChannels(plan, Analyze(layout))
            .ShouldBe([new ChannelId(101)]);
    }
}
