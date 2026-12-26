// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Features.Shared.SettingsCleanup;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Diagnostics.DiagnosticsTestData;

namespace Grimoire.UnitTests.Features.Shared.Diagnostics;

public sealed class ReportDetailTests
{
    private static readonly UserId _member = new(500);
    private static readonly UserId _ignored = new(501);
    private static readonly ChannelId _category = new(200);

    private static readonly FixReason _purpose = new("test", 0, "Test", "for a test.");

    private static ChannelSnapshot Snapshot(
        ulong id,
        DiscordChannelType type,
        Option<ChannelId> parent
    ) => new(new ChannelId(id), Some(TestGuild), $"c{id}", type, parent);

    private static PlannedEdit Edit(
        ChannelSnapshot channel,
        OverwriteTarget target,
        DiscordPermissions deny,
        Overwrite? before = null
    )
    {
        var was = before ?? Overwrite.None;
        return new PlannedEdit(
            channel,
            channel.Parent.IfNone(channel.Id),
            target,
            was,
            new Overwrite(was.Allowed, was.Denied | deny),
            [_purpose]
        );
    }

    [Fact]
    public void The_file_names_a_member_by_their_name_the_bot_as_me_and_others_by_id()
    {
        var style = TextStyle.File(Guild([]), HashMap((_member, "Mara (mara\\_s, 500)")));

        style.Member(_member).ShouldBe("Mara (mara\\_s, 500)");
        style.Member(BotUser).ShouldBe("grimoire (me)");
        style.Member(_ignored).ShouldBe("501");
    }

    [Fact]
    public void The_file_names_a_role_by_id_from_the_layout() =>
        TextStyle.File(Guild([])).RoleById(MuteRole).ShouldBe("Muted");

    [Fact]
    public void An_edit_counts_only_the_bits_it_adds()
    {
        var edit = Edit(
            Snapshot(100, DiscordChannelType.Text, None),
            new OverwriteTarget.Role(MuteRole),
            Only(DiscordPermission.SendMessages, DiscordPermission.AddReactions),
            new Overwrite(Only(DiscordPermission.ViewChannel), Only(DiscordPermission.SendMessages))
        );

        edit.Denied.ShouldBe(Only(DiscordPermission.AddReactions));
        edit.Allowed.ShouldBe(DiscordPermissions.None);
    }

    [Fact]
    public void A_category_lists_its_synced_channels_with_the_same_change_once_and_others_on_their_own()
    {
        var category = Snapshot(200, DiscordChannelType.Category, None);
        var text = Snapshot(201, DiscordChannelType.Text, Some(_category));
        var other = Snapshot(202, DiscordChannelType.Text, Some(_category));
        var voice = Snapshot(203, DiscordChannelType.Voice, Some(_category));
        var muted = new OverwriteTarget.Role(MuteRole);
        var send = Only(DiscordPermission.SendMessages);

        DiagnosticsEmbeds
            .Lines(
                [
                    Edit(category, muted, send),
                    Edit(text, muted, send),
                    Edit(other, muted, send),
                    Edit(voice, muted, send | Only(DiscordPermission.Connect)),
                ],
                TextStyle.File(Guild([]))
            )
            .ShouldBe(
                "- #200 (category): Muted: deny **Send Messages**\n"
                    + "  - Synced, same change: #201, #202\n"
                    + "  - #203: Muted: deny **Send Messages** and **Connect**\n"
            );
    }

    [Fact]
    public void A_channel_with_two_overwrites_changed_lists_both()
    {
        var channel = Snapshot(100, DiscordChannelType.Text, None);

        DiagnosticsEmbeds
            .Lines(
                [
                    Edit(
                        channel,
                        new OverwriteTarget.Role(MuteRole),
                        Only(DiscordPermission.SendMessages)
                    ),
                    Edit(
                        channel,
                        new OverwriteTarget.Member(BotUser),
                        Only(DiscordPermission.SendTtsMessages)
                    ),
                ],
                TextStyle.File(Guild([]))
            )
            .ShouldBe(
                "- #100: Muted: deny **Send Messages**; grimoire (me): deny **Send Text-to-Speech Messages**\n"
            );
    }

    [Fact]
    public void A_report_can_name_the_members_with_an_overwrite_and_the_ignored_members_but_not_the_bot() =>
        GuildState
            .Members(
                Guild([
                    Channel(
                        DiscordChannelType.Text,
                        Member(_member.Value, Only(DiscordPermission.SendMessages)),
                        BotMember(See),
                        Role(MuteRole, deny: Speak)
                    ),
                ]),
                SettingSamples.With(
                    Ignoring(
                        new DiagnosticsTarget.Member(_ignored),
                        new DiagnosticsTarget.Member(_member)
                    )
                )
            )
            .ShouldBe([_member, _ignored]);
}
