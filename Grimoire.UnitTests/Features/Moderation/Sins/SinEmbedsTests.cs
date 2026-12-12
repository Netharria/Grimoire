// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Sins;
using Grimoire.Structs;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Sins.SinFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Sins;

public sealed class SinEmbedsTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly long _unix = _at.ToUnixTimeSeconds();

    private static SinRecord Sin(Option<ModerationReason> reason = default, ModerationActor? actor = null) =>
        new(new SinId(7), SinType.Warn, new UserId(40), Guild, actor ?? new ModerationActor.Moderator(new ModeratorId(30)),
            _at, reason, None);

    private static string Base(string reason = "rude", string moderator = "<@30>") =>
        $"**7 : Warn** : <t:{_unix}:f>\n\tReason: {reason}\n\tModerator: {moderator}\n";

    [Fact]
    public void AnActiveSin_IsOneLine()
    {
        SinEmbeds.Line(new SinLogEntry(Sin(Reason("rude")), new SinStanding.Active())).ShouldBe(Base());
    }

    /// <summary>The pardon's reason is shown under the pardon.</summary>
    [Fact]
    public void APardonedSin_IsStruckThrough_WithWhoAndWhen_AndThePardonReason()
    {
        var line = SinEmbeds.Line(new SinLogEntry(Sin(Reason("rude")),
            new SinStanding.Pardoned(Pardoner, _at, Reason("sorry"))));

        line.ShouldBe($"~~{Base()}~~**Pardoned by: <@31> on <t:{_unix}:f>**\n\tPardon reason: sorry\n");
    }

    [Fact]
    public void ALegacyPardonWithNoReason_ShowsNoPardonReasonLine()
    {
        SinEmbeds.Line(new SinLogEntry(Sin(Reason("rude")), new SinStanding.Pardoned(Pardoner, _at, None)))
            .ShouldBe($"~~{Base()}~~**Pardoned by: <@31> on <t:{_unix}:f>**\n");
    }

    [Fact]
    public void ALapsedSin_IsStruckThrough_WithWhenItLapsed()
    {
        SinEmbeds.Line(new SinLogEntry(Sin(Reason("rude")), new SinStanding.Lapsed(_at)))
            .ShouldBe($"~~{Base()}~~*Lapsed on <t:{_unix}:f>*\n");
    }

    /// <summary>A missing reason and the System actor are each said.</summary>
    [Fact]
    public void NoReason_AndNoModerator_AreSaid()
    {
        SinEmbeds.Line(new SinLogEntry(Sin(actor: new ModerationActor.System()), new SinStanding.Active()))
            .ShouldBe(Base("No reason given", "System"));
    }

    [Fact]
    public void TheSummary_CountsInAFixedOrder_WithSingulars()
    {
        SinEmbeds.OlderSummary(new SinCounts(1, 212, 0, 2)).ShouldBe(
            "**Older than the auto-pardon window:** 1 warn, 212 mutes, 2 kicks. Use `show: Full` to list them.");
    }

    [Fact]
    public void Pages_HoldAtMost2048Characters_AndNeverSplitALine()
    {
        var lines = toSeq(Enumerable.Range(0, 30).Select(i => new string((char)('a' + i % 26), 199) + "\n"));

        var pages = SinEmbeds.Pages(lines);

        pages.Count.ShouldBe(3);
        pages.ShouldAllBe(page => page.Length <= SinEmbeds.PageLength && page.Length % 200 == 0);
        string.Concat(pages).ShouldBe(string.Concat(lines));
    }

    [Fact]
    public void Pages_OfNothing_AreNone()
    {
        SinEmbeds.Pages([]).ShouldBeEmpty();
    }

    [Fact]
    public void TheModeratorCounts_AreInlineFields_InTodaysOrder_InPurple()
    {
        var embed = SinEmbeds.ModeratorCounts(User(Moderator), new SinCounts(1, 2, 3, 4));

        embed.Fields!.Select(field => (field.Name, field.Value, field.Inline))
            .ShouldBe([("Bans", "3", true), ("Mutes", "2", true), ("Warns", "1", true), ("Kicks", "4", true)]);
        embed.Color.ShouldBe(GrimoireColor.Purple);
    }

    [Fact]
    public void Pages_FillExactly2048_BeforeStartingAnother()
    {
        var half = new string('a', 1023) + "\n";

        SinEmbeds.Pages([half, half, "b"]).Map(page => page.Length).ShouldBe([2048, 1]);
    }


    /// <summary>A line longer than a page is its own page; no empty page comes before it.</summary>
    [Fact]
    public void ALineLongerThanAPage_IsAPageOfItsOwn()
    {
        SinEmbeds.Pages([new string('a', 3000)]).Map(page => page.Length).ShouldBe([3000]);
    }

}
