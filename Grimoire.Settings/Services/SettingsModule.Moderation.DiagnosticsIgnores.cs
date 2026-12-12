// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;

namespace Grimoire.Settings.Services;

public sealed partial class SettingsModule
{
    public Task<Fin<IReadOnlySet<DiagnosticsTarget>>> GetDiagnosticsIgnoredItemsAsync(
        GuildId guildId,
        CancellationToken cancellationToken = default)
        => ReadDocument<DiagnosticsIgnoreList, IReadOnlySet<DiagnosticsTarget>>(guildId,
            ignores => ignores.Targets,
            cancellationToken);
}
