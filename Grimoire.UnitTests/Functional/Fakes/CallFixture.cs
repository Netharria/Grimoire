// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;

namespace Grimoire.UnitTests.Functional.Fakes;

/// <summary>
///     A guild for any moderator command's tests: an owner, the bot at position 50 and a moderator at 20, who runs
///     the command. <see cref="Call" /> is what a shell copies.
/// </summary>
internal static class CallFixture
{
    public const string GuildName = "Test Server";
    public static readonly GuildId Guild = new(10);
    public static readonly UserId Owner = new(1);
    public static readonly UserId BotId = new(2);
    public static readonly UserId Moderator = new(30);
    public static readonly DateTimeOffset At = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    public static MemberSnapshot TheOwner => Member(Owner, int.MaxValue);
    public static MemberSnapshot TheBot => Member(BotId, 50, true);

    /// <summary>Named "mod", so an audit-log reason in a test reads "Locked by mod".</summary>
    public static MemberSnapshot TheModerator =>
        Member(Moderator, 20) with
        {
            User = User(Moderator) with { Username = Username.FromDiscord("mod") },
        };

    public static Invocation Slash(string command) =>
        new(
            command,
            InvocationKind.Slash,
            Guild,
            new ChannelId(20),
            Moderator,
            DiscordPermissions.None,
            At
        );

    public static UserSnapshot User(UserId id, bool bot = false) =>
        new(id, Username.FromDiscord("someone"), None, "https://cdn.test/a.png", bot);

    /// <summary>A member whose top role is at <paramref name="top" />, holding a role there, plus any others.</summary>
    public static MemberSnapshot Member(
        UserId id,
        int top,
        bool bot = false,
        params (RoleId Role, int Position)[] more
    )
    {
        var roles = top > 0 ? [.. more, (new RoleId((id.Value * 1000) + 1), top)] : more;
        return new MemberSnapshot(
            Guild,
            User(id, bot),
            None,
            "https://cdn.test/a.png",
            toSeq(roles.Select(role => role.Role)),
            Math.Max(top, roles.Select(role => role.Position).DefaultIfEmpty(0).Max()),
            DiscordPermissions.None,
            DateTimeOffset.UnixEpoch,
            None
        )
        {
            RolePositions = toHashMap(roles),
        };
    }

    public static ActingMembers Acting(MemberSnapshot? invoker = null) =>
        new(invoker ?? TheModerator, TheBot, Owner);

    /// <summary>What the runner reads: the moderator (or <paramref name="invoker" />) acting, in this guild.</summary>
    public static ModeratorCallInput Call(MemberSnapshot? invoker = null) =>
        new(Acting(invoker), GuildName);

    /// <summary>The guild, the moderator and the bot, for a test that reads them through Discord.</summary>
    public static FakeDiscord Seed(FakeDiscord discord) =>
        discord.Has(new GuildSnapshot(Guild, GuildName, Owner)).Has(TheModerator).HasBot(TheBot);
}
