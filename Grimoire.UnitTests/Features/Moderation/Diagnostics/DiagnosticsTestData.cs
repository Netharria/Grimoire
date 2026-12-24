// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Features.Shared.ChannelLocks;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Moderation.Diagnostics;

/// <summary>
///     A guild layout for the diagnostics' tests: @everyone, a mute role, a moderator, an administrator, a member role
///     and the bot's own role; one text channel, General; and the bot, an Administrator unless a test says otherwise.
/// </summary>
internal static class DiagnosticsTestData
{
    public static readonly GuildId TestGuild = new(1);
    public static readonly RoleId Everyone = new(1);
    public static readonly RoleId MuteRole = new(10);
    public static readonly RoleId ModeratorRole = new(20);
    public static readonly RoleId AdminRole = new(30);
    public static readonly RoleId MemberRole = new(40);
    public static readonly RoleId BotRole = new(50);
    public static readonly UserId BotUser = new(2);
    public static readonly ChannelId General = new(100);

    public static readonly DiscordPermissions Speak = LockPermissions.TextSet;
    public static readonly DiscordPermissions VoiceSpeak = LockPermissions.VoiceSet;
    public static readonly DiscordPermissions See = new(DiscordPermission.ViewChannel);

    /// <summary>What a bot needs to lock and reply anywhere, short of Administrator.</summary>
    public static readonly DiscordPermissions Lockable = new(
        DiscordPermission.ViewChannel,
        DiscordPermission.ManageRoles,
        DiscordPermission.ManageChannels,
        DiscordPermission.ManageMessages,
        DiscordPermission.SendMessages,
        DiscordPermission.SendThreadMessages,
        DiscordPermission.SendTtsMessages,
        DiscordPermission.AddReactions,
        DiscordPermission.EmbedLinks,
        DiscordPermission.Connect,
        DiscordPermission.Speak
    );

    /// <summary>The overwrite <c>/Mutes Create</c> puts on the mute role in a text channel.</summary>
    public static OverwriteSnapshot MuteDeny => Role(MuteRole, deny: Speak);

    public static DiscordPermissions Only(params DiscordPermission[] permissions) =>
        new(permissions);

    public static RoleSnapshot RoleOf(
        RoleId id,
        string name,
        int position,
        DiscordPermissions permissions,
        bool bot = false
    ) => new(id, TestGuild, name, position, permissions, bot) { IsBotRole = bot };

    public static Seq<RoleSnapshot> Roles(
        DiscordPermissions? everyone = null,
        int muteRolePosition = 5
    ) =>
        [
            RoleOf(Everyone, "@everyone", 0, everyone ?? (See | Speak | VoiceSpeak)),
            RoleOf(MemberRole, "Member", 2, DiscordPermissions.None),
            RoleOf(ModeratorRole, "Moderator", 3, DiscordPermissions.None),
            RoleOf(MuteRole, "Muted", muteRolePosition, DiscordPermissions.None),
            RoleOf(AdminRole, "Admin", 8, Only(DiscordPermission.Administrator)),
            RoleOf(BotRole, "Grimoire", 10, DiscordPermissions.None, true),
        ];

    public static OverwriteSnapshot Role(
        RoleId id,
        DiscordPermissions? allow = null,
        DiscordPermissions? deny = null
    ) =>
        new(
            new OverwriteTarget.Role(id),
            new Overwrite(allow ?? DiscordPermissions.None, deny ?? DiscordPermissions.None)
        );

    public static OverwriteSnapshot Member(
        ulong id,
        DiscordPermissions allow,
        DiscordPermissions? deny = null
    ) =>
        new(
            new OverwriteTarget.Member(new UserId(id)),
            new Overwrite(allow, deny ?? DiscordPermissions.None)
        );

    public static OverwriteSnapshot BotMember(
        DiscordPermissions allow,
        DiscordPermissions? deny = null
    ) => Member(BotUser.Value, allow, deny);

    public static ChannelLayout Channel(
        DiscordChannelType type = DiscordChannelType.Text,
        params OverwriteSnapshot[] overwrites
    ) => Channel(General, type, None, overwrites);

    public static ChannelLayout Channel(
        ChannelId id,
        DiscordChannelType type,
        Option<ChannelId> parent,
        params OverwriteSnapshot[] overwrites
    ) =>
        new(
            new ChannelSnapshot(id, Some(TestGuild), $"c{id.Value}", type, parent),
            toSeq(overwrites)
        );

    public static MemberSnapshot Bot(DiscordPermissions? permissions = null, int top = 10) =>
        new(
            TestGuild,
            new UserSnapshot(
                BotUser,
                Username.FromDiscord("grimoire"),
                None,
                "https://cdn.test/b.png",
                true
            ),
            None,
            "https://cdn.test/b.png",
            [BotRole],
            top,
            permissions ?? Only(DiscordPermission.Administrator),
            DateTimeOffset.UnixEpoch,
            None
        );

    public static GuildLayout Guild(
        IEnumerable<ChannelLayout> channels,
        Seq<RoleSnapshot>? roles = null,
        DiscordPermissions? bot = null,
        int botTop = 10
    ) => new(TestGuild, roles ?? Roles(), toSeq(channels), Bot(bot, botTop));

    public static DiagnosticsIgnoreList Ignoring(params DiagnosticsTarget[] targets) =>
        DiagnosticsIgnoreList.Empty.Add(targets).Document;

    public static DiagnosticsResult Analyze(
        GuildLayout layout,
        DiagnosticsIgnoreList? ignores = null
    ) =>
        ModerationDiagnostics.Analyze(
            layout,
            Some(MuteRole),
            ignores ?? DiagnosticsIgnoreList.Empty
        );

    public static DiagnosticsResult AnalyzeWithoutMuteRole(GuildLayout layout) =>
        ModerationDiagnostics.Analyze(layout, None, DiagnosticsIgnoreList.Empty);

    public static Seq<T> Of<T>(DiagnosticsResult result)
        where T : ChannelFinding => toSeq(result.Channels.OfType<T>());
}
