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

namespace Grimoire.Features.CustomCommands.Stats;

/// <summary><c>/Commands Stats</c>: two reads, after the command is found visible.</summary>
public static class ShowStats<RT>
    where RT : Has<Eff<RT>, ICommandCatalogIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>
{
    public static Eff<RT, Reply> Run(UsageRequest request) =>
        request.Name.Match(name => Of(request, name),
            () => Eff<RT, Reply>.Fail(new Invalid("Name the command to show.")));

    private static Eff<RT, Reply> Of(UsageRequest request, CustomCommandName name) =>
        from _ in VisibleCommand<RT>.Find(request, name)
        from stats in Db<RT>.QuerySingle<CustomCommandSql.StatsRow>(
            CustomCommandSql.Stats(request.Guild, name, request.At))
        from top in Db<RT>.Query<CustomCommandSql.RankingRow>(
            CustomCommandSql.Ranking(request.Guild, name, CustomCommandEmbeds.TopUsers))
        from popularity in CommandPopularity<RT>.Of(request, name)
        select Reply.Of(CustomCommandEmbeds.Stats(name, stats, top, popularity));
}
