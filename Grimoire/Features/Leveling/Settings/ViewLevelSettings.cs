// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Leveling.Settings;

public static class ViewLevelSettings<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        from enabled in Settings<RT>.IsEnabled(call.Guild, Module.Leveling)
        from leveling in Settings<RT>.Read<LevelingConfig>(call.Guild)
        from levelUp in ChannelLine<RT>.Of(leveling.LogChannel)
        from rewards in ChannelLine<RT>.Of(leveling.RewardLogChannel)
        select LevelingEmbeds.Settings(enabled, leveling.Resolve(), levelUp, rewards);
}
