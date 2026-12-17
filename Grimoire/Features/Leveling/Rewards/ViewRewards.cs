// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Sins;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Leveling.Rewards;

/// <summary><c>/Rewards View</c>: the cached document as pages, one line per reward by level.</summary>
public static class ViewRewards<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        Settings<RT>.Read<LevelRewards>(call.Guild).Map(ViewRewards.Render);
}

/// <summary>The view's rendering. Pure.</summary>
public static class ViewRewards
{
    public const string Title = "Rewards";
    public const string Empty = "This server does not have any rewards.";

    [Pure]
    public static Reply Render(LevelRewards rewards) =>
        rewards.Roles.IsEmpty
            ? Reply.Of(GrimoireColor.DarkPurple, Empty, Title)
            : Reply.Pages(GrimoireColor.DarkPurple, Title, SinEmbeds.Pages(LevelingEmbeds.RewardLines(rewards))
                .Map(page => page.TrimEnd('\n')));
}
