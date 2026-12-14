// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain;
using LanguageExt;
using LanguageExt.Traits;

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

/// <summary>What every moderator command starts from, as the runner read it: who is acting and the server's name.</summary>
public sealed record ModeratorCallInput(ActingMembers Acting, string GuildName)
{
    /// <summary>The acting members and the server's name, from what was read.</summary>
    [Pure]
    public static ModeratorCallInput Of(GuildSnapshot guild, MemberSnapshot invoker, MemberSnapshot bot) =>
        new(new ActingMembers(invoker, bot, guild.Owner), guild.Name);
}

/// <summary>
///     Reads what a <see cref="ModeratorCall" /> is built from: the server and the bot through Discord's lookups, each
///     answered from DSharpPlus's cache when it holds the entry, and the invoker as the interaction or message carried
///     them, looked up only when it carried none.
/// </summary>
public static class ModeratorCallRead<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>What a refusal says when the invoker left the server before the command ran.</summary>
    public const string InvokerGone = "You're no longer in this server.";

    /// <summary>
    ///     The server, the invoker and the bot. <paramref name="carried" /> is the invoker as the interaction or the
    ///     message carried them, newer than any cache; without it the invoker is looked up. Fails with
    ///     <see cref="Invalid" /> (<see cref="ModeratorCall.NotInAGuild" />) outside a guild, which <c>[RequireGuild]</c>
    ///     makes unreachable, and with <see cref="NotFound" /> (<see cref="InvokerGone" />) when the looked-up invoker
    ///     isn't a member any more.
    /// </summary>
    public static Eff<RT, ModeratorCallInput> Of(Invocation invocation, Option<MemberSnapshot> carried) =>
        invocation.Guild.Match(
            Some: guild => Read(guild, invocation.User, carried),
            None: () => Eff<RT, ModeratorCallInput>.Fail(new Invalid(ModeratorCall.NotInAGuild)));

    private static Eff<RT, ModeratorCallInput> Read(GuildId guild, UserId user, Option<MemberSnapshot> carried) =>
        from server in Discord<RT>.GetGuild(guild)
        from invoker in Invoker(guild, user, carried)
        from bot in Discord<RT>.GetBotMember(guild)
        select ModeratorCallInput.Of(server, invoker, bot);

    private static Eff<RT, MemberSnapshot> Invoker(GuildId guild, UserId user, Option<MemberSnapshot> carried) =>
        carried.Match(
            Some: Eff<RT, MemberSnapshot>.Pure,
            None: () => Discord<RT>.FindMember(guild, user).Bind(found => Effect.Require<RT, MemberSnapshot>(found,
                new NotFound(InvokerGone))));
}

/// <summary>Who is acting, as the runner read it: the invoker and the bot as members, and the guild's owner.</summary>
public sealed record ActingMembers(MemberSnapshot Invoker, MemberSnapshot Bot, UserId Owner)
{
    /// <summary>The invoker, as rows, sins and settings versions record them.</summary>
    public ModeratorId Moderator => new(this.Invoker.User.Id.Value);

    /// <summary>The invoker as a sin's actor.</summary>
    public ModerationActor.Moderator Actor => new(this.Moderator);

    /// <summary>The invoker's username, for an audit-log reason.</summary>
    public string ModeratorName => this.Invoker.User.Username.Value;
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
