// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;
using Grimoire.Settings.Services;
using LanguageExt;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation;

/// <summary>
///     Who is acting, as a command's shell copied it (spec 3.3, section 3.2): the invoker and the bot as members, and the
///     guild's owner. All three are in DSharpPlus's cache, so copying them costs no request.
/// </summary>
public sealed record ActingMembers(MemberSnapshot Invoker, MemberSnapshot Bot, UserId Owner)
{
    public static ActingMembers From(CommandContext ctx) =>
        new(MemberSnapshot.From(ctx.RequiredMember),
            MemberSnapshot.From(ctx.RequiredGuild.CurrentMember),
            new UserId(ctx.RequiredGuild.OwnerId));
}

public static class ModerationRank
{
    /// <summary>
    ///     Whether the invoker may act on <paramref name="target" /> (MOD-2, spec 3.3 section 3.3). Discord refuses the
    ///     bot for the owner and anyone at or above its top role, so the bot refuses first, with its own message. The
    ///     invoker is refused for anyone ranked at or above them, unless they own the server. The mute role doesn't count
    ///     towards the target's rank, because it often sits high and shouldn't protect the muted. Acting on yourself is
    ///     refused earlier, in each command's validation (Q32), so it has no exemption here.
    /// </summary>
    /// <param name="action">The verb, lower case: "ban", "kick".</param>
    [Pure]
    public static Fin<Unit> Check(ActingMembers acting, MemberSnapshot target, Option<RoleId> muteRole, string action)
    {
        if (target.User.Id == acting.Owner || acting.Bot.TopRolePosition <= target.TopRolePosition)
            return new Forbidden($"I do not have permissions to {action} that user.");

        if (acting.Invoker.User.Id == acting.Owner)
            return unit;

        return acting.Invoker.TopRolePosition <= target.Rank(muteRole)
            ? new Forbidden($"You can't {action} someone ranked at or above you.")
            : unit;
    }

    /// <summary>The unported commands' form of <see cref="Check" />: the message, or null when allowed.</summary>
    [Obsolete("Bridge for /Mute until spec 3.4 ports it. Use ModerationRank.Check.")]
    public static async Task<string?> GetRefusalReasonAsync(SettingsModule settingsModule, CommandContext ctx,
        DiscordMember target, string action)
    {
        var muteRole = await settingsModule.GetEffectiveMuteRole(ctx.RequiredGuild.GetGuildId()).OrNullDuringMigration();
        return Check(ActingMembers.From(ctx), MemberSnapshot.From(target), Optional(muteRole), action)
            .Match(Succ: _ => null, Fail: error => (string?)error.Message);
    }
}
