// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Features.Shared;
using Grimoire.Settings.Domain.Documents;
using static Grimoire.UnitTests.Features.Moderation.Diagnostics.DiagnosticsTestData;

namespace Grimoire.UnitTests.Features.Moderation.Diagnostics;

public sealed class ModerationDiagnosticsTests
{
    private static readonly ChannelId _category = new(200);
    private static readonly ChannelId _inside = new(201);

    [Fact]
    public void Channel_where_the_mute_role_is_denied_is_fine() =>
        Analyze(Guild([Channel(overwrites: MuteDeny)])).HasFindings.ShouldBeFalse();

    [Fact]
    public void Channel_without_a_mute_role_overwrite_is_reported_once() =>
        Of<ChannelFinding.MuteRoleNotDenied>(Analyze(Guild([Channel()]))).ShouldHaveSingleItem();

    [Fact]
    public void Channel_where_everyone_cannot_speak_needs_no_mute_overwrite() =>
        Analyze(Guild([Channel()], Roles(DiscordPermissions.None))).Channels.ShouldBeEmpty();

    [Fact]
    public void Role_with_an_allow_overwrite_is_reported_as_speaking_while_muted() =>
        Of<ChannelFinding.RolesLeak>(
                Analyze(Guild([Channel(overwrites: [MuteDeny, Role(MemberRole, Speak)])]))
            )
            .Filter(finding => finding.Affects is Affects.Mutes)
            .ShouldHaveSingleItem()
            .Roles.Map(entry => entry.Role.Id)
            .ShouldBe([MemberRole]);

    [Fact]
    public void Ignored_roles_are_not_reported_and_are_listed()
    {
        var result = Analyze(
            Guild([Channel(overwrites: [MuteDeny, Role(ModeratorRole, Speak)])]),
            Ignoring(new DiagnosticsTarget.Role(ModeratorRole))
        );

        Of<ChannelFinding.RolesLeak>(result).ShouldBeEmpty();
        result.IgnoredRoles.Map(role => role.Id).ShouldBe([ModeratorRole]);
    }

    [Fact]
    public void An_ignored_role_deleted_in_discord_is_listed_nowhere()
    {
        var result = Analyze(
            Guild([Channel(overwrites: MuteDeny)]),
            Ignoring(new DiagnosticsTarget.Role(new RoleId(999)))
        );

        result.IgnoredRoles.ShouldBeEmpty();
        result.AdministratorRoles.Map(role => role.Id).ShouldBe([AdminRole]);
    }

    [Fact]
    public void Administrator_roles_are_not_reported_and_are_listed_separately()
    {
        var result = Analyze(Guild([Channel(overwrites: [MuteDeny, Role(AdminRole, Speak)])]));

        Of<ChannelFinding.RolesLeak>(result).ShouldBeEmpty();
        result.AdministratorRoles.Map(role => role.Id).ShouldBe([AdminRole]);
        result.IgnoredRoles.ShouldBeEmpty();
    }

    [Fact]
    public void Ignoring_an_administrator_role_does_not_list_it_twice()
    {
        var result = Analyze(Guild([]), Ignoring(new DiagnosticsTarget.Role(AdminRole)));

        result.AdministratorRoles.Count.ShouldBe(1);
        result.IgnoredRoles.ShouldBeEmpty();
    }

    [Fact]
    public void Member_overwrite_that_allows_speaking_is_reported_for_mutes_and_locks()
    {
        var leaks = Of<ChannelFinding.MembersLeak>(
            Analyze(Guild([Channel(overwrites: [MuteDeny, Member(999, Speak)])]))
        );

        leaks.Map(finding => finding.Affects).ShouldBe([Affects.Mutes, Affects.Locks]);
        leaks
            .Bind(finding => finding.Members)
            .ShouldBe([(new UserId(999), Speak), (new UserId(999), Speak)]);
    }

    [Fact]
    public void Ignored_members_are_not_reported_and_are_listed()
    {
        var result = Analyze(
            Guild([Channel(overwrites: [MuteDeny, Member(999, Speak), Member(888, Speak)])]),
            Ignoring(new DiagnosticsTarget.Member(new UserId(999)))
        );

        var leaks = Of<ChannelFinding.MembersLeak>(result);
        leaks.Map(finding => finding.Affects).ShouldBe([Affects.Mutes, Affects.Locks]);
        leaks
            .ForAll(finding => finding.Members.Map(entry => entry.Member) == Seq(new UserId(888)))
            .ShouldBeTrue();
        result.IgnoredMembers.ShouldBe([new UserId(999)]);
    }

    [Fact]
    public void The_bots_own_member_overwrite_is_never_a_leak() =>
        Analyze(Guild([Channel(overwrites: [MuteDeny, BotMember(Speak)])]))
            .Channels.ShouldBeEmpty();

    [Fact]
    public void Voice_channels_are_checked_with_voice_permissions()
    {
        Analyze(Guild([Channel(DiscordChannelType.Voice, Role(MuteRole, deny: VoiceSpeak))]))
            .Channels.ShouldBeEmpty();
        Of<ChannelFinding.MuteRoleNotDenied>(Analyze(Guild([Channel(DiscordChannelType.Voice)])))
            .ShouldHaveSingleItem();
    }

    [Fact]
    public void Without_a_mute_role_no_channel_mute_findings_are_produced()
    {
        var result = AnalyzeWithoutMuteRole(Guild([Channel()]));

        result.Setup.ShouldContain(new GuildFinding.MuteRoleNotConfigured());
        result.Channels.Filter(finding => finding.Affects is Affects.Mutes).ShouldBeEmpty();
    }

    [Fact]
    public void Channel_hidden_from_everyone_needs_no_mute_overwrite() =>
        Analyze(Guild([Channel(overwrites: Role(Everyone, deny: See))])).Channels.ShouldBeEmpty();

    [Fact]
    public void Role_that_may_see_and_speak_in_a_hidden_channel_is_reported_for_mutes_and_locks() =>
        Of<ChannelFinding.RolesLeak>(
                Analyze(
                    Guild([
                        Channel(
                            overwrites:
                            [
                                Role(Everyone, deny: See),
                                MuteDeny,
                                Role(ModeratorRole, See | Speak),
                            ]
                        ),
                    ])
                )
            )
            .Map(finding => (finding.Affects, finding.Roles.Single()))
            .Map(entry => (entry.Affects, entry.Item2.Role.Id, entry.Item2.Allows))
            .ShouldBe([
                (Affects.Mutes, ModeratorRole, Speak),
                (Affects.Locks, ModeratorRole, Speak),
            ]);

    [Fact]
    public void Member_overwrite_that_hides_the_channel_is_not_reported() =>
        Analyze(Guild([Channel(overwrites: [MuteDeny, Member(999, Speak, See)])]))
            .Channels.ShouldBeEmpty();

    [Fact]
    public void Bot_roles_are_not_reported_and_are_listed_separately()
    {
        var result = Analyze(Guild([Channel(overwrites: [MuteDeny, Role(BotRole, Speak)])]));

        result.Channels.ShouldBeEmpty();
        result.BotRoles.ShouldHaveSingleItem().Id.ShouldBe(BotRole);
    }

    [Fact]
    public void A_managed_role_that_isnt_a_bots_is_still_checked()
    {
        var booster = RoleOf(new RoleId(60), "Server Booster", 4, DiscordPermissions.None) with
        {
            IsManaged = true,
        };

        Of<ChannelFinding.RolesLeak>(
                Analyze(
                    Guild(
                        [Channel(overwrites: [MuteDeny, Role(booster.Id, Speak)])],
                        Roles().Add(booster)
                    )
                )
            )
            .ShouldNotBeEmpty();
    }

    [Fact]
    public void Role_with_an_allow_overwrite_keeps_speaking_in_a_locked_channel() =>
        Of<ChannelFinding.RolesLeak>(
                Analyze(Guild([Channel(overwrites: [MuteDeny, Role(ModeratorRole, Speak)])]))
            )
            .Filter(finding => finding.Affects is Affects.Locks)
            .ShouldHaveSingleItem()
            .Remedy.ShouldBe(new Remedy.AllowOrIgnore(General));

    [Fact]
    public void Existing_everyone_allow_is_replaced_by_the_lock() =>
        Of<ChannelFinding.RolesLeak>(
                Analyze(Guild([Channel(overwrites: [MuteDeny, Role(Everyone, Speak)])]))
            )
            .ShouldBeEmpty();

    [Fact]
    public void Media_channels_get_mute_checks_and_the_thread_check_but_no_lock_leak_checks()
    {
        var result = Analyze(
            Guild(
                [Channel(DiscordChannelType.GuildMedia, Role(ModeratorRole, Speak))],
                bot: Lockable & ~Only(DiscordPermission.ManageMessages)
            )
        );

        result
            .Channels.Map(finding => finding.Kind)
            .ShouldBe([FindingKind.MuteRoleNotDenied, FindingKind.BotCannotLockThreads]);
    }

    [Fact]
    public void Announcement_channels_are_not_checked() =>
        Analyze(Guild([Channel(DiscordChannelType.News)], bot: Lockable)).Channels.ShouldBeEmpty();

    [Fact]
    public void Bot_without_manage_roles_is_reported_once_and_no_channel_bot_checks_run()
    {
        var result = Analyze(Guild([Channel(overwrites: MuteDeny)], bot: See));

        result.Setup.ShouldContain(new GuildFinding.BotMissingManageRoles());
        result.Channels.ShouldBeEmpty();
    }

    [Fact]
    public void Mute_role_at_or_above_the_bots_top_role_is_reported() =>
        Analyze(Guild([], Roles(muteRolePosition: 10), Lockable))
            .Setup.ShouldContain(new GuildFinding.MuteRoleAboveBot());

    [Fact]
    public void Configured_mute_role_that_no_longer_exists_is_reported() =>
        ModerationDiagnostics
            .Analyze(Guild([]), Some(new RoleId(555)), DiagnosticsIgnoreList.Empty)
            .Setup.ShouldContain(new GuildFinding.MuteRoleMissing());

    [Fact]
    public void An_administrator_bot_gets_no_bot_checks() =>
        Analyze(Guild([Channel(overwrites: [MuteDeny, Role(Everyone, deny: See)])]))
            .Channels.ShouldBeEmpty();

    [Fact]
    public void A_bot_without_manage_roles_in_a_channel_cannot_lock_it() =>
        Of<ChannelFinding.BotCannotLock>(
                Analyze(
                    Guild(
                        [
                            Channel(
                                overwrites:
                                [
                                    MuteDeny,
                                    Role(BotRole, deny: Only(DiscordPermission.ManageRoles)),
                                    BotMember(Speak | Only(DiscordPermission.EmbedLinks)),
                                ]
                            ),
                        ],
                        bot: Lockable
                    )
                )
            )
            .ShouldHaveSingleItem()
            .Missing.ShouldBe(DiscordPermission.ManageRoles);

    [Fact]
    public void A_bot_missing_a_lock_bit_in_the_server_cannot_lock_without_its_manage_roles_overwrite()
    {
        var bot = Lockable & ~Only(DiscordPermission.AddReactions);

        Of<ChannelFinding.BotCannotLock>(
                Analyze(
                    Guild(
                        [
                            Channel(
                                overwrites:
                                [
                                    MuteDeny,
                                    BotMember(Speak | Only(DiscordPermission.EmbedLinks)),
                                ]
                            ),
                        ],
                        bot: bot
                    )
                )
            )
            .ShouldHaveSingleItem()
            .Missing.ShouldBe(DiscordPermission.AddReactions);
        Of<ChannelFinding.BotCannotLock>(
                Analyze(
                    Guild(
                        [
                            Channel(
                                overwrites:
                                [
                                    MuteDeny,
                                    BotMember(
                                        Speak
                                            | Only(
                                                DiscordPermission.ManageRoles,
                                                DiscordPermission.EmbedLinks
                                            )
                                    ),
                                ]
                            ),
                        ],
                        bot: bot
                    )
                )
            )
            .ShouldBeEmpty();
    }

    [Fact]
    public void A_lock_bit_the_bot_holds_in_the_category_is_enough()
    {
        var bot = Lockable & ~Only(DiscordPermission.AddReactions);
        var reply = BotMember(Speak | Only(DiscordPermission.EmbedLinks));
        var result = Analyze(
            Guild(
                [
                    Channel(
                        _category,
                        DiscordChannelType.Category,
                        None,
                        Role(BotRole, Only(DiscordPermission.AddReactions))
                    ),
                    Channel(_inside, DiscordChannelType.Text, Some(_category), MuteDeny, reply),
                ],
                bot: bot
            )
        );

        result.Channels.Filter(finding => finding.Channel.Id == _inside).ShouldBeEmpty();
    }

    [Fact]
    public void A_bot_without_manage_messages_cannot_lock_threads_in_text_forum_and_media_but_voice_is_fine()
    {
        var bot = Lockable & ~Only(DiscordPermission.ManageMessages);
        var reply = BotMember(Speak | Only(DiscordPermission.EmbedLinks));

        foreach (
            var type in new[]
            {
                DiscordChannelType.Text,
                DiscordChannelType.GuildForum,
                DiscordChannelType.GuildMedia,
            }
        )
            Of<ChannelFinding.BotCannotLockThreads>(
                    Analyze(Guild([Channel(type, MuteDeny, reply)], bot: bot))
                )
                .ShouldHaveSingleItem()
                .Missing.ShouldBe(DiscordPermission.ManageMessages);
        Of<ChannelFinding.BotCannotLockThreads>(
                Analyze(
                    Guild(
                        [
                            Channel(
                                DiscordChannelType.Voice,
                                Role(MuteRole, deny: VoiceSpeak),
                                reply
                            ),
                        ],
                        bot: bot
                    )
                )
            )
            .ShouldBeEmpty();
    }

    [Fact]
    public void A_bot_that_would_lose_send_messages_once_locked_cannot_reply() =>
        Of<ChannelFinding.CannotReplyWhenLocked>(
                Analyze(Guild([Channel(overwrites: MuteDeny)], bot: Lockable))
            )
            .ShouldHaveSingleItem()
            .Missing.ShouldBe(DiscordPermission.SendMessages);

    [Fact]
    public void Its_member_overwrite_or_its_roles_allow_lets_it_reply_once_locked()
    {
        var allows = Speak | Only(DiscordPermission.EmbedLinks);

        Of<ChannelFinding.CannotReplyWhenLocked>(
                Analyze(Guild([Channel(overwrites: [MuteDeny, BotMember(allows)])], bot: Lockable))
            )
            .ShouldBeEmpty();
        Of<ChannelFinding.CannotReplyWhenLocked>(
                Analyze(
                    Guild([Channel(overwrites: [MuteDeny, Role(BotRole, allows)])], bot: Lockable)
                )
            )
            .ShouldBeEmpty();
    }

    [Fact]
    public void Cannot_reply_is_not_reported_beside_a_lock_finding()
    {
        var result = Analyze(
            Guild(
                [
                    Channel(
                        overwrites:
                        [
                            MuteDeny,
                            Role(BotRole, deny: Only(DiscordPermission.ManageRoles)),
                        ]
                    ),
                ],
                bot: Lockable
            )
        );

        Of<ChannelFinding.BotCannotLock>(result).ShouldHaveSingleItem();
        Of<ChannelFinding.CannotReplyWhenLocked>(result).ShouldBeEmpty();
    }

    [Fact]
    public void A_category_gets_only_the_bot_checks()
    {
        var result = Analyze(
            Guild(
                [
                    Channel(
                        _category,
                        DiscordChannelType.Category,
                        None,
                        Role(BotRole, deny: Only(DiscordPermission.ManageRoles))
                    ),
                ],
                bot: Lockable
            )
        );

        result.Channels.Map(finding => finding.Kind).ShouldBe([FindingKind.BotCannotLock]);
    }

    [Fact]
    public void A_synced_channels_remedy_is_made_at_its_category()
    {
        var hidden = Role(BotRole, deny: See);
        var result = Analyze(
            Guild(
                [
                    Channel(_category, DiscordChannelType.Category, None, hidden),
                    Channel(_inside, DiscordChannelType.Text, Some(_category), hidden),
                ],
                bot: Lockable
            )
        );

        Of<ChannelFinding.MuteRoleNotDenied>(result)
            .ShouldHaveSingleItem()
            .Remedy.ShouldBe(new Remedy.GrantIn(_category, [DiscordPermission.ViewChannel]));
    }

    [Fact]
    public void A_channel_the_bot_can_edit_is_automatic() =>
        Of<ChannelFinding.MuteRoleNotDenied>(Analyze(Guild([Channel()], bot: Lockable)))
            .ShouldHaveSingleItem()
            .Remedy.ShouldBe(new Remedy.Automatic());

    [Fact]
    public void Batched_checks_equal_one_pass()
    {
        var layout = Guild(
            Enumerable
                .Range(0, 250)
                .Select(index =>
                    Channel(
                        new ChannelId(1000 + (ulong)index),
                        index % 3 == 0 ? DiscordChannelType.Voice : DiscordChannelType.Text,
                        None,
                        index % 2 == 0 ? [MuteDeny] : [Role(MemberRole, Speak)]
                    )
                ),
            bot: Lockable
        );
        var scope = ModerationDiagnostics.Scope(
            layout,
            Some(MuteRole),
            DiagnosticsIgnoreList.Empty
        );

        var batched = toSeq(layout.Channels.Chunk(100))
            .Bind(batch =>
                toSeq(batch).Bind(channel => ModerationDiagnostics.Check(scope, channel))
            );

        ModerationDiagnostics.Result(scope, batched).ShouldBe(Analyze(layout));
    }

    [Fact]
    public void Healthy_guild_has_no_findings() =>
        Analyze(Guild([Channel(overwrites: MuteDeny)])).HasFindings.ShouldBeFalse();
}
