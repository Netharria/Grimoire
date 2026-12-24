// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Leveling;

namespace Grimoire.UnitTests.Features.Leveling;

/// <summary>The columns each kind of XP entry is stored with.</summary>
public sealed class XpSqlColumnsTests
{
    private static readonly GuildId _guild = new(1);
    private static readonly UserId _user = new(2);
    private static readonly DateTimeOffset _at = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly ModeratorId _moderator = new(9);

    [Fact]
    public void Earned_IsPositive_WithNoAwarder() =>
        XpSql
            .Columns(new XpEntry.Earned(_guild, _user, _at, PositiveXpAmount.FromDatabase(5)))
            .ShouldBe(("Earned", 5L, (ModeratorId?)null));

    [Fact]
    public void Awarded_NamesTheModerator() =>
        XpSql
            .Columns(
                new XpEntry.Awarded(
                    _guild,
                    _user,
                    _at,
                    PositiveXpAmount.FromDatabase(50),
                    _moderator
                )
            )
            .ShouldBe(("Awarded", 50L, (ModeratorId?)_moderator));

    [Fact]
    public void Reclaimed_ByAModerator_IsNegative_AndNamesThem() =>
        XpSql
            .Columns(
                new XpEntry.Reclaimed(
                    _guild,
                    _user,
                    _at,
                    NegativeXpAmount.FromDatabase(-20),
                    new ModerationActor.Moderator(_moderator)
                )
            )
            .ShouldBe(("Reclaimed", -20L, (ModeratorId?)_moderator));

    [Fact]
    public void Reclaimed_ByTheSystem_HasNoAwarder() =>
        XpSql
            .Columns(
                new XpEntry.Reclaimed(
                    _guild,
                    _user,
                    _at,
                    NegativeXpAmount.FromDatabase(-20),
                    new ModerationActor.System()
                )
            )
            .AwarderId.ShouldBeNull();

    [Fact]
    public void Migrated_AndCompacted_HaveTheirTypes()
    {
        XpSql
            .Columns(new XpEntry.Migrated(_guild, _user, _at, PositiveXpAmount.FromDatabase(7)))
            .ShouldBe(("Migrated", 7L, (ModeratorId?)null));
        XpSql
            .Columns(
                new XpEntry.EarnedCompacted(_guild, _user, _at, PositiveXpAmount.FromDatabase(70))
            )
            .ShouldBe(("EarnedCompacted", 70L, (ModeratorId?)null));
    }
}
