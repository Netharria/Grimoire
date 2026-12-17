// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Leveling;

/// <summary>Posts a member's new level to the level-up log; nothing when that log is off.</summary>
public static class AnnounceLevel<RT>
    where RT : Has<Eff<RT>, IGuildLogIO>, Has<Eff<RT>, ITelemetryIO>
{
    public static Eff<RT, Unit> Run(MemberSnapshot member, Level level, DateTimeOffset at) =>
        GuildLogs<RT>.Post(LevelingEmbeds.LevelUp(member, level, at));
}
