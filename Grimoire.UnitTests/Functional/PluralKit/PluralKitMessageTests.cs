// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.PluralKit;

namespace Grimoire.UnitTests.Functional.PluralKit;

/// <summary>What PluralKit's answer means for the deleted message.</summary>
public sealed class PluralKitMessageTests
{
    private static readonly MessageId _original = new(100);
    private static readonly MessageId _proxy = new(200);

    private static PluralKitMessage Answer(
        string? id = "200",
        string? original = "100",
        string? system = "abcde",
        string? member = "fghij"
    ) =>
        new(
            id,
            original,
            system is null ? null : new PluralKitMessage.Entity(system),
            member is null ? null : new PluralKitMessage.Entity(member)
        );

    private static void ShouldBeUnreadable(Error error)
    {
        error.ShouldBeOfType<Unavailable>();
        PluralKitErrors.ProblemOf(error).ShouldBeSome().ShouldBe(PluralKitProblem.Unreadable);
    }

    [Fact]
    public void TheOriginal_ReplacedByAProxy_IsLinked()
    {
        var link = Answer()
            .Classify(_original)
            .ShouldSucceed()
            .ShouldBeOfType<ProxyLookup.ReplacedByProxy>()
            .Link;

        link.ProxyMessageId.ShouldBe(_proxy);
        link.OriginalMessageId.ShouldBe(_original);
        link.SystemId.Value.ShouldBe("abcde");
        link.MemberId.Value.ShouldBe("fghij");
    }

    [Fact]
    public void TheProxyItself_IsTheProxy() =>
        Answer().Classify(_proxy).ShouldSucceed().ShouldBeOfType<ProxyLookup.IsTheProxy>();

    [Fact]
    public void TheProxyItself_IsTheProxy_EvenWhenItsMemberWasDeleted() =>
        Answer(system: null, member: null)
            .Classify(_proxy)
            .ShouldSucceed()
            .ShouldBeOfType<ProxyLookup.IsTheProxy>();

    [Theory]
    [InlineData(null, null)]
    [InlineData("abcde", null)]
    [InlineData(null, "fghij")]
    public void NoSystemOrMember_MeansTheMemberWasDeleted(string? system, string? member) =>
        Answer(system: system, member: member)
            .Classify(_original)
            .ShouldSucceed()
            .ShouldBeOfType<ProxyLookup.ReplacedByProxyOfDeletedMember>()
            .Proxy.ShouldBe(_proxy);

    [Fact]
    public void AnEntityWithNoId_MeansTheMemberWasDeleted() =>
        new PluralKitMessage(
            "200",
            "100",
            new PluralKitMessage.Entity(null),
            new PluralKitMessage.Entity("fghij")
        )
            .Classify(_original)
            .ShouldSucceed()
            .ShouldBeOfType<ProxyLookup.ReplacedByProxyOfDeletedMember>();

    [Theory]
    [InlineData(" ", "fghij")]
    [InlineData("abcde", "")]
    public void ABlankId_IsUnreadable(string system, string member) =>
        ShouldBeUnreadable(Answer(system: system, member: member).Classify(_original).ShouldFail());

    [Theory]
    [InlineData(null, "100")]
    [InlineData("200", null)]
    [InlineData("abc", "100")]
    [InlineData("200", "-1")]
    [InlineData("0", "100")]
    [InlineData("200", " 100")]
    public void IdsThatArentSnowflakes_AreUnreadable(string? id, string? original) =>
        ShouldBeUnreadable(Answer(id, original).Classify(_original).ShouldFail());

    [Fact]
    public void AnAnswerAboutAnotherMessage_IsUnreadable_SoNoWrongLinkIsSaved() =>
        ShouldBeUnreadable(Answer(original: "999").Classify(_original).ShouldFail());
}
