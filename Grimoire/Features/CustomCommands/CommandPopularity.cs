// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.CustomCommands;

/// <summary>A command's place among the commands the viewer can see.</summary>
public static class CommandPopularity<RT>
    where RT : Has<Eff<RT>, ICommandCatalogIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>
{
    /// <summary><paramref name="name" />'s place; None when it hasn't been used.</summary>
    public static Eff<RT, Option<Popularity>> Of(UsageRequest request, CustomCommandName name) =>
        Ranked(request).Map(ranked => CommandPopularity.Of(ranked, name));

    /// <summary>Every command the viewer can see, ranked as the command leaderboard ranks them.</summary>
    public static Eff<RT, Seq<CustomCommandSql.OverallRow>> Ranked(UsageRequest request) =>
        from catalog in CommandCatalog<RT>.Of(request.Guild)
        from rows in Db<RT>.Query<CustomCommandSql.OverallRow>(
            CustomCommandSql.Overall(request.Guild)
        )
        select CommandPopularity.Ranked(rows, name =>
            catalog.Find(name).ForAll(request.Viewer.Sees)
        );
}

public static class CommandPopularity
{
    /// <summary>
    ///     The commands <paramref name="visible" /> keeps, most used first, then by name: the command leaderboard's
    ///     order. Pure.
    /// </summary>
    [Pure]
    public static Seq<CustomCommandSql.OverallRow> Ranked(
        Seq<CustomCommandSql.OverallRow> rows,
        Func<CustomCommandName, bool> visible
    ) =>
        toSeq(
            rows.AsEnumerable()
                .Where(row => visible(row.Name))
                .OrderByDescending(row => row.Uses)
                .ThenBy(row => row.Name.Value, StringComparer.Ordinal)
        );

    /// <summary><paramref name="name" />'s place in <paramref name="ranked" />; None when it hasn't been used. Pure.</summary>
    [Pure]
    public static Option<Popularity> Of(
        Seq<CustomCommandSql.OverallRow> ranked,
        CustomCommandName name
    ) =>
        ranked.AsEnumerable().ToList().FindIndex(row => row.Name == name) is var index and >= 0
            ? Some(new Popularity(index + 1, ranked.Count))
            : None;
}

/// <summary>A command's place on the server's command leaderboard: 1 is the most used.</summary>
public sealed record Popularity(int Rank, int Of)
{
    /// <summary>"#3 of 12 commands".</summary>
    public string Text => $"#{this.Rank} of {this.Of} commands";
}
