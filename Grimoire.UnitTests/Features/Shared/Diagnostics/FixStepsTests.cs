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

public sealed class FixStepsTests
{
    private static readonly ChannelId _category = new(200);
    private static readonly ChannelId _inside = new(201);
    private static readonly ChannelId _alone = new(150);
    private static readonly OverwriteTarget _bot = new OverwriteTarget.Member(BotUser);

    private static FixPlan Plan(GuildLayout layout) =>
        FixPlan.Of(layout, ModerationChanges.Of(layout, MuteRoleState.Of(Some(MuteRole), layout)));

    private static GuildLayout Grouped() =>
        Guild([
            Channel(_inside, DiscordChannelType.Text, Some(_category)),
            Channel(_alone, DiscordChannelType.Text, None),
            Channel(_category, DiscordChannelType.Category, None),
        ]);

    [Fact]
    public void Each_group_category_first_each_channel_the_bot_then_the_mute_role()
    {
        var groups = FixSteps.Of(Plan(Grouped()));

        groups.Map(group => group.FixedAt).ShouldBe([_category, _alone]);
        groups[0].Channels.Map(channel => channel.Channel.Id).ShouldBe([_category, _inside]);
        groups
            .Bind(group => group.Channels)
            .ForAll(channel =>
                channel
                    .Steps.Map(step => step.Purposes.Head.IfNone(ModerationFixReasons.BotOverwrite))
                    .SequenceEqual([
                        ModerationFixReasons.BotOverwrite,
                        ModerationFixReasons.MuteRoleDeny,
                    ])
            )
            .ShouldBeTrue();
        FixSteps.Channels(groups).ShouldBe(3);
    }

    [Fact]
    public void A_step_holds_the_planned_overwrite_whole()
    {
        var plan = Plan(
            Guild([Channel(overwrites: BotMember(Only(DiscordPermission.AttachFiles)))])
        );

        FixSteps
            .Of(plan)
            .Bind(group => group.Channels)
            .Bind(channel => channel.Steps)
            .Find(step => step.Target == _bot)
            .ShouldBeSome()
            .Value.ShouldBe(plan.Edits.Find(edit => edit.Target == _bot).ShouldBeSome().After);
    }

    [Fact]
    public void A_blocked_group_has_no_steps()
    {
        var hidden = Role(BotRole, deny: See);
        FixSteps.Of(Plan(Guild([Channel(overwrites: hidden)], bot: Lockable))).ShouldBeEmpty();
    }

    [Fact]
    public void After_an_outage_nothing_is_tried()
    {
        var groups = FixSteps.Of(Plan(Grouped()));
        var first = groups[0].Channels[0].Steps[0];
        Seq<StepResult> sofar = [new StepResult.Failed(first, new Unavailable("down"))];

        FixSteps
            .Skip(sofar, groups[1], groups[1].Channels[0].Steps[0])
            .ShouldBe(NotTriedBecause.Outage);
    }

    [Fact]
    public void After_its_categorys_failure_a_synced_channel_is_not_tried_but_another_group_is()
    {
        var groups = FixSteps.Of(Plan(Grouped()));
        Seq<StepResult> sofar =
        [
            new StepResult.Failed(groups[0].Channels[0].Steps[0], new Forbidden("no")),
        ];

        FixSteps
            .Skip(sofar, groups[0], groups[0].Channels[1].Steps[0])
            .ShouldBe(NotTriedBecause.CategoryFailed);
        FixSteps
            .Skip(sofar, groups[0], groups[0].Channels[0].Steps[1])
            .ShouldBe(NotTriedBecause.ChannelFailed);
        FixSteps.Skip(sofar, groups[1], groups[1].Channels[0].Steps[0]).IsNone.ShouldBeTrue();
    }

    [Fact]
    public void After_a_synced_channels_failure_the_rest_of_its_group_goes_on()
    {
        var groups = FixSteps.Of(
            Plan(
                Guild([
                    Channel(_inside, DiscordChannelType.Text, Some(_category)),
                    Channel(new ChannelId(202), DiscordChannelType.Text, Some(_category)),
                    Channel(_category, DiscordChannelType.Category, None),
                ])
            )
        );
        Seq<StepResult> sofar =
        [
            new StepResult.Failed(groups[0].Channels[1].Steps[0], new Forbidden("no")),
        ];

        FixSteps.Skip(sofar, groups[0], groups[0].Channels[2].Steps[0]).IsNone.ShouldBeTrue();
    }

    [Fact]
    public void Only_a_refusal_a_gone_channel_or_an_outage_is_a_result()
    {
        FixSteps.IsResult(new Forbidden("no")).ShouldBeTrue();
        FixSteps.IsResult(new NotFound("gone")).ShouldBeTrue();
        FixSteps.IsResult(new Unavailable("down")).ShouldBeTrue();
        FixSteps.IsResult(new Invalid("bad")).ShouldBeFalse();
        FixSteps.IsResult(Error.New("boom")).ShouldBeFalse();
    }

    /// <summary>
    ///     Over generated layouts: with every step written, nothing is left to plan but the blocked groups, every finding
    ///     Fix could resolve is gone, and no channel synced before is unsynced after.
    /// </summary>
    [Fact]
    public void Writing_every_step_leaves_only_whats_by_hand()
    {
        for (var seed = 0; seed < 400; seed++)
        {
            var layout = FixPlanTests.Generated(new Random(seed));
            var plan = Plan(layout);
            var steps = FixSteps
                .Of(plan)
                .Bind(group => group.Channels)
                .Bind(channel => channel.Steps);
            var after = layout.Apply(steps.Map(step => (step.Channel.Id, step.Target, step.Value)));

            Plan(after).Edits.ShouldBeEmpty($"seed {seed}");
            Analyze(after)
                .Channels.Filter(finding => finding.Remedy is Remedy.Automatic)
                .ShouldBeEmpty($"seed {seed}");
            var before = layout.Groups();
            var now = after.Groups();
            layout
                .Channels.Filter(channel => before.CategoryOf(channel).IsSome)
                .Filter(channel =>
                    now.CategoryOf(after.Channel(channel.Channel.Id).IfNone(channel)).IsNone
                )
                .ShouldBeEmpty($"seed {seed}");
        }
    }
}

public sealed class GuildLayoutTests
{
    private static readonly OverwriteTarget _mute = new OverwriteTarget.Role(MuteRole);

    [Fact]
    public void WithRole_adds_a_role_and_replaces_one_with_the_same_id()
    {
        var layout = Guild([]);
        var added = RoleOf(new RoleId(77), "Muted", 1, DiscordPermissions.None);
        var renamed = RoleOf(MuteRole, "Silenced", 5, DiscordPermissions.None);

        layout.WithRole(added).Roles.Find(role => role.Id == added.Id).ShouldBeSome();
        layout.WithRole(added).Roles.Count.ShouldBe(layout.Roles.Count + 1);
        layout
            .WithRole(renamed)
            .Roles.Filter(role => role.Id == MuteRole)
            .ShouldHaveSingleItem()
            .Name.ShouldBe("Silenced");
    }

    [Fact]
    public void Apply_replaces_adds_keeps_other_targets_and_ignores_an_unknown_channel()
    {
        var layout = Guild([Channel(overwrites: [MuteDeny, Role(MemberRole, See)])]);
        var denied = new Overwrite(DiscordPermissions.None, VoiceSpeak);
        var bot = new Overwrite(See, DiscordPermissions.None);

        var after = layout.Apply([
            (General, _mute, denied),
            (General, new OverwriteTarget.Member(BotUser), bot),
            (new ChannelId(999), _mute, denied),
        ]);

        var overwrites = after.Channels.ShouldHaveSingleItem().Overwrites;
        overwrites.Find(entry => entry.Target == _mute).ShouldBeSome().Value.ShouldBe(denied);
        overwrites
            .Find(entry => entry.Target == new OverwriteTarget.Member(BotUser))
            .ShouldBeSome()
            .Value.ShouldBe(bot);
        overwrites
            .Find(entry => entry.Target == new OverwriteTarget.Role(MemberRole))
            .ShouldBeSome()
            .Value.Allowed.ShouldBe(See);
        overwrites.Count.ShouldBe(3);
    }
}
