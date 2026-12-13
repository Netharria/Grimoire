// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain;
using LanguageExt;

namespace Grimoire.Functional.Boundary;

/// <summary>
///     Who is acting, in which guild, and when: where every command a moderator or admin runs starts.
///     Only <see cref="Of" /> makes one, so a request holding one is in a guild. It doesn't authorize: the command's
///     check attributes decide who may run it.
/// </summary>
public sealed record ModeratorCall
{
    public const string NotInAGuild = "This command can only be used in a server.";

    private ModeratorCall(GuildId guild, string guildName, ActingMembers acting, DateTimeOffset at)
    {
        this.Guild = guild;
        this.GuildName = guildName;
        this.Acting = acting;
        this.At = at;
    }

    public GuildId Guild { get; }

    /// <summary>The server's name, for a DM ("You have been muted in **name**").</summary>
    public string GuildName { get; }

    public ActingMembers Acting { get; }

    /// <summary>
    ///     The invocation's time, truncated to the microsecond: the row's, the reply's and the log's.
    /// </summary>
    public DateTimeOffset At { get; }

    /// <summary>
    ///     The call in the invocation's guild. Fails with <see cref="Invalid" /> (<see cref="NotInAGuild" />) outside
    ///     a guild, which <c>[RequireGuild]</c> makes unreachable.
    /// </summary>
    [Pure]
    public static Validation<Error, ModeratorCall> Of(Invocation invocation, ModeratorCallInput input) =>
        invocation.Guild.Match(
            Some: guild => Success<Error, ModeratorCall>(new ModeratorCall(guild, input.GuildName, input.Acting,
                ItemState.Stored(invocation.CreatedAt))),
            None: () => Fail<Error, ModeratorCall>(new Invalid(NotInAGuild)));
}

/// <summary>What every moderator command's shell copies, unchecked: who is acting and the server's name.</summary>
public sealed record ModeratorCallInput(ActingMembers Acting, string GuildName)
{
    public static ModeratorCallInput From(CommandContext ctx) =>
        new(ActingMembers.From(ctx), ctx.RequiredGuild.Name);
}

/// <summary>
///     Who is acting, as a command's shell copied it: the invoker and the bot as members, and the guild's owner. All
///     three are in DSharpPlus's cache: copying them costs no request.
/// </summary>
public sealed record ActingMembers(MemberSnapshot Invoker, MemberSnapshot Bot, UserId Owner)
{
    /// <summary>The invoker, as rows, sins and settings versions record them.</summary>
    public ModeratorId Moderator => new(this.Invoker.User.Id.Value);

    /// <summary>The invoker as a sin's actor.</summary>
    public ModerationActor.Moderator Actor => new(this.Moderator);

    /// <summary>The invoker's username, for an audit-log reason.</summary>
    public string ModeratorName => this.Invoker.User.Username.Value;

    public static ActingMembers From(CommandContext ctx) =>
        new(MemberSnapshot.From(ctx.RequiredMember),
            MemberSnapshot.From(ctx.RequiredGuild.CurrentMember),
            new UserId(ctx.RequiredGuild.OwnerId));
}

/// <summary>What Discord lets the bot do by its rank. Pure.</summary>
public static class BotRank
{
    /// <summary>Discord refuses a role at or above the bot's highest role.</summary>
    [Pure]
    public static bool CanGive(ActingMembers acting, RoleSnapshot role) => CanGive(acting.Bot, role);

    /// <summary>Discord refuses a role at or above the bot's highest role.</summary>
    [Pure]
    public static bool CanGive(MemberSnapshot bot, RoleSnapshot role) => role.Position < bot.TopRolePosition;
}
