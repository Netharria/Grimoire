// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Documents;

namespace Grimoire.Settings.Helpers;

/// <summary>
///     The settings cache (spec 3.1, section 3.4): one named FusionCache, configured once in
///     <c>AddSettingsServices</c>, shared by <c>ISettingsIO</c> and the bridge's thread lock set.
/// </summary>
public static class SettingsCache
{
    public const string Name = "Settings";

    /// <summary>Q19: a fill that overlapped a write keeps the old value for an hour at most (SET-9).</summary>
    public static readonly TimeSpan Duration = TimeSpan.FromHours(1);

    /// <summary>SET-10: the longest an outage is covered with the last good value (OQ-4).</summary>
    public static readonly TimeSpan FailSafeMaxDuration = TimeSpan.FromDays(1);

    /// <summary>How often a load is tried again while fail-safe is serving a stale value.</summary>
    public static readonly TimeSpan FailSafeThrottleDuration = TimeSpan.FromSeconds(30);

    /// <summary>A load slower than this serves the stale value, when there is one, and finishes in the background.</summary>
    public static readonly TimeSpan FactorySoftTimeout = TimeSpan.FromSeconds(2);

    /// <summary>One entry per guild and document (C13, C14), so a disabled module's document is never cached.</summary>
    public static string Document(SettingsDocument document, GuildId guildId) => $"Settings_{document}_{guildId}";

    public static string ThreadLocks(GuildId guildId) => $"ThreadLocks_{guildId}";
}
