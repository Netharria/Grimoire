// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Warn;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Warn.WarnFixture;

namespace Grimoire.UnitTests.Features.Moderation.Warn;

/// <summary>The pure validation step of /Warn.</summary>
public sealed class WarnRequestTests
{
    private static Seq<string> Messages(Error error) =>
        toSeq(error.AsIterable().Select(single => single.Message));

    [Fact]
    public void AValidWarn_CarriesWhatTheCoreNeeds()
    {
        var target = User(Target);

        var request = WarnRequest.Validate(Slash, Input(target)).ShouldSucceed();

        (
            request.Call.Guild,
            request.Call.GuildName,
            request.Call.Acting.Moderator,
            request.Target,
            request.Reason.Value,
            request.Call.At
        ).ShouldBe((Guild, GuildName, new ModeratorId(Moderator.Value), target, "be nice", At));
    }

    [Fact]
    public void WarningYourself_IsRefused() =>
        Messages(WarnRequest.Validate(Slash, Input(User(Moderator))).ShouldFail())
            .ShouldBe(["You can't warn yourself."]);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void ABlankReason_IsRefused(string reason)
    {
        var error = WarnRequest.Validate(Slash, Input(User(Target), reason)).ShouldFail();

        error.ShouldBeOfType<Invalid>();
        Messages(error).ShouldBe(["The reason can't be empty."]);
    }

    [Fact]
    public void AReasonOverOneThousandCharacters_IsRefused_WithTheReasonsOwnMessage() =>
        Messages(
                WarnRequest.Validate(Slash, Input(User(Target), new string('x', 1001))).ShouldFail()
            )
            .ShouldBe(["Reason must be 1–1000 non-whitespace characters."]);

    [Fact]
    public void AReasonOfExactlyOneThousandCharacters_IsAllowed_EvenWithSpacesAroundIt() =>
        Request(User(Target), $"  {new string('x', 1000)}  ").Reason.Value.Length.ShouldBe(1000);

    [Fact]
    public void TheReason_IsTrimmed() =>
        Request(User(Target), "  be nice  ").Reason.Value.ShouldBe("be nice");

    [Fact]
    public void WarningYourself_WithABlankReason_ReportsBoth_InOrder() =>
        Messages(WarnRequest.Validate(Slash, Input(User(Moderator), " ")).ShouldFail())
            .ShouldBe(["You can't warn yourself.", "The reason can't be empty."]);

    [Fact]
    public void OutsideAGuild_IsRefused() =>
        Messages(
                WarnRequest.Validate(Slash with { Guild = None }, Input(User(Target))).ShouldFail()
            )
            .ShouldBe(["This command can only be used in a server."]);

    [Fact]
    public void TheTime_IsWhenDiscordCreatedTheCommand() =>
        WarnRequest
            .Validate(Slash with { CreatedAt = At.AddSeconds(-3) }, Input(User(Target)))
            .ShouldSucceed()
            .Call.At.ShouldBe(At.AddSeconds(-3));

    /// <summary>No hierarchy or bot checks. Anyone but yourself can be warned, bots included.</summary>
    [Theory]
    [InlineData(1UL, false)]
    [InlineData(31UL, false)]
    [InlineData(99UL, true)]
    public void AnyoneButYourself_CanBeWarned(ulong target, bool bot) =>
        WarnRequest.Validate(Slash, Input(User(new UserId(target), bot))).IsSuccess.ShouldBeTrue();
}
