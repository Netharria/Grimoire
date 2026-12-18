// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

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

/// <summary>A log's channel as <c>View</c> shows it: off, a channel that's there, or one Discord says is gone.</summary>
public abstract record LogLine
{
    private LogLine()
    {
    }

    public sealed record Off : LogLine;

    public sealed record Found(ChannelId Channel) : LogLine;

    public sealed record Deleted(ChannelId Channel) : LogLine;
}

/// <summary>
///     <c>/LevelSettings View</c>: the module state, the leveling document read whether the module is on or not, and
///     each log channel looked up: one Discord doesn't have shows as deleted.
/// </summary>
public static class ViewLevelSettings<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        from enabled in Settings<RT>.IsEnabled(call.Guild, Module.Leveling)
        from leveling in Settings<RT>.Read<LevelingConfig>(call.Guild)
        from levelUp in Line(leveling.LogChannel)
        from rewards in Line(leveling.RewardLogChannel)
        select LevelingEmbeds.Settings(enabled, leveling.Resolve(), levelUp, rewards);

    /// <summary>Off without a lookup; otherwise the channel, cache first, with NotFound as deleted.</summary>
    private static Eff<RT, LogLine> Line(ChannelId? channel) =>
        channel is { } id
            ? Effect.OrNone(Discord<RT>.GetChannel(id)).Map(found => found.Match<LogLine>(
                _ => new LogLine.Found(id),
                () => new LogLine.Deleted(id)))
            : Eff<RT, LogLine>.Pure(new LogLine.Off());
}
