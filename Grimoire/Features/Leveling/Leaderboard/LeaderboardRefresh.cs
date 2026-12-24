// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Workers;
using LanguageExt;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Leveling.Leaderboard;

/// <summary>Recomputes the leaderboard's ranks every <see cref="Every" />.</summary>
internal sealed class LeaderboardRefresh(GrimoireEnv env) : EffectBackgroundService(env, Every)
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(15);

    protected override Eff<GrimoireRuntime, Unit> Tick() =>
        this.Items.Item(
            "leaderboard",
            Db<GrimoireRuntime>.Execute(LeaderboardSql.Refresh()).Map(_ => unit)
        );
}
