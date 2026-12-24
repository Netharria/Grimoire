// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Mute;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Mute;

#pragma warning disable IDE0065
using Mute = Grimoire.Domain.Mute;
#pragma warning restore IDE0065

/// <summary>A duration of 1 to 36,500 of one unit.</summary>
public sealed class ModerationDurationTests
{
    [Theory]
    [InlineData(DurationType.Minutes, 5, 5)]
    [InlineData(DurationType.Hours, 2, 120)]
    [InlineData(DurationType.Days, 1, 1440)]
    public void EachUnit_GivesItsLength(DurationType unit, int amount, int minutes) =>
        ModerationDuration
            .From(unit, amount)
            .ShouldSucceed()
            .Value.ShouldBe(TimeSpan.FromMinutes(minutes));

    [Theory]
    [InlineData(1)]
    [InlineData(ModerationDuration.MaxAmount)]
    public void TheBounds_AreAllowed(int amount) =>
        ModerationDuration.From(DurationType.Days, amount).ShouldSucceed();

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(ModerationDuration.MaxAmount + 1)]
    public void OutsideTheBounds_IsRefused(int amount) =>
        ModerationDuration
            .From(DurationType.Minutes, amount)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("A mute or lock lasts from 1 to 36500 minutes, hours or days.");

    [Fact]
    public void AnUnknownUnit_IsRefused() =>
        ModerationDuration
            .From((DurationType)9, 1)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("Choose minutes, hours or days.");

    /// <summary>Singular for one.</summary>
    [Theory]
    [InlineData(DurationType.Minutes, 1, "1 Minute")]
    [InlineData(DurationType.Minutes, 5, "5 Minutes")]
    [InlineData(DurationType.Hours, 1, "1 Hour")]
    [InlineData(DurationType.Hours, 3, "3 Hours")]
    [InlineData(DurationType.Days, 1, "1 Day")]
    [InlineData(DurationType.Days, 7, "7 Days")]
    public void TheText_NamesTheUnit(DurationType unit, int amount, string text) =>
        ModerationDuration.From(unit, amount).ShouldSucceed().ToString().ShouldBe(text);

    /// <summary>The lengths a moderator types.</summary>
    [Theory]
    [InlineData("5m", DurationType.Minutes, 5)]
    [InlineData("5M", DurationType.Minutes, 5)]
    [InlineData("5 m", DurationType.Minutes, 5)]
    [InlineData("5min", DurationType.Minutes, 5)]
    [InlineData("5 mins", DurationType.Minutes, 5)]
    [InlineData("1 minute", DurationType.Minutes, 1)]
    [InlineData("5 Minutes", DurationType.Minutes, 5)]
    [InlineData("2h", DurationType.Hours, 2)]
    [InlineData("2hr", DurationType.Hours, 2)]
    [InlineData("2 hrs", DurationType.Hours, 2)]
    [InlineData("1 hour", DurationType.Hours, 1)]
    [InlineData("3 hours", DurationType.Hours, 3)]
    [InlineData("7d", DurationType.Days, 7)]
    [InlineData(" 1 day ", DurationType.Days, 1)]
    [InlineData("30 days", DurationType.Days, 30)]
    [InlineData("36500d", DurationType.Days, 36_500)]
    public void ALength_IsParsed(string text, DurationType unit, int amount)
    {
        var duration = ModerationDuration.Parse(text).ShouldSucceed();
        (duration.Unit, duration.Amount).ShouldBe((unit, amount));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("5")]
    [InlineData("m")]
    [InlineData("5 weeks")]
    [InlineData("5s")]
    [InlineData("-5m")]
    [InlineData("5.5h")]
    [InlineData("5m spam")]
    [InlineData("1234567m")]
    public void AnythingElse_AsksForANumberAndAUnit(string? text) =>
        ModerationDuration
            .Parse(text)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe(ModerationDuration.FormatMessage);

    [Theory]
    [InlineData("0m")]
    [InlineData("36501d")]
    public void ALengthOutOfBounds_SaysTheBounds(string text) =>
        ModerationDuration
            .Parse(text)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("A mute or lock lasts from 1 to 36500 minutes, hours or days.");

    [Fact]
    public void TheParts_AreKept()
    {
        var duration = ModerationDuration.From(DurationType.Hours, 4).ShouldSucceed();
        (duration.Unit, duration.Amount).ShouldBe((DurationType.Hours, 4));
    }
}

/// <summary>The end time is the set time plus the duration, so it can't come first.</summary>
public sealed class NewMuteTests
{
    private static readonly ModerationDuration _tenMinutes = ModerationDuration
        .From(DurationType.Minutes, 10)
        .ShouldSucceed();

    private static MuteOrder Order(UserId? user = null, DateTimeOffset? at = null) =>
        new(
            Guild,
            user ?? Target,
            new ModerationActor.Moderator(new ModeratorId(Moderator.Value)),
            at ?? At,
            _tenMinutes,
            MuteRole
        );

    [Fact]
    public void TheEndTime_IsTheSetTimePlusTheDuration() =>
        Order().EndTime.ShouldBe(At.AddMinutes(10));

    /// <summary>The set time is held as Postgres stores it.</summary>
    [Fact]
    public void TheSetTime_IsTruncatedToTheMicrosecond()
    {
        var order = Order(at: At.AddTicks(7));
        order.SetAt.ShouldBe(At);
        order.EndTime.ShouldBe(At.AddMinutes(10));
    }

    [Fact]
    public void ANewMute_HoldsItsOrderAndSin()
    {
        var mute = NewMute.Create(Order(), SinNumber).ShouldSucceed();
        (mute.Sin, mute.Order.User, mute.Order.MuteRole).ShouldBe((SinNumber, Target, MuteRole));
    }

    [Fact]
    public void ASelfMute_IsRefused() =>
        NewMute
            .Create(Order(Moderator), SinNumber)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("A moderator cannot mute themselves.");

    /// <summary>The spam filter's mute is set by the system, which has no one to be the same as.</summary>
    [Fact]
    public void ASystemOrder_IsAccepted() =>
        NewMute
            .Create(
                new MuteOrder(
                    Guild,
                    Target,
                    new ModerationActor.System(),
                    At,
                    _tenMinutes,
                    MuteRole
                ),
                SinNumber
            )
            .ShouldSucceed()
            .Order.SetBy.ShouldBe(new ModerationActor.System());
}

/// <summary>The retry times.</summary>
public sealed class OutboxScheduleTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 4)]
    [InlineData(3, 10)]
    public void ALift_IsRetriedAt1_5And15Minutes(int failures, int minutes) =>
        OutboxSchedule.NextLift(failures, At).ShouldBeSome().ShouldBe(At.AddMinutes(minutes));

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(5)]
    public void ALift_GivesUpAfterTheThirdRetry(int failures) =>
        OutboxSchedule.NextLift(failures, At).IsNone.ShouldBeTrue();

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 4)]
    [InlineData(3, 10)]
    [InlineData(4, 60)]
    [InlineData(40, 60)]
    public void AnApply_IsRetried_ThenHourly(int failures, int minutes) =>
        OutboxSchedule.NextApply(failures, At, At.AddDays(1)).ShouldBe(At.AddMinutes(minutes));

    [Fact]
    public void AnApply_IsNeverRetriedPastTheEnd() =>
        OutboxSchedule.NextApply(4, At, At.AddMinutes(20)).ShouldBe(At.AddMinutes(20));

    [Fact]
    public void AParkedMute_IsLookedAtInAnHour() =>
        OutboxSchedule.Parked(At, At.AddDays(1)).ShouldBe(At.AddHours(1));

    [Fact]
    public void AParkedMute_IsLookedAtAtItsEnd_WhenThatsSooner() =>
        OutboxSchedule.Parked(At, At.AddMinutes(5)).ShouldBe(At.AddMinutes(5));

    [Fact]
    public void TheLease_IsThirtySeconds() =>
        OutboxSchedule.Lease.ShouldBe(TimeSpan.FromSeconds(30));
}

/// <summary>What the processor does with a due mute.</summary>
public sealed class MuteWorkTests
{
    private static Mute Mute(ItemState state, DateTimeOffset end) =>
        new(
            Guild,
            Target,
            SinNumber,
            MuteRole,
            new ModerationActor.Moderator(new ModeratorId(Moderator.Value)),
            At,
            end,
            state
        );

    [Fact]
    public void APendingMuteBeforeItsEnd_IsApplied() =>
        MuteWork
            .Decide(Mute(new ItemState.Pending(), At.AddMinutes(1)), At)
            .ShouldBeOfType<MuteWork.Apply>();

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void APendingMuteAtOrPastItsEnd_IsLifted(int minutes) =>
        MuteWork
            .Decide(Mute(new ItemState.Pending(), At.AddMinutes(minutes)), At)
            .ShouldBeOfType<MuteWork.Lift>();

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void AnActiveMuteAtOrPastItsEnd_IsLifted(int minutes) =>
        MuteWork
            .Decide(Mute(new ItemState.Active(At), At.AddMinutes(minutes)), At)
            .ShouldBeOfType<MuteWork.Lift>();

    [Fact]
    public void AnActiveMuteBeforeItsEnd_IsNothing() =>
        MuteWork
            .Decide(Mute(new ItemState.Active(At), At.AddMinutes(1)), At)
            .ShouldBeOfType<MuteWork.Nothing>();

    [Fact]
    public void AnEndedMute_IsNothing() =>
        MuteWork
            .Decide(Mute(new ItemState.Expired(At), At.AddMinutes(-1)), At)
            .ShouldBeOfType<MuteWork.Nothing>();
}

/// <summary>Which role a mute gives or takes, and the reply's wording.</summary>
public sealed class MuteRolesTests
{
    private static readonly RoleId _configured = new(500);

    public static TheoryData<Error, string, Option<ItemFailure>> Errors =>
        new()
        {
            { new Unavailable("down"), "Discord didn't answer", None },
            {
                new Forbidden("no"),
                "I'm not allowed to change the mute role",
                Some(ItemFailure.Refused)
            },
            {
                new NotFound("gone"),
                "the member or the mute role couldn't be found",
                Some(ItemFailure.TargetGone)
            },
            {
                Error.New(new InvalidOperationException("bug")),
                "something went wrong",
                Some(ItemFailure.Defect)
            },
        };

    [Fact]
    public void TheRecordedRole_ComesFirst() =>
        MuteRoles.Candidates(Some(MuteRole), Some(_configured)).ShouldBe([MuteRole, _configured]);

    [Fact]
    public void TheSameRole_IsTriedOnce() =>
        MuteRoles.Candidates(Some(MuteRole), Some(MuteRole)).ShouldBe([MuteRole]);

    [Fact]
    public void WithNoRecordedRole_TheConfiguredOneIsUsed() =>
        MuteRoles.Candidates(None, Some(_configured)).ShouldBe([_configured]);

    [Fact]
    public void WithNeither_ThereAreNone() => MuteRoles.Candidates(None, None).ShouldBeEmpty();

    [Fact]
    public void Holds_LooksAtTheMembersRoles()
    {
        var member = Member(Target, 10, more: (MuteRole, 40));
        MuteRoles.Holds(member, MuteRole).ShouldBeTrue();
        MuteRoles.Holds(member, _configured).ShouldBeFalse();
    }

    [Fact]
    public void AnAppliedMute_HasNoStatus() =>
        MuteRoles.Status(new MuteApplication.Applied(At)).IsNone.ShouldBeTrue();

    [Fact]
    public void AnAbsentMember_IsToldItWaits() =>
        MuteRoles
            .Status(new MuteApplication.AwaitingRejoin())
            .ShouldBeSome()
            .ShouldBe("Applies if they rejoin before it ends.");

    [Theory]
    [MemberData(nameof(Errors))]
    public void AQueuedMute_SaysWhy(Error error, string why, Option<ItemFailure> stored)
    {
        MuteRoles
            .Status(MuteApplication.Queued.Of(error))
            .ShouldBeSome()
            .ShouldBe($"Queued: {why}. I'll keep trying until the mute ends.");
        ItemFailures.Of(error).ShouldBe(stored);
    }

    /// <summary>Only the stranded items' worker writes <c>BotRemoved</c>: no outbox try returns it.</summary>
    [Fact]
    public void NoError_IsBotRemoved() =>
        Errors
            .Select(row => ItemFailures.Of(row.Data.Item1))
            .ShouldNotContain(Some(ItemFailure.BotRemoved));
}
