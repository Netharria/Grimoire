// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Purge;
using Grimoire.Structs;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Purge;

/// <summary><c>/Purge</c>'s wording.</summary>
public sealed class PurgeEmbedsTests
{
    private static readonly ChannelId _channel = new(20);

    private static PurgeRequest Request(PurgeTarget target) =>
        PurgeRequest
            .Validate(Slash("Purge All"), new PurgeInput(Call(), _channel, target, 5, None))
            .ShouldSucceed();

    [Theory]
    [InlineData(1, PurgeStop.Count, "Purged 1 message.")]
    [InlineData(3, PurgeStop.End, "Purged 3 messages.")]
    [InlineData(3, PurgeStop.Age, "Purged 3 messages.\n" + PurgeMessages.OlderMessagesStay)]
    [InlineData(2, PurgeStop.ScanLimit, "Purged 2 messages.\n" + PurgeMessages.LookedThroughLimit)]
    [InlineData(0, PurgeStop.End, PurgeMessages.NothingToPurge)]
    [InlineData(
        0,
        PurgeStop.Age,
        PurgeMessages.NothingToPurge + "\n" + PurgeMessages.OlderMessagesStay
    )]
    public void TheReply_GivesTheCount_AndWhyItStoppedShort(
        int deleted,
        PurgeStop stop,
        string expected
    )
    {
        var reply = PurgeMessages.Reply(new PurgeResult.Done(deleted, stop));

        reply.Embed.Description.ShouldBe(expected);
        reply.Embed.Color.ShouldBe(deleted == 0 ? GrimoireColor.Yellow : GrimoireColor.Green);
    }

    [Fact]
    public void APartialPurge_IsYellow_WithDiscordsAnswer()
    {
        var reply = PurgeMessages.Reply(new PurgeResult.Stopped(100, 250, new Forbidden("No.")));

        reply.Embed.Description.ShouldBe("Purged 100 of 250 messages. Then Discord refused: No.");
        reply.Embed.Color.ShouldBe(GrimoireColor.Yellow);
    }

    [Fact]
    public void TheLogLine_NamesWhoWhoseAndWhere()
    {
        PurgeMessages
            .Log(Request(new PurgeTarget.Everyone()), 1)
            .Message.Embeds[0]
            .Description.ShouldBe("<@30> purged 1 message in <#20>");
        PurgeMessages
            .Log(Request(new PurgeTarget.Author(User(new UserId(100)))), 3)
            .Message.Embeds[0]
            .Description.ShouldBe("<@30> purged 3 messages from <@100> in <#20>");
    }

    [Fact]
    public void TheAuditReason_IsPlainText()
    {
        PurgeMessages.Reason(Request(new PurgeTarget.Everyone())).ShouldBe("/Purge by mod");
        PurgeMessages
            .Reason(Request(new PurgeTarget.Author(User(new UserId(100)))))
            .ShouldBe("/Purge of someone's messages by mod");
    }

    [Fact]
    public void TheStopTag_NamesHowItEnded()
    {
        new PurgeResult.Done(1, PurgeStop.ScanLimit).StopTag.ShouldBe("scan_limit");
        new PurgeResult.Done(1, PurgeStop.Count).StopTag.ShouldBe("count");
        new PurgeResult.Stopped(1, 2, new Forbidden("No.")).StopTag.ShouldBe("failed");
    }
}
