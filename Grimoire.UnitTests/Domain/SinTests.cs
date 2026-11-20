// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.UnitTests.Domain;

/// <summary>
///     The [Obsolete] <c>Sin.For…</c> bridge, kept until 3.3, 3.4 and 3.7 port its last callers (spec 3.2). New code
///     records a <see cref="NewSin" />: see <see cref="NewSinTests" />.
/// </summary>
#pragma warning disable CS0618 // the bridge is what's under test
public sealed class SinTests
{
    private static readonly UserId _userId = new(100UL);
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ModerationActor _moderator = new ModerationActor.Moderator(new ModeratorId(999UL));
    private static readonly ModerationActor _system = new ModerationActor.System();
    private static readonly DateTimeOffset _now = DateTimeOffset.UtcNow;

    [Fact]
    public void ForMute_BySystem_RecordsTheSystemAsTheActor()
        => Sin.ForMute(_system, _userId, _guildId, _now).Actor.ShouldBe(_system);

    [Fact]
    public void ForMute_ValidArgs_CreatesSinWithMuteType()
        => Sin.ForMute(_moderator, _userId, _guildId, _now)
            .SinType.ShouldBe(SinType.Mute);

    [Fact]
    public void ForBan_ValidArgs_CreatesSinWithBanType()
        => Sin.ForBan(_moderator, _userId, _guildId, _now)
            .SinType.ShouldBe(SinType.Ban);

    [Fact]
    public void ForKick_ValidArgs_CreatesSinWithKickType()
        => Sin.ForKick(_moderator, _userId, _guildId, _now)
            .SinType.ShouldBe(SinType.Kick);

    [Fact]
    public void ForKick_ValidArgs_SetsPropertiesCorrectly()
    {
        var sin = Sin.ForKick(_moderator, _userId, _guildId, _now);
        sin.UserId.ShouldBe(_userId);
        sin.GuildId.ShouldBe(_guildId);
        sin.Actor.ShouldBe(_moderator);
        sin.SinOn.ShouldBe(_now);
    }

    [Fact]
    public void ForKick_WithoutAReason_HasEmptyCollections()
    {
        var sin = Sin.ForKick(_moderator, _userId, _guildId, _now);
        sin.Pardon.ShouldBeNull();
        sin.PublishMessages.ShouldBeEmpty();
        sin.ReasonHistory.ShouldBeEmpty();
    }

    /// <summary>D-2: a sin given a reason starts its history with it, set by the same actor at the same time.</summary>
    [Fact]
    public void ForBan_WithAReason_StartsTheHistoryWithIt()
    {
        var reason = ModerationReason.Create("spam").ShouldSucceed();

        var history = Sin.ForBan(_moderator, _userId, _guildId, _now, reason).ReasonHistory.ShouldHaveSingleItem();

        (history.Reason, history.Actor, history.SetAt).ShouldBe((reason, (ModerationActor)_moderator, _now));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void CreateIfNotBlank_TreatsNothingOrWhitespaceAsNoReason(string? input)
        => ModerationReason.CreateIfNotBlank(input).ShouldSucceed().IsNone.ShouldBeTrue();

    [Fact]
    public void CreateIfNotBlank_KeepsARealReason_Trimmed()
        => ModerationReason.CreateIfNotBlank("  rude  ").ShouldSucceed().ShouldBe(ModerationReason.Create("rude").ShouldSucceed());
}
