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

namespace Grimoire.UnitTests.Features.Moderation.Diagnostics;

public sealed class BotNeedsTests
{
    [Fact]
    public void The_server_set_is_the_lock_sets_the_bots_own_allows_and_connect() =>
        BotNeeds.Server.ShouldBe(
            Only(
                DiscordPermission.ViewChannel,
                DiscordPermission.SendMessages,
                DiscordPermission.SendThreadMessages,
                DiscordPermission.SendTtsMessages,
                DiscordPermission.EmbedLinks,
                DiscordPermission.AddReactions,
                DiscordPermission.ManageMessages,
                DiscordPermission.Connect,
                DiscordPermission.Speak
            )
        );
}

public sealed class TrimmedPlanTests
{
    private static readonly OverwriteTarget _mute = new OverwriteTarget.Role(MuteRole);

    /// <summary>Lockable without Send Text-to-Speech Messages: what a server that took it away gives the bot.</summary>
    private static readonly DiscordPermissions _noTts =
        Lockable & ~Only(DiscordPermission.SendTtsMessages);

    private static FixPlan Plan(GuildLayout layout) =>
        FixPlan.Of(layout, ModerationChanges.Of(layout, MuteRoleState.Of(Some(MuteRole), layout)));

    [Fact]
    public void A_bit_the_bot_doesnt_hold_is_left_out_of_the_edit_and_listed()
    {
        var layout = Guild([Channel()], bot: _noTts);
        var plan = Plan(layout);

        plan.Edits.Filter(edit => edit.Target == _mute)
            .ShouldHaveSingleItem()
            .After.Denied.ShouldBe(Speak & ~Only(DiscordPermission.SendTtsMessages));
        plan.Trimmed.ShouldBe([
            new TrimmedBit(layout.Channels[0].Channel, General, DiscordPermission.SendTtsMessages),
        ]);
    }

    [Fact]
    public void A_channel_a_person_granted_manage_permissions_in_is_not_trimmed()
    {
        var plan = Plan(
            Guild(
                [Channel(overwrites: BotMember(Only(DiscordPermission.ManageRoles)))],
                bot: _noTts
            )
        );

        plan.Trimmed.ShouldBeEmpty();
        plan.Edits.Filter(edit => edit.Target == _mute)
            .ShouldHaveSingleItem()
            .After.Denied.ShouldBe(Speak);
    }

    [Fact]
    public void A_trimmed_edit_that_changes_nothing_is_not_planned()
    {
        var plan = Plan(
            Guild(
                [
                    Channel(
                        overwrites:
                        [
                            Role(MuteRole, deny: Speak & ~Only(DiscordPermission.SendTtsMessages)),
                            BotMember(BotOverwrite.Allows),
                        ]
                    ),
                ],
                bot: _noTts
            )
        );

        plan.Edits.ShouldBeEmpty();
        plan.Trimmed.ShouldHaveSingleItem().Permission.ShouldBe(DiscordPermission.SendTtsMessages);
    }

    [Fact]
    public void An_administrator_bot_has_nothing_trimmed() =>
        Plan(Guild([Channel(DiscordChannelType.Voice)])).Trimmed.ShouldBeEmpty();
}

public sealed class MissingServerPermissionsTests
{
    private static readonly ChannelId _voice = new(300);
    private static readonly ChannelId _other = new(101);

    private static Seq<MissingPermission> Missing(DiagnosticsResult result) =>
        result
            .Setup.Choose(finding =>
                finding is GuildFinding.BotMissingServerPermissions(var missing)
                    ? Some(missing)
                    : None
            )
            .Bind(missing => missing);

    [Fact]
    public void A_missing_bit_is_a_setup_problem_naming_the_channels_it_was_trimmed_in()
    {
        var layout = Guild(
            [Channel(), Channel(_other, DiscordChannelType.Text, None)],
            bot: Lockable & ~Only(DiscordPermission.SendTtsMessages)
        );

        Missing(Analyze(layout))
            .ShouldBe([
                new MissingPermission(
                    DiscordPermission.SendTtsMessages,
                    [layout.Channels[0].Channel, layout.Channels[1].Channel]
                ),
            ]);
    }

    [Fact]
    public void A_channel_a_person_granted_manage_permissions_in_is_not_listed()
    {
        var layout = Guild(
            [
                Channel(overwrites: BotMember(Only(DiscordPermission.ManageRoles))),
                Channel(_other, DiscordChannelType.Text, None),
            ],
            bot: Lockable & ~Only(DiscordPermission.SendTtsMessages)
        );

        Missing(Analyze(layout))
            .ShouldHaveSingleItem()
            .Channels.Map(channel => channel.Id)
            .ShouldBe([_other]);
    }

    [Fact]
    public void A_bit_no_channel_needs_is_not_reported() =>
        Missing(Analyze(Guild([Channel()], bot: Lockable & ~Only(DiscordPermission.Connect))))
            .ShouldBeEmpty();

    [Fact]
    public void Without_connect_and_speak_the_voice_channels_are_named_and_the_text_bits_are_still_written()
    {
        var layout = Guild(
            [Channel(), Channel(_voice, DiscordChannelType.Voice, None)],
            bot: Lockable & ~Only(DiscordPermission.Connect, DiscordPermission.Speak)
        );
        var result = Analyze(layout);

        Missing(result)
            .Map(missing =>
                $"{missing.Permission}: {string.Join(",", missing.Channels.Map(channel => channel.Id.Value))}"
            )
            .ShouldBe(["Connect: 300", "Speak: 300"]);
        FixPlan
            .Of(layout, ModerationChanges.Of(layout, MuteRoleState.Of(Some(MuteRole), layout)))
            .Edits.Exists(edit => edit.Channel.Id == General)
            .ShouldBeTrue();
    }

    [Fact]
    public void An_administrator_has_no_such_problem() =>
        Missing(Analyze(Guild([Channel(DiscordChannelType.Voice)]))).ShouldBeEmpty();

    [Fact]
    public void A_lock_bit_the_bot_lacks_is_a_server_grant_not_fix()
    {
        var finding = Analyze(
            Guild(
                [Channel(overwrites: MuteDeny)],
                bot: Lockable & ~Only(DiscordPermission.SendTtsMessages)
            )
        )
            .Channels.OfType<ChannelFinding.BotCannotLock>()
            .ShouldHaveSingleItem();

        finding.Missing.ShouldBe(DiscordPermission.SendTtsMessages);
        finding.Remedy.ShouldBe(
            new Remedy.GrantInServer(General, DiscordPermission.SendTtsMessages)
        );
    }

    [Fact]
    public void The_summary_groups_permissions_that_want_the_same_channels()
    {
        Seq<ChannelSnapshot> voice =
        [
            new(_voice, Some(TestGuild), "v", DiscordChannelType.Voice, None),
        ];
        Seq<ChannelSnapshot> text =
        [
            new(General, Some(TestGuild), "g", DiscordChannelType.Text, None),
            new(_other, Some(TestGuild), "o", DiscordChannelType.Text, None),
        ];

        ModerationDiagnosticsEmbeds
            .MissingProblem(
                [
                    new MissingPermission(DiscordPermission.Connect, voice),
                    new MissingPermission(DiscordPermission.Speak, voice),
                    new MissingPermission(DiscordPermission.SendTtsMessages, text),
                ],
                TextStyle.Markdown
            )
            .ShouldBe(
                "My role is missing **Connect** and **Speak** (1 voice channel) and **Send Text-to-Speech "
                    + "Messages** (2 channels), so I can't deny them to muted members or in locked channels there."
            );
        ModerationDiagnosticsEmbeds
            .MissingProblem(
                [new MissingPermission(DiscordPermission.ManageMessages, text)],
                TextStyle.Markdown
            )
            .ShouldBe(
                "My role is missing **Manage Messages** (2 channels), so mutes and locks can't fully work there."
            );
    }

    [Fact]
    public void The_setup_problems_fix_names_both_ways() =>
        ModerationDiagnosticsEmbeds
            .Describe(
                new GuildFinding.BotMissingServerPermissions([
                    new MissingPermission(DiscordPermission.Speak, []),
                ]),
                TextStyle.Markdown
            )
            .Fix.ShouldBe(
                "in **Server Settings > Roles**, open my role, then **Permissions**, and turn on **Speak**, which covers every "
                    + "channel; or in each of those channels, open **Edit Channel > Permissions**, select my role, adding "
                    + "it with **+** if it isn't listed, and set **Manage Permissions** to allow (**✓**)."
            );

    [Fact]
    public void The_file_lists_each_permission_with_its_channels()
    {
        var layout = Guild([Channel()], bot: Lockable & ~Only(DiscordPermission.SendTtsMessages));
        var result = Analyze(layout);

        var details = ModerationDiagnostics
            .Section(
                result,
                FixPlan.Of(
                    layout,
                    ModerationChanges.Of(layout, MuteRoleState.Of(Some(MuteRole), layout))
                ),
                TextStyle.File(layout)
            )
            .Details;

        details.ShouldContain("### Permissions my role is missing\n\n");
        details.ShouldContain(
            "**Send Text-to-Speech Messages** (1 channel)\n\n|   |   |   |\n|---|---|---|\n| #c100 |"
        );
    }
}
