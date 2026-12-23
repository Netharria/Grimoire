// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.Features.Shared.Messages;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Leveling;

/// <summary>
///     A guild for the leveling tests: the bot at 50 with Manage Roles, a member at 5, and reward roles below the bot
///     (<see cref="Bronze" />, <see cref="Silver" />, <see cref="Gold" />), one above it and one managed.
/// </summary>
internal static class LevelingFixture
{
    public static readonly UserId Earner = new(40);
    public static readonly ChannelId General = new(20);
    public static readonly ChannelId ThreadChannel = new(21);
    public static readonly ChannelId Category = new(22);
    public static readonly RoleId Bronze = new(101);
    public static readonly RoleId Silver = new(102);
    public static readonly RoleId Gold = new(103);
    public static readonly RoleId Above = new(104);
    public static readonly RoleId Managed = new(105);
    public static readonly RoleId Everyone = new(Guild.Value);

    public static readonly Seq<RoleSnapshot> Roles =
    [
        Role(Everyone, 0, "@everyone"),
        Role(Bronze, 10, "Bronze"),
        Role(Silver, 11, "Silver"),
        Role(Gold, 12, "Gold"),
        Role(Above, 60, "Above"),
        Role(Managed, 13, "Managed", true),
    ];

    public static DiscordPermissions ManageRoles => new(DiscordPermission.ManageRoles);

    public static MemberSnapshot Bot => TheBot with { Permissions = ManageRoles };

    public static MemberSnapshot TheEarner => Member(Earner, 5);

    public static RoleSnapshot Role(
        RoleId id,
        int position,
        string name = "role",
        bool managed = false
    ) => new(id, Guild, name, position, DiscordPermissions.None, managed);

    public static RewardEntry Reward(RoleId role, int level, string? message = null) =>
        new(
            role,
            Level.FromDatabase(level),
            Optional(message).Map(text => RewardMessage.Create(text).ShouldSucceed())
        );

    public static LevelRewards RewardsOf(params RewardEntry[] rewards) =>
        rewards.Aggregate(LevelRewards.Empty, (document, reward) => document.Set(reward).Document);

    /// <summary>The guild, its roles, the bot and the earner.</summary>
    public static TestEnv Seeded(
        TestEnv env,
        MemberSnapshot? bot = null,
        MemberSnapshot? earner = null
    )
    {
        env.Discord.Has(
                new GuildSnapshot(
                    Guild,
                    GuildName,
                    Owner,
                    Some("https://cdn.test/icon.png"),
                    Roles.Map(role => role.Id)
                )
            )
            .HasBot(bot ?? Bot)
            .Has(earner ?? TheEarner);
        foreach (var role in Roles)
            env.Discord.Has(role);
        return env;
    }

    public static GuildLayout Layout(MemberSnapshot? bot = null, Seq<RoleSnapshot>? roles = null) =>
        new(Guild, roles ?? Roles, [], bot ?? Bot, Some("https://cdn.test/icon.png"));

    /// <summary>A message from <paramref name="poster" />, in <paramref name="channel" /> or #general.</summary>
    public static MessageContext Message(MemberSnapshot? poster = null, ChannelId? channel = null)
    {
        var at = channel ?? General;
        return new MessageContext(
            Guild,
            GuildName,
            at,
            at == ThreadChannel,
            new Dictionary<ChannelId, ChannelId?>
            {
                [ThreadChannel] = General,
                [General] = Category,
                [Category] = null,
            },
            new MessageId(900),
            MessageKind.Regular,
            new Poster.Member(poster ?? TheEarner, false),
            new MessageFacts(new MessageId(900), At, 4, 0, 0, false, 0, 0),
            new MessageCopy(Earner, At, "text", None, [])
        );
    }
}
