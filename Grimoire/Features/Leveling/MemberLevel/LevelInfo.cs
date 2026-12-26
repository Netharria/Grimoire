// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using System.Globalization;
using Grimoire.Features.Shared.UserInfo;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Leveling.MemberLevel;

/// <summary>
///     The Leveling part of <c>/UserInfo</c>: the level, whether they can gain XP, and the rewards earned. Nothing
///     when the rewards can't be read.
/// </summary>
public static class LevelInfo<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ILogIO>
{
    public static UserInfoPart<RT> Part { get; } =
        new(Module.Leveling, target =>
            from leveling in Settings<RT>.Read<LevelingConfig>(target.Guild)
            from xp in Db<RT>.QuerySingle<long>(XpSql.Total(target.Guild, target.User.Id))
            from rewards in Boundary<RT>.Attempt(Settings<RT>.Read<LevelRewards>(target.Guild))
            from exclusions in Boundary<RT>.Attempt(Settings<RT>.Read<XpExclusions>(target.Guild))
            select LevelInfo
                .Of(target, leveling, xp, rewards, exclusions)
                .Map(LevelInfo.Fields)
                .IfNone([])
        );
}

public static class LevelInfo
{
    /// <summary>The section, or None when the rewards couldn't be read.</summary>
    [Pure]
    public static Option<LevelSection> Of(
        UserInfoTarget target,
        LevelingConfig leveling,
        long xp,
        Fin<LevelRewards> rewards,
        Fin<XpExclusions> exclusions
    )
    {
        var level = leveling.Resolve().Curve.LevelAt(XpTotal.FromSum(xp));
        var roles = target.Member.Map(found => found.Roles).IfNone([]).ToHashSet();
        var canGainXp = exclusions.Match(
            found => Some(!found.ExcludesMember(target.User.Id, roles)),
            _ => Option<bool>.None
        );
        return rewards.Match(
            found =>
                Some(
                    new LevelSection(
                        level.Value,
                        canGainXp,
                        toSeq(
                            found
                                .Entries.Where(reward => reward.RewardLevel <= level)
                                .Select(reward => reward.RoleId)
                        )
                    )
                ),
            _ => Option<LevelSection>.None
        );
    }

    /// <summary>"Level", "Can Gain Xp" and "Earned Rewards".</summary>
    [Pure]
    public static Seq<InfoField> Fields(LevelSection section) =>
        [
            new("Level", section.Level.ToString(CultureInfo.InvariantCulture)),
            new("Can Gain Xp", section.CanGainXp.Match(can => can ? "Yes" : "No", () => "Unknown")),
            new(
                "Earned Rewards",
                InfoField.List(section.EarnedRewards.Map(role => $"<@&{role.Value}>"), "None")
            ),
        ];
}

/// <summary>
///     The member's level, the rewards earned at it, and whether they can gain XP: None when the exclusions couldn't
///     be read, and shown as "Unknown".
/// </summary>
public sealed record LevelSection(int Level, Option<bool> CanGainXp, Seq<RoleId> EarnedRewards);
