// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Warn;
using Grimoire.Structs;
using static Grimoire.UnitTests.Features.Moderation.Warn.WarnFixture;

namespace Grimoire.UnitTests.Features.Moderation.Warn;

/// <summary>The warn's reply and DM (spec 3.2, section 3.5).</summary>
public sealed class WarnEmbedsTests
{
    [Fact]
    public void TheReply_HasItsFieldsInOrder()
    {
        var embed = WarnEmbeds.Warned(Request(User(Target)), SinNumber, new DirectMessageOutcome.Sent());

        embed.Author!.Name.ShouldBe("Warn");
        embed.Fields!.Select(field => (field.Name, field.Value, field.Inline)).ShouldBe([
            ("User", "<@40>", true),
            ("Sin Id", "**7**", true),
            ("Moderator", "<@30>", true),
            ("Reason", "be nice", false),
            ("Notified", "By DM", false)
        ]);
        embed.Color.ShouldBe(GrimoireColor.Yellow);
        embed.Timestamp.ShouldBe(At);
    }

    public static TheoryData<DirectMessageOutcome, string> Outcomes => new()
    {
        { new DirectMessageOutcome.Sent(), "By DM" },
        { new DirectMessageOutcome.NotInServer(), "No: they aren't in the server" },
        { new DirectMessageOutcome.Bot(), "No: bots can't receive DMs" },
        { new DirectMessageOutcome.Refused(), "No: their DMs are closed" },
        { new DirectMessageOutcome.Failed(), "No: the DM couldn't be sent" }
    };

    [Theory]
    [MemberData(nameof(Outcomes))]
    public void Notified_SaysWhatHappenedToTheDm(DirectMessageOutcome dm, string wording)
        => Field(WarnEmbeds.Warned(Request(User(Target)), SinNumber, dm), "Notified").ShouldBe(wording);

    /// <summary>MOD-68: shown verbatim, and only in an embed, which never pings.</summary>
    [Fact]
    public void TheReason_KeepsItsMarkup()
    {
        const string reason = "@everyone **hi** `code`";

        Field(WarnEmbeds.Warned(Request(User(Target), reason), SinNumber, new DirectMessageOutcome.Sent()), "Reason")
            .ShouldBe(reason);
    }

    [Fact]
    public void TheDm_NamesTheServer_TheModerator_AndTheReason()
    {
        var dm = WarnEmbeds.DirectMessage(Request(User(Target)), SinNumber);

        dm.Author!.Name.ShouldBe("Warning Id 7");
        dm.Description.ShouldBe("You have been warned in **Test Server** by <@30> for be nice");
        dm.Color.ShouldBe(GrimoireColor.Yellow);
    }
}
