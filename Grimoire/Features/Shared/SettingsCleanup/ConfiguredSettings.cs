// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.SettingsCleanup;

/// <summary>Reads the documents of a guild's modules that are on, as Check, Fix and the settings scan see them.</summary>
public static class ConfiguredSettings<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    /// <summary>The module states and General's document always; each other module's documents only while it's on.</summary>
    public static Eff<RT, (ModuleStates Modules, ConfiguredSettings Settings)> Read(
        GuildId guild
    ) =>
        from modules in Settings<RT>.Read<ModuleStates>(guild)
        from general in Settings<RT>.Read<GeneralConfig>(guild)
        from moderation in When<ModerationConfig>(guild, modules)
        from ignores in When<DiagnosticsIgnoreList>(guild, modules)
        from spam in When<SpamFilterOverrides>(guild, modules)
        from messageLog in When<MessageLogConfig>(guild, modules)
        from overrides in When<MessageLogOverrides>(guild, modules)
        from userLog in When<UserLogConfig>(guild, modules)
        from leveling in When<LevelingConfig>(guild, modules)
        from rewards in When<LevelRewards>(guild, modules)
        from exclusions in When<XpExclusions>(guild, modules)
        select (
            modules,
            new ConfiguredSettings(
                general,
                moderation,
                ignores,
                messageLog.Bind(config => overrides.Map(channels => (config, channels))),
                userLog,
                leveling.Bind(config =>
                    rewards.Bind(roles => exclusions.Map(excluded => (config, roles, excluded)))
                ),
                spam
            )
        );

    /// <summary>The module's document when its module is on; None, without reading it, when it's off.</summary>
    private static Eff<RT, Option<T>> When<T>(GuildId guild, ModuleStates modules)
        where T : class, IModuleDocument<T> =>
        modules.IsEnabled(T.Module)
            ? Settings<RT>.Read<T>(guild).Map(Optional)
            : Eff<RT, Option<T>>.Pure(None);
}

/// <summary>The documents of the modules that are on; None for one that's off.</summary>
public sealed record ConfiguredSettings(
    GeneralConfig General,
    Option<ModerationConfig> Moderation,
    Option<DiagnosticsIgnoreList> Ignores,
    Option<(MessageLogConfig Config, MessageLogOverrides Overrides)> MessageLog,
    Option<UserLogConfig> UserLog,
    Option<(LevelingConfig Config, LevelRewards Rewards, XpExclusions Exclusions)> Leveling,
    Option<SpamFilterOverrides> SpamFilter
);
