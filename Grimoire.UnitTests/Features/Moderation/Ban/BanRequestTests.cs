// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Ban;
using Grimoire.Features.Moderation.Kick;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Ban;

/// <summary>The pure input checks of /Ban, /Unban and /Kick.</summary>
public sealed class BanRequestTests
{
    private static Validation<Error, BanRequest> Ban(UserId target, string? reason = null) =>
        BanRequest.Validate(Slash("Ban"), new BanInput(Call(), User(target), reason));

    [Fact]
    public void AValidBan_KeepsEverything_AtTheInvocationsTime()
    {
        var request = Ban(Target, "spam").ShouldSucceed();

        (
            request.Call.Guild,
            request.Call.GuildName,
            request.Call.Acting.Moderator,
            request.Target.Id,
            request.Call.At
        ).ShouldBe((Guild, GuildName, new ModeratorId(Moderator.Value), Target, At));
        request.Reason.ShouldBeSome().Value.ShouldBe("spam");
    }

    [Fact]
    public void BanningYourself_IsRefused() =>
        Ban(Moderator)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("You can't ban yourself.");

    /// <summary>A blank reason means no reason.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankReason_IsNone(string? reason) =>
        Ban(Target, reason).ShouldSucceed().Reason.IsNone.ShouldBeTrue();

    /// <summary>The trimmed reason is what everything gets.</summary>
    [Fact]
    public void TheReason_IsTrimmed() =>
        Ban(Target, "  spam  ").ShouldSucceed().Reason.ShouldBeSome().Value.ShouldBe("spam");

    /// <summary>Only text can send one over 1000; slash is capped by Discord.</summary>
    [Fact]
    public void AReasonOver1000_IsRefused() =>
        Ban(Target, new string('a', 1001)).ShouldFail().ShouldBeOfType<Invalid>();

    [Fact]
    public void AReasonOf1000_IsKept() => Ban(Target, new string('a', 1000)).ShouldSucceed();

    [Fact]
    public void YourselfWithATooLongReason_GetsBothMessages() =>
        Ban(Moderator, new string('a', 1001)).ShouldFail().AsIterable().Count().ShouldBe(2);

    [Fact]
    public void OutsideAGuild_IsRefused() =>
        BanRequest
            .Validate(Slash("Ban") with { Guild = None }, new BanInput(Call(), User(Target), null))
            .ShouldFail()
            .Message.ShouldBe("This command can only be used in a server.");

    [Fact]
    public void AnUnban_NeedsOnlyTheGuild()
    {
        var request = UnbanRequest
            .Validate(Slash("Unban"), new UnbanInput(Call(), User(Target)))
            .ShouldSucceed();

        (
            request.Call.Guild,
            request.Call.Acting.Moderator,
            request.Target.Id,
            request.Call.At
        ).ShouldBe((Guild, new ModeratorId(Moderator.Value), Target, At));
    }

    [Fact]
    public void AnUnban_OutsideAGuild_IsRefused() =>
        UnbanRequest
            .Validate(Slash("Unban") with { Guild = None }, new UnbanInput(Call(), User(Target)))
            .ShouldFail();

    [Fact]
    public void AValidKick_KeepsEverything()
    {
        var request = KickRequest
            .Validate(Slash("Kick"), new KickInput(Call(), Member(Target, 10), " rude "))
            .ShouldSucceed();

        (
            request.Call.Guild,
            request.Call.Acting.Moderator,
            request.Target.User.Id,
            request.Call.At
        ).ShouldBe((Guild, new ModeratorId(Moderator.Value), Target, At));
        request.Reason.ShouldBeSome().Value.ShouldBe("rude");
    }

    [Fact]
    public void KickingYourself_IsRefused() =>
        KickRequest
            .Validate(Slash("Kick"), new KickInput(Call(), TheModerator, null))
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("You can't kick yourself.");

    [Fact]
    public void AKick_WithABlankReason_HasNone() =>
        KickRequest
            .Validate(Slash("Kick"), new KickInput(Call(), Member(Target, 10), "  "))
            .ShouldSucceed()
            .Reason.IsNone.ShouldBeTrue();
}
