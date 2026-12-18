// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;

namespace Grimoire.Settings.Services;

public sealed partial class SettingsModule
{
    /// <summary>
    ///     The leveling curve and timeout, with defaults for what the guild hasn't set. A stored value outside today's
    ///     limits is used as stored.
    /// </summary>
    public Task<Fin<LevelingSettingEntry>> GetLevelingSettings(
        GuildId guildId,
        CancellationToken cancellationToken = default)
        => GetDocument<LevelingConfig>(guildId, cancellationToken).MapFin(leveling => leveling.Resolve());

    public Task<Fin<Write<int>>> SetLevelingSettings(
        GuildId guildId,
        ModeratorId setBy,
        LevelSettings settingToChange,
        int newValue,
        CancellationToken cancellationToken = default)
        => LevelSettingChange.Create(settingToChange, newValue).ToFin()
            .BindAsync(change => UpdateDocument<LevelingConfig>(guildId, setBy, leveling => change.Apply(leveling),
                cancellationToken))
            .MapFin(write => write.Map(_ => newValue));
}
