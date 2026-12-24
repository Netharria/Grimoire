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
using Grimoire.Functional.Discord;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Diagnostics.DiagnosticsTestData;

namespace Grimoire.UnitTests.Features.Shared.Diagnostics;

public sealed class MuteRoleStateTests
{
    [Fact]
    public void None_set_is_not_configured() =>
        MuteRoleState.Of(None, Guild([])).ShouldBeOfType<MuteRoleState.NotConfigured>();

    [Fact]
    public void A_set_role_that_exists_is_present() =>
        MuteRoleState
            .Of(Some(MuteRole), Guild([]))
            .ShouldBeOfType<MuteRoleState.Present>()
            .Role.Id.ShouldBe(MuteRole);

    [Fact]
    public void A_set_role_that_is_gone_is_missing() =>
        MuteRoleState
            .Of(Some(new RoleId(555)), Guild([]))
            .ShouldBe(new MuteRoleState.Missing(new RoleId(555)));
}

public sealed class FixPlanTests
{
    private static readonly ChannelId _category = new(200);
    private static readonly ChannelId _inside = new(201);
    private static readonly OverwriteTarget _bot = new OverwriteTarget.Member(BotUser);
    private static readonly OverwriteTarget _mute = new OverwriteTarget.Role(MuteRole);

    private static FixPlan Plan(GuildLayout layout, bool muteRole = true) =>
        FixPlan.Of(
            layout,
            ModerationChanges.Of(layout, MuteRoleState.Of(muteRole ? Some(MuteRole) : None, layout))
        );

    [Fact]
    public void A_channel_without_the_mute_deny_gets_one_with_its_set() =>
        Plan(Guild([Channel(DiscordChannelType.Voice)]))
            .Edits.Filter(edit => edit.Target == _mute)
            .ShouldHaveSingleItem()
            .After.ShouldBe(new Overwrite(DiscordPermissions.None, VoiceSpeak));

    [Fact]
    public void A_category_gets_both_sets() =>
        Plan(Guild([Channel(_category, DiscordChannelType.Category, None)]))
            .Edits.Filter(edit => edit.Target == _mute)
            .ShouldHaveSingleItem()
            .After.Denied.ShouldBe(Speak | VoiceSpeak);

    [Fact]
    public void A_channel_that_already_has_the_deny_gets_no_mute_edit() =>
        Plan(Guild([Channel(overwrites: MuteDeny)]))
            .Edits.Filter(edit => edit.Target == _mute)
            .ShouldBeEmpty();

    [Fact]
    public void The_mute_roles_allow_of_the_set_is_removed() =>
        Plan(Guild([Channel(overwrites: Role(MuteRole, Speak | See))]))
            .Edits.Filter(edit => edit.Target == _mute)
            .ShouldHaveSingleItem()
            .After.ShouldBe(new Overwrite(See, Speak));

    [Fact]
    public void The_bots_overwrite_is_merged_and_keeps_its_other_bits()
    {
        var edit = Plan(
            Guild([
                Channel(
                    overwrites:
                    [
                        MuteDeny,
                        BotMember(
                            Only(DiscordPermission.Connect),
                            Only(DiscordPermission.SendMessages)
                        ),
                    ]
                ),
            ])
        )
            .Edits.ShouldHaveSingleItem();

        edit.Purposes.ShouldBe([ModerationFixReasons.BotOverwrite]);
        edit.After.ShouldBe(
            new Overwrite(
                Only(DiscordPermission.Connect) | BotOverwrite.Allows,
                DiscordPermissions.None
            )
        );
    }

    [Fact]
    public void Without_a_mute_role_only_the_bots_overwrite_is_planned() =>
        Plan(Guild([Channel()]), false)
            .Edits.Map(edit => toSeq(edit.Purposes))
            .ShouldBe([
                [ModerationFixReasons.BotOverwrite],
            ]);

    [Fact]
    public void Nothing_to_change_is_an_empty_plan() =>
        Plan(Guild([Channel(overwrites: [MuteDeny, BotMember(BotOverwrite.Allows)])]))
            .ShouldBe(FixPlan.Empty);

    [Fact]
    public void Announcement_channels_and_threads_are_not_planned() =>
        Plan(
            Guild([
                Channel(DiscordChannelType.News),
                Channel(new ChannelId(300), DiscordChannelType.PublicThread, None),
            ])
        )
            .Edits.ShouldBeEmpty();

    [Fact]
    public void A_synced_group_is_planned_together_category_first_with_the_same_edits()
    {
        var plan = Plan(
            Guild([
                Channel(_inside, DiscordChannelType.Text, Some(_category)),
                Channel(_category, DiscordChannelType.Category, None),
            ])
        );

        plan.Edits.Map(edit => edit.Channel.Id).Distinct().ShouldBe([_category, _inside]);
        plan.Edits.ForAll(edit => edit.FixedAt == _category).ShouldBeTrue();
        plan.Edits.Filter(edit => edit.Target == _mute)
            .Map(edit => edit.After)
            .Distinct()
            .ShouldHaveSingleItem();
    }

    [Fact]
    public void A_group_the_bot_cant_edit_is_blocked_whole()
    {
        var hidden = Role(BotRole, deny: Only(DiscordPermission.ManageRoles));
        var plan = Plan(
            Guild(
                [
                    Channel(_category, DiscordChannelType.Category, None, hidden),
                    Channel(_inside, DiscordChannelType.Text, Some(_category), hidden),
                ],
                bot: Lockable
            )
        );

        plan.Edits.ShouldBeEmpty();
        var remedy = new Remedy.GrantIn(_category, [DiscordPermission.ManageRoles]);
        plan.Blocked.ShouldBe([
            new BlockedFix(
                Channel(_category, DiscordChannelType.Category, None).Channel,
                _category,
                remedy
            ),
            new BlockedFix(
                Channel(_inside, DiscordChannelType.Text, Some(_category)).Channel,
                _category,
                remedy
            ),
        ]);
    }

    [Fact]
    public void A_deny_on_a_channel_nobody_muted_can_post_in_is_preventive()
    {
        var layout = Guild(
            [Channel(), Channel(new ChannelId(101), DiscordChannelType.Text, None)],
            Roles(See),
            Lockable
        );
        var plan = Plan(layout);

        var leaking = Guild([Channel()], bot: Lockable);

        ModerationDiagnostics.Preventive(plan, Analyze(layout)).ShouldBe(2);
        ModerationDiagnostics.Preventive(Plan(leaking), Analyze(leaking)).ShouldBe(0);
    }

    /// <summary>
    ///     Over generated layouts: every finding Fix can resolve has an edit on its channel, and every finding on a
    ///     channel Fix can't change is left to the moderators.
    /// </summary>
    [Fact]
    public void The_plan_and_the_remedies_agree()
    {
        for (var seed = 0; seed < 400; seed++)
        {
            var layout = Generated(new Random(seed));
            var result = Analyze(layout);
            var plan = Plan(layout);
            var edited = toSet(plan.Edits.Map(edit => edit.Channel.Id));
            var blocked = toSet(plan.Blocked.Map(entry => entry.Channel.Id));

            result
                .Channels.Filter(finding => finding.Remedy is Remedy.Automatic)
                .Filter(finding => !edited.Contains(finding.Channel.Id))
                .ShouldBeEmpty($"seed {seed}");
            result
                .Channels.Filter(finding =>
                    blocked.Contains(finding.Channel.Id) && finding.Remedy is Remedy.Automatic
                )
                .ShouldBeEmpty($"seed {seed}");
            var groups = layout.Groups();
            plan.Edits.Filter(edit =>
                {
                    var writable = BotWrites.CanWriteAll(
                        plan.CategoriesApplied(layout),
                        groups.For(
                            layout
                                .Channel(edit.Channel.Id)
                                .IfNone(() =>
                                    throw new InvalidOperationException(
                                        "A planned channel is in the layout."
                                    )
                                )
                        )
                    );
                    return (BotWrites.Changed(edit.Before, edit.After) & ~writable)
                        != DiscordPermissions.None;
                })
                .ShouldBeEmpty($"seed {seed}: every planned bit is writable");
        }
    }

    internal static GuildLayout Generated(Random random)
    {
        Seq<OverwriteSnapshot> pool =
        [
            MuteDeny,
            Role(MuteRole, deny: VoiceSpeak),
            Role(MuteRole, Speak),
            Role(MemberRole, Speak),
            Role(BotRole, deny: Only(DiscordPermission.ManageRoles)),
            Role(BotRole, deny: See),
            Role(BotRole, Speak | Only(DiscordPermission.EmbedLinks)),
            BotMember(Only(DiscordPermission.ManageRoles)),
            BotMember(Speak),
            Role(Everyone, deny: See),
            Role(Everyone, deny: Speak),
            Member(999, Speak),
        ];

        Seq<OverwriteSnapshot> Pick() =>
            toSeq(pool.Filter(_ => random.Next(4) == 0).DistinctBy(entry => entry.Target));

        Seq<DiscordChannelType> types =
        [
            DiscordChannelType.Text,
            DiscordChannelType.Voice,
            DiscordChannelType.Stage,
            DiscordChannelType.GuildForum,
            DiscordChannelType.GuildMedia,
            DiscordChannelType.News,
        ];
        Seq<DiscordPermissions> bots =
        [
            Only(DiscordPermission.Administrator),
            Lockable,
            Lockable & ~Only(DiscordPermission.AddReactions),
            Lockable & ~Only(DiscordPermission.ManageMessages),
            See | Only(DiscordPermission.ManageRoles),
            Lockable & ~Only(DiscordPermission.SendTtsMessages, DiscordPermission.Connect),
        ];

        var categories = toSeq(
            Enumerable
                .Range(0, random.Next(3))
                .Select(index =>
                    Channel(
                        new ChannelId(500 + (ulong)index),
                        DiscordChannelType.Category,
                        None,
                        [.. Pick()]
                    )
                )
        );
        var channels = toSeq(
            Enumerable
                .Range(0, 1 + random.Next(6))
                .Select(index =>
                {
                    var parent =
                        categories.IsEmpty || random.Next(2) == 0
                            ? Option<ChannelLayout>.None
                            : categories[random.Next(categories.Count)];
                    var synced = parent.IsSome && random.Next(2) == 0;
                    return Channel(
                        new ChannelId(600 + (ulong)index),
                        types[random.Next(types.Count)],
                        parent.Map(category => category.Channel.Id),
                        [
                            .. synced
                                ? parent.Map(category => category.Overwrites).IfNone([])
                                : Pick(),
                        ]
                    );
                })
        );
        return Guild(categories + channels, bot: bots[random.Next(bots.Count)]);
    }
}
