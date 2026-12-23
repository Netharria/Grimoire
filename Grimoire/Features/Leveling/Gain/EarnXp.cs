// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Messages;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Leveling.Gain;

/// <summary>
///     The <c>xp</c> step of the message pipeline: a member's message earns XP once per cooldown, unless the channel,
///     the member or one of their roles is left out. A gain that reaches a new level is posted to the level-up log,
///     and every gain gives the rewards the member is due.
/// </summary>
public static class EarnXp<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IGuildIssueIO>,
        Has<Eff<RT>, IXpCooldownIO>
{
    public static Eff<RT, Unit> Run(MessageContext message, MemberSnapshot member) =>
        from exclusions in Settings<RT>.Read<XpExclusions>(message.Guild)
        from outcome in Unexcluded(exclusions, message, member)
        from _ in LevelingTelemetry<RT>.Gained(outcome)
        select unit;

    private static Eff<RT, XpOutcome> Unexcluded(
        XpExclusions exclusions,
        MessageContext message,
        MemberSnapshot member
    ) =>
        EarnXp.Excludes(exclusions, message, member)
            ? Eff<RT, XpOutcome>.Pure(XpOutcome.Excluded)
            : Gain(message, member);

    private static Eff<RT, XpOutcome> Gain(MessageContext message, MemberSnapshot member) =>
        from leveling in Settings<RT>.Read<LevelingConfig>(message.Guild)
        from outcome in Gain(message, member, leveling.Resolve())
        select outcome;

    private static Eff<RT, XpOutcome> Gain(
        MessageContext message,
        MemberSnapshot member,
        LevelingSettingEntry leveling
    ) =>
        from gain in GainOf(leveling)
        from now in Clock<RT>.UtcNow
        from claimed in XpCooldowns<RT>.Claim(
            new XpMember(message.Guild, member.User.Id),
            now,
            now + leveling.XpTimeoutPeriod.Value
        )
        from outcome in Claimed(
            claimed,
            message,
            member,
            leveling,
            new XpEntry.Earned(message.Guild, member.User.Id, now, gain)
        )
        select outcome;

    /// <summary>The XP a message earns; a stored amount under 1 fails the step.</summary>
    private static Eff<RT, PositiveXpAmount> GainOf(LevelingSettingEntry leveling) =>
        leveling.Gain.Match(Eff<RT, PositiveXpAmount>.Pure, Eff<RT, PositiveXpAmount>.Fail);

    private static Eff<RT, XpOutcome> Claimed(
        bool claimed,
        MessageContext message,
        MemberSnapshot member,
        LevelingSettingEntry leveling,
        XpEntry.Earned entry
    ) =>
        claimed
            ? Earn(message, member, leveling, entry)
            : Eff<RT, XpOutcome>.Pure(XpOutcome.Cooling);

    private static Eff<RT, XpOutcome> Earn(
        MessageContext message,
        MemberSnapshot member,
        LevelingSettingEntry leveling,
        XpEntry.Earned entry
    ) =>
        from earning in Db<RT>.WriteReturning<XpSql.Earning>(
            XpSql.Earn(entry, entry.At - leveling.XpTimeoutPeriod.Value)
        )
        from outcome in Recorded(earning, message, member, leveling.Curve, entry)
        select outcome;

    /// <summary>Nothing more when the stored cooldown kept the entry out.</summary>
    private static Eff<RT, XpOutcome> Recorded(
        XpSql.Earning earning,
        MessageContext message,
        MemberSnapshot member,
        LevelCurve curve,
        XpEntry.Earned entry
    ) =>
        earning.Earned
            ? Earned(message, member, curve, entry, XpTotal.FromSum(earning.Before))
            : Eff<RT, XpOutcome>.Pure(XpOutcome.Cooling);

    /// <summary>The level-up post when a level was reached, then the rewards due at the new total.</summary>
    private static Eff<RT, XpOutcome> Earned(
        MessageContext message,
        MemberSnapshot member,
        LevelCurve curve,
        XpEntry.Earned entry,
        XpTotal before
    ) =>
        from _ in Announced(member, curve.Reached(before, before + entry.Amount), entry.At)
        from __ in GrantRewards<RT>.Run(
            member,
            message.GuildName,
            curve.LevelAt(before + entry.Amount),
            entry.At
        )
        select EarnXp.Outcome(curve, before, before + entry.Amount);

    private static Eff<RT, Unit> Announced(
        MemberSnapshot member,
        Option<Level> reached,
        DateTimeOffset at
    ) => Effect.ForSome(reached, level => AnnounceLevel<RT>.Run(member, level, at));
}

/// <summary>The step's decisions. Pure.</summary>
public static class EarnXp
{
    /// <summary>
    ///     Whether the message's channel or any channel above it (a thread's channel, a category), its author or one of
    ///     their roles is left out.
    /// </summary>
    [Pure]
    public static bool Excludes(
        XpExclusions exclusions,
        MessageContext message,
        MemberSnapshot member
    ) => exclusions.ExcludesMessage(member.User.Id, member.Roles, message.Channel, message.Parents);

    [Pure]
    public static XpOutcome Outcome(LevelCurve curve, XpTotal before, XpTotal after) =>
        curve.Reached(before, after).IsSome ? XpOutcome.LevelUp : XpOutcome.Earned;
}
