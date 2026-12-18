// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.CustomCommands.Leaderboard;

/// <summary>
///     <c>/Commands Leaderboard [name]</c>: the most used commands, leaving out those the member can't see, or one
///     command's top members.
/// </summary>
public static class ShowCommandLeaderboard<RT>
    where RT : Has<Eff<RT>, ICommandCatalogIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>
{
    public static Eff<RT, Reply> Run(UsageRequest request) =>
        request.Name.Match(name => One(request, name), () => Overall(request));

    private static Eff<RT, Reply> Overall(UsageRequest request) =>
        from catalog in CommandCatalog<RT>.Of(request.Guild)
        from rows in Db<RT>.Query<CustomCommandSql.OverallRow>(CustomCommandSql.Overall(request.Guild))
        from reply in Shown(CustomCommandEmbeds.Overall(rows,
            name => catalog.Find(name).ForAll(request.Viewer.Sees)), CustomCommandEmbeds.NoneUsedYet)
        select reply;

    private static Eff<RT, Reply> One(UsageRequest request, CustomCommandName name) =>
        from _ in VisibleCommand<RT>.Find(request, name)
        from rows in Db<RT>.Query<CustomCommandSql.RankingRow>(
            CustomCommandSql.Ranking(request.Guild, name, CustomCommandEmbeds.LeaderboardSize))
        from reply in Shown(CustomCommandEmbeds.Ranking(name, rows), CustomCommandEmbeds.NotUsedYet(name))
        select reply;

    private static Eff<RT, Reply> Shown(Option<DiscordEmbed> embed, string none) =>
        embed.Match(
            board => Eff<RT, Reply>.Pure(Reply.Of(board)),
            () => Eff<RT, Reply>.Fail(new Invalid(none)));
}
