// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;
using static Grimoire.UnitTests.Features.CustomCommands.CustomCommandFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

/// <summary>A command's place on the command leaderboard, among the commands the viewer can see.</summary>
public sealed class CommandPopularityTests
{
    private static readonly Seq<CustomCommandSql.OverallRow> _rows =
    [
        new(Name("hug"), 4),
        new(Name("secret"), 9),
        new(Name("wave"), 4),
        new(Name("rules"), 12),
    ];

    private static Seq<CustomCommandSql.OverallRow> Ranked(
        Func<CustomCommandName, bool>? visible = null
    ) => CommandPopularity.Ranked(_rows, visible ?? (_ => true));

    [Fact]
    public void Ranked_IsMostUsedFirst_ThenByName() =>
        Ranked().Select(row => row.Name.Value).ShouldBe(["rules", "secret", "hug", "wave"]);

    [Fact]
    public void Of_IsTheCommandsPlace_OutOfEveryRankedCommand() =>
        CommandPopularity.Of(Ranked(), Name("hug")).ShouldBe(Some(new Popularity(3, 4)));

    [Fact]
    public void Of_LeavesOutCommandsTheViewerCannotSee() =>
        CommandPopularity
            .Of(Ranked(name => name.Value != "secret"), Name("hug"))
            .ShouldBe(Some(new Popularity(2, 3)));

    [Fact]
    public void Of_ACommandNeverUsed_IsNone() =>
        CommandPopularity.Of(Ranked(), Name("new")).ShouldBe(None);

    [Fact]
    public void Text_SaysThePlace_AndOutOfHowMany() =>
        new Popularity(3, 12).Text.ShouldBe("#3 of 12 commands");
}
