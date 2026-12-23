// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;

namespace Grimoire.UnitTests.Features.Moderation;

public sealed class ModerationErrorsTests
{
    private const string Note = "They were already sent the ban message.";

    private static readonly DirectMessageOutcome _sent = new DirectMessageOutcome.Sent().As();

    [Fact]
    public void TheNote_NamesTheAction() => ModerationErrors.AlreadySent("ban").ShouldBe(Note);

    [Fact]
    public void AnInvalid_AfterASentDm_KeepsItsCase_AndGainsTheNote() =>
        ModerationErrors
            .AfterDirectMessage(new Invalid("No."), _sent, "ban")
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe($"No.\n{Note}");

    [Fact]
    public void ANotFound_AfterASentDm_KeepsItsCase_AndGainsTheNote() =>
        ModerationErrors
            .AfterDirectMessage(new NotFound("Gone."), _sent, "ban")
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe($"Gone.\n{Note}");

    [Fact]
    public void AForbidden_AfterASentDm_KeepsItsRefusal()
    {
        var refusal = new BotRefusal(new GuildId(1), None, "Ban Members", "ban that user");

        var noted = ModerationErrors
            .AfterDirectMessage(new Forbidden("I can't.", Some(refusal)), _sent, "ban")
            .ShouldBeOfType<Forbidden>();

        noted.Message.ShouldBe($"I can't.\n{Note}");
        noted.Refusal.ShouldBe(Some(refusal));
    }

    [Fact]
    public void AnOutage_IsUnchanged()
    {
        var outage = new Unavailable("Discord is down.");

        ModerationErrors.AfterDirectMessage(outage, _sent, "ban").ShouldBeSameAs(outage);
    }

    [Theory]
    [InlineData("not in server")]
    [InlineData("bot")]
    [InlineData("refused")]
    [InlineData("failed")]
    public void WithoutASentDm_TheErrorIsUnchanged(string outcome)
    {
        var error = new Forbidden("I can't.");
        var dm = outcome switch
        {
            "not in server" => new DirectMessageOutcome.NotInServer().As(),
            "bot" => new DirectMessageOutcome.Bot().As(),
            "refused" => new DirectMessageOutcome.Refused().As(),
            _ => new DirectMessageOutcome.Failed().As(),
        };

        ModerationErrors.AfterDirectMessage(error, dm, "ban").ShouldBeSameAs(error);
    }
}
