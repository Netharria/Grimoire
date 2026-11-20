// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.UnitTests.Domain;

/// <summary>DD-4: a sin to record, with no id until the database assigns one (spec 3.2, section 3.1).</summary>
public sealed class NewSinTests
{
    private static readonly UserId User = new(100UL);
    private static readonly GuildId Guild = new(1UL);
    private static readonly ModerationActor Moderator = new ModerationActor.Moderator(new ModeratorId(999UL));
    private static readonly ModerationActor System = new ModerationActor.System();

    /// <summary>12:00:00.1234567: the last digit is a tenth of a microsecond, which Postgres doesn't store.</summary>
    private static readonly DateTimeOffset At = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero).AddTicks(1_234_567);

    private static readonly ModerationReason Reason = ModerationReason.Create("be nice").ShouldSucceed();

    [Fact]
    public void Warn_RecordsWhatHappened_WithItsReason()
    {
        var sin = NewSin.Warn(Moderator, User, Guild, At, Reason);

        (sin.Type, sin.Actor, sin.User, sin.Guild, sin.Reason)
            .ShouldBe((SinType.Warn, Moderator, User, Guild, Some(Reason)));
    }

    [Fact]
    public void At_IsTruncatedToMicroseconds()
        => NewSin.Warn(Moderator, User, Guild, At, Reason).At
            .ShouldBe(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero).AddTicks(1_234_560));

    [Fact]
    public void At_ThatIsAlreadyWholeMicroseconds_IsKept()
    {
        var whole = At.AddTicks(-7);

        NewSin.Warn(Moderator, User, Guild, whole, Reason).At.ShouldBe(whole);
    }

    [Fact]
    public void At_KeepsItsOffset()
        => NewSin.Warn(Moderator, User, Guild, At.ToOffset(TimeSpan.FromHours(2)), Reason).At.Offset
            .ShouldBe(TimeSpan.FromHours(2));

    public static TheoryData<string, SinType> Factories => new()
    {
        { "Mute", SinType.Mute }, { "Ban", SinType.Ban }, { "Kick", SinType.Kick }
    };

    [Theory]
    [MemberData(nameof(Factories))]
    public void TheOtherFactories_SetTheirType_WithOrWithoutAReason(string factory, SinType type)
    {
        var withReason = Make(factory, Reason);
        var without = Make(factory, None);

        (withReason.Type, withReason.Reason).ShouldBe((type, Some(Reason)));
        (without.Type, without.Reason).ShouldBe((type, Option<ModerationReason>.None));
        (without.Actor, without.User, without.Guild).ShouldBe((System, User, Guild));
    }

    private static NewSin Make(string factory, Option<ModerationReason> reason) => factory switch
    {
        "Mute" => NewSin.Mute(System, User, Guild, At, reason),
        "Ban" => NewSin.Ban(System, User, Guild, At, reason),
        "Kick" => NewSin.Kick(System, User, Guild, At, reason),
        _ => throw new ArgumentOutOfRangeException(nameof(factory))
    };
}
