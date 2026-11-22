// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Values;
using LanguageExt;

namespace Grimoire.UnitTests.SettingsLayer.Domain;

public sealed class DomainInvariantTests
{
    private static readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
    private static readonly DateTimeOffset _past = _now.AddHours(-1);
    private static readonly ModeratorId _modId = new(999UL);
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ChannelId _channelId = new(200UL);

    // ── RewardEntry ───────────────────────────────────────────────────────────

    private static readonly RoleId _roleId = new(300UL);

    // NewChannelLock and NewThreadLock lost their "end before start" rule with Q31 (spec 3.5): LockOrder computes the
    // end from a ModerationDuration, so it can't come first. NewMute's cases moved to NewMuteTests (spec 3.4).

    // ── ModerationReason ──────────────────────────────────────────────────────

    [Fact]
    public void ModerationReason_WhitespaceInput_IsInvalidWithErrorCode()
    {
        var result = ModerationReason.Create("   ");
        result.ShouldFail().ShouldBeOfType<Invalid>().Message.ShouldBe("Reason must be 1\u20131000 non-whitespace characters.");
    }

    [Fact]
    public void ARewardBelowLevelOne_IsInvalidWithMessage()
    {
        RewardEntry.Create(_roleId, 0, null).ShouldFail().ShouldBeOfType<Invalid>().Message
            .ShouldBe("Reward Level must be at least 1.");
        RewardEntry.Create(_roleId, -1, null).ShouldFail().ShouldBeOfType<Invalid>();
    }

    /// <summary>Q41b (spec 2.5, OQ-3): the lowest reward level is 1, since every member is at least level 1.</summary>
    [Fact]
    public void ARewardAtLevelOne_IsValid()
        => RewardEntry.Create(_roleId, 1, null).ShouldSucceed().ShouldBe(new RewardEntry(_roleId, 1, null));

    [Fact]
    public void ARewardWithAMessage_IsValid()
    {
        var msg = RewardMessage.Create("Congratulations!").ShouldSucceed();
        RewardEntry.Create(_roleId, 10, msg).ShouldSucceed().RewardMessage.ShouldBe(msg);
    }

    // ── What the factories hold ───────────────────────────────────────────────

    [Fact]
    public void ALockOrder_HoldsWhatItWasGiven_AndEndsADurationAfterItsSetTime()
    {
        var reason = ModerationReason.FromDatabase("raid");
        var duration = ModerationDuration.From(DurationType.Hours, 2).ShouldSucceed();
        var setAt = _past.AddTicks(7);

        var order = new LockOrder(_guildId, _channelId, _modId, setAt, duration, reason);

        (order.Guild, order.Channel, order.SetBy, order.Reason).ShouldBe((_guildId, _channelId, _modId,
            Some(reason)));
        order.SetAt.ShouldBe(ItemState.Stored(setAt));
        order.EndTime.ShouldBe(ItemState.Stored(setAt) + TimeSpan.FromHours(2));

        var channelLock = new NewChannelLock(order, new PreviouslyAllowedPermissions(1),
            new PreviouslyDeniedPermissions(2));
        (channelLock.PreviouslyAllowed.Permissions, channelLock.PreviouslyDenied.Permissions).ShouldBe((1L, 2L));
        new NewThreadLock(order).Order.ShouldBe(order);
    }
}
