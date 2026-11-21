// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using DSharpPlus.Entities;
using Grimoire.Features.Moderation;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Moderation;

/// <summary>
///     A guild for the ported moderation actions (spec 3.3): an owner, the bot at position 50, a moderator at 20, and
///     targets below, level with and above them. The mute role sits at 40.
/// </summary>
internal static class ModerationFixture
{
    public const string GuildName = "Test Server";
    public static readonly GuildId Guild = new(10);
    public static readonly UserId Owner = new(1);
    public static readonly UserId BotId = new(2);
    public static readonly UserId Moderator = new(30);
    public static readonly UserId Target = new(40);
    public static readonly RoleId MuteRole = new(400);
    public static readonly SinId SinNumber = new(7);
    public static readonly DateTimeOffset At = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    public static Invocation Slash(string command) =>
        new(command, InvocationKind.Slash, Guild, new ChannelId(20), Moderator, DiscordPermissions.None, At);

    public static UserSnapshot User(UserId id, bool bot = false) =>
        new(id, Username.Create("someone"), None, "https://cdn.test/a.png", bot);

    /// <summary>A member whose top role is at <paramref name="top" />, holding a role there, plus any others.</summary>
    public static MemberSnapshot Member(UserId id, int top, bool bot = false, params (RoleId Role, int Position)[] more)
    {
        (RoleId Role, int Position)[] roles = top > 0 ? [..more, (new RoleId(id.Value * 1000 + 1), top)] : more;
        return new MemberSnapshot(Guild, User(id, bot), None, "https://cdn.test/a.png",
            toSeq(roles.Select(role => role.Role)), Math.Max(top, roles.Select(role => role.Position).DefaultIfEmpty(0).Max()),
            DiscordPermissions.None, DateTimeOffset.UnixEpoch, None)
        {
            RolePositions = toHashMap(roles)
        };
    }

    public static MemberSnapshot TheOwner => Member(Owner, int.MaxValue);
    public static MemberSnapshot TheBot => Member(BotId, 50, bot: true);
    public static MemberSnapshot TheModerator => Member(Moderator, 20);

    public static ActingMembers Acting(MemberSnapshot? invoker = null) =>
        new(invoker ?? TheModerator, TheBot, Owner);

    public static string Field(DiscordEmbed embed, string name) => embed.Fields!.Single(field => field.Name == name).Value!;

    public static Seq<string> FieldNames(DiscordEmbed embed) => toSeq(embed.Fields!.Select(field => field.Name!));

    public static object? Value(object parameters, string name) =>
        parameters.GetType().GetProperty(name)!.GetValue(parameters);
}
