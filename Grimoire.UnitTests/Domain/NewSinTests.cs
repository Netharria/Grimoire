// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.UnitTests.Domain;

/// <summary>A sin to record, with no id until the database assigns one.</summary>
public sealed class NewSinTests
{
    private static readonly UserId _user = new(100UL);
    private static readonly GuildId _guild = new(1UL);
    private static readonly ModerationActor _moderator = new ModerationActor.Moderator(
        new ModeratorId(999UL)
    );
    private static readonly ModerationActor _system = new ModerationActor.System();

    /// <summary>12:00:00.1234567: the last digit is a tenth of a microsecond, which Postgres doesn't store.</summary>
    private static readonly DateTimeOffset _at = new DateTimeOffset(
        2026,
        11,
        20,
        12,
        0,
        0,
        TimeSpan.Zero
    ).AddTicks(1_234_567);

    private static readonly ModerationReason _reason = ModerationReason
        .Create("be nice")
        .ShouldSucceed();

    public static TheoryData<string, SinType> Factories =>
        new()
        {
            { "Mute", SinType.Mute },
            { "Ban", SinType.Ban },
            { "Kick", SinType.Kick },
        };

    [Fact]
    public void Warn_RecordsWhatHappened_WithItsReason()
    {
        var sin = NewSin.Warn(_moderator, _user, _guild, _at, _reason);

        (sin.Type, sin.Actor, sin.User, sin.Guild, sin.Reason).ShouldBe(
            (SinType.Warn, _moderator, User: _user, Guild: _guild, Some(_reason))
        );
    }

    [Fact]
    public void At_IsTruncatedToMicroseconds() =>
        NewSin
            .Warn(_moderator, _user, _guild, _at, _reason)
            .At.ShouldBe(
                new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero).AddTicks(1_234_560)
            );

    [Fact]
    public void At_ThatIsAlreadyWholeMicroseconds_IsKept()
    {
        var whole = _at.AddTicks(-7);

        NewSin.Warn(_moderator, _user, _guild, whole, _reason).At.ShouldBe(whole);
    }

    [Fact]
    public void At_IsTheSameInstant_InUtc()
    {
        var at = NewSin
            .Warn(_moderator, _user, _guild, _at.ToOffset(TimeSpan.FromHours(2)), _reason)
            .At;

        (at.Offset, at).ShouldBe((TimeSpan.Zero, StoredTime.Of(_at)));
    }

    [Theory]
    [MemberData(nameof(Factories))]
    public void TheOtherFactories_SetTheirType_WithOrWithoutAReason(string factory, SinType type)
    {
        var withReason = Make(factory, _reason);
        var without = Make(factory, None);

        (withReason.Type, withReason.Reason).ShouldBe((type, Some(_reason)));
        (without.Type, without.Reason).ShouldBe((type, Option<ModerationReason>.None));
        (without.Actor, without.User, without.Guild).ShouldBe(
            (_system, User: _user, Guild: _guild)
        );
    }

    private static NewSin Make(string factory, Option<ModerationReason> reason) =>
        factory switch
        {
            "Mute" => NewSin.Mute(_system, _user, _guild, _at, reason),
            "Ban" => NewSin.Ban(_system, _user, _guild, _at, reason),
            "Kick" => NewSin.Kick(_system, _user, _guild, _at, reason),
            _ => throw new ArgumentOutOfRangeException(nameof(factory)),
        };
}
