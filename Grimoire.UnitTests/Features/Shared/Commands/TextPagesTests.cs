// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Commands;

namespace Grimoire.UnitTests.Features.Shared.Commands;

/// <summary>Packing lines into embed pages.</summary>
public sealed class TextPagesTests
{
    [Fact]
    public void Pages_HoldAtMost2048Characters_AndNeverSplitALine()
    {
        var lines = toSeq(
            Enumerable.Range(0, 30).Select(i => new string((char)('a' + (i % 26)), 199) + "\n")
        );

        var pages = TextPages.Of(lines);

        pages.Count.ShouldBe(3);
        pages.ShouldAllBe(page => page.Length <= TextPages.PageLength && page.Length % 200 == 0);
        string.Concat(pages).ShouldBe(string.Concat(lines));
    }

    [Fact]
    public void Pages_OfNothing_AreNone() => TextPages.Of([]).ShouldBeEmpty();

    [Fact]
    public void Pages_FillExactly2048_BeforeStartingAnother()
    {
        var half = new string('a', 1023) + "\n";

        TextPages.Of([half, half, "b"]).Map(page => page.Length).ShouldBe([2048, 1]);
    }

    /// <summary>A line longer than a page is its own page; no empty page comes before it.</summary>
    [Fact]
    public void ALineLongerThanAPage_IsAPageOfItsOwn() =>
        TextPages.Of([new string('a', 3000)]).Map(page => page.Length).ShouldBe([3000]);

    private const int Page = 4096;

    [Fact]
    public void Joined_AShortList_IsOnePage() =>
        TextPages.Joined(["one", "two"], Page).ShouldBe(["one\ntwo"]);

    [Fact]
    public void Joined_NoLines_IsNoPages() => TextPages.Joined([], Page).ShouldBeEmpty();

    [Fact]
    public void Joined_BreaksOnlyBetweenLines_AndKeepsEveryLine()
    {
        var lines = Enumerable
            .Range(0, 500)
            .Select(i => $"line {i:D3} " + new string('x', 40))
            .ToArray();

        var pages = TextPages.Joined(toSeq(lines), Page);

        pages.Count.ShouldBeGreaterThan(1);
        pages.ShouldAllBe(page => page.Length <= Page);
        pages.SelectMany(page => page.Split('\n')).ShouldBe(lines);
    }

    /// <summary>A line longer than a page, such as a 4,096-character reward message with its prefix, is split, not lost.</summary>
    [Fact]
    public void Joined_ALineLongerThanAPage_IsSplitAcrossPages()
    {
        var line = new string('a', 5000);

        var pages = TextPages.Joined(["before", line, "after"], Page);

        pages.ShouldAllBe(page => page.Length <= Page);
        string.Concat(pages).Replace("\n", "").ShouldBe("before" + line + "after");
    }
}
