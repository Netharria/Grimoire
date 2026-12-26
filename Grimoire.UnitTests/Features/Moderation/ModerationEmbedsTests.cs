// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Ban;
using Grimoire.Structs;
using Grimoire.UnitTests.Features.Moderation.Ban;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation;

/// <summary>The one moderation embed and the ban embeds.</summary>
public sealed class ModerationEmbedsTests
{
    private static readonly ModerationReason _spam = ModerationReason
        .Create("spam")
        .ShouldSucceed();

    private static readonly ModerationActor _byModerator = new ModerationActor.Moderator(
        new ModeratorId(Moderator.Value)
    );

    [Fact]
    public void TheActionEmbed_HasItsPartsInOrder()
    {
        var embed = ModerationEmbeds
            .Action(
                "Banned",
                Target,
                SinNumber,
                _byModerator,
                _spam,
                new DirectMessageOutcome.Sent(),
                GrimoireColor.Red,
                At
            )
            .Build();

        embed.Author!.Name.ShouldBe("Banned");
        FieldNames(embed).ShouldBe(["User", "Sin Id", "Moderator", "Reason", "Notified"]);
        (
            Field(embed, "User"),
            Field(embed, "Sin Id"),
            Field(embed, "Moderator"),
            Field(embed, "Reason"),
            Field(embed, "Notified")
        ).ShouldBe(("<@40>", "**7**", "<@30>", "spam", "By DM"));
        embed.Color.ShouldBe(GrimoireColor.Red);
        embed.Timestamp.ShouldBe(At);
    }

    /// <summary>No reason, no Reason field; the system names nobody.</summary>
    [Fact]
    public void MissingParts_AreLeftOut()
    {
        var embed = ModerationEmbeds
            .Action(
                "Banned",
                Target,
                SinNumber,
                new ModerationActor.System(),
                None,
                None,
                GrimoireColor.Red,
                At
            )
            .Build();

        FieldNames(embed).ShouldBe(["User", "Sin Id"]);
    }

    /// <summary>A ban the event hasn't recorded yet says where it will appear.</summary>
    [Fact]
    public void AMissingSin_ShowsWhatItIsGiven()
    {
        var embed = ModerationEmbeds
            .Action(
                "Banned",
                Target,
                None,
                _byModerator,
                None,
                None,
                GrimoireColor.Red,
                At,
                BanEmbeds.NotRecordedYet
            )
            .Build();

        Field(embed, "Sin Id").ShouldBe("Not recorded yet: it will appear in the mod log.");
    }

    [Fact]
    public void AMissingSin_WithNothingToShow_IsLeftOut() =>
        FieldNames(
                ModerationEmbeds
                    .Action(
                        "Unbanned",
                        Target,
                        None,
                        _byModerator,
                        None,
                        None,
                        GrimoireColor.Green,
                        At
                    )
                    .Build()
            )
            .ShouldBe(["User", "Moderator"]);

    [Theory]
    [InlineData("sent", "By DM")]
    [InlineData("not_in_server", "No: they aren't in the server")]
    [InlineData("bot", "No: bots can't receive DMs")]
    [InlineData("refused", "No: their DMs are closed")]
    [InlineData("failed", "No: the DM couldn't be sent")]
    public void Notified_WordsEachOutcome(string outcome, string wording) =>
        ModerationEmbeds
            .Notified(
                outcome switch
                {
                    "sent" => new DirectMessageOutcome.Sent(),
                    "not_in_server" => new DirectMessageOutcome.NotInServer(),
                    "bot" => new DirectMessageOutcome.Bot(),
                    "refused" => new DirectMessageOutcome.Refused(),
                    _ => new DirectMessageOutcome.Failed(),
                }
            )
            .ShouldBe(wording);

    /// <summary>Shown verbatim, and an embed has no content, so it pings nobody.</summary>
    [Fact]
    public void AReason_IsShownVerbatim()
    {
        var reason = ModerationReason.Create("@everyone **look**").ShouldSucceed();

        Field(
                ModerationEmbeds
                    .Action(
                        "Kick",
                        Target,
                        SinNumber,
                        _byModerator,
                        reason,
                        None,
                        GrimoireColor.Yellow,
                        At
                    )
                    .Build(),
                "Reason"
            )
            .ShouldBe("@everyone **look**");
    }

    [Fact]
    public void ForReason_IsEmptyWithoutOne()
    {
        ModerationEmbeds.ForReason(None).ShouldBe(string.Empty);
        ModerationEmbeds.ForReason(_spam).ShouldBe(" for spam");
    }

    [Fact]
    public void TheUnbanLog_NamesBothModerators_WhenKnown()
    {
        var embed = BanRemoved.UnbanLogged(
            Target,
            new LatestBan(SinNumber, _byModerator),
            new ModeratorId(31),
            At
        );

        FieldNames(embed).ShouldBe(["User", "Sin Id", "Banned by", "Unbanned by"]);
        (Field(embed, "Banned by"), Field(embed, "Unbanned by")).ShouldBe(("<@30>", "<@31>"));
        embed.Color.ShouldBe(GrimoireColor.Green);
    }

    [Fact]
    public void TheUnbanLog_LeavesOutWhatIsntKnown() =>
        FieldNames(
                BanRemoved.UnbanLogged(
                    Target,
                    new LatestBan(SinNumber, new ModerationActor.System()),
                    None,
                    At
                )
            )
            .ShouldBe(["User", "Sin Id"]);

    [Fact]
    public void TheUnbanLog_IsTitled_AndItsFieldsAreInline()
    {
        var embed = BanRemoved.UnbanLogged(
            Target,
            new LatestBan(SinNumber, _byModerator),
            new ModeratorId(31),
            At
        );

        embed.Author!.Name.ShouldBe("Unbanned");
        embed.Fields!.ShouldAllBe(field => field.Inline);
        embed.Timestamp.ShouldBe(At);
    }

    /// <summary>Every way a ban is logged is titled "Banned", whoever made it.</summary>
    [Fact]
    public void TheBanLog_IsTitledBanned_ForEveryAttribution()
    {
        var pending = BanAddedTestClaims.Pending();
        BanAttribution[] attributions =
        [
            new BanAttribution.ByCommand(pending),
            new BanAttribution.FromAuditLog(_byModerator, _spam),
            new BanAttribution.Unattributed(None),
        ];

        attributions
            .Select(attribution => BanAdded.Logged(Target, SinNumber, attribution, At).Author!.Name)
            .ShouldAllBe(name => name == "Banned");
    }
}
