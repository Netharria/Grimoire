// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Documents;
using Microsoft.Extensions.DependencyInjection;
using ZiggyCreatures.Caching.Fusion;

namespace Grimoire.Functional.Settings;

/// <summary>
///     The settings cache: one named, in-memory FusionCache used by <see cref="LiveSettingsIO" />. Cached documents
///     are immutable records, shared by every reader.
/// </summary>
public static class SettingsCache
{
    public const string Name = "Settings";

    /// <summary>
    ///     How long a document stays cached. A fill that overlapped a write keeps the old value this long at most.
    /// </summary>
    public static readonly TimeSpan Duration = TimeSpan.FromHours(1);

    /// <summary>The longest an outage is covered with the last good value.</summary>
    public static readonly TimeSpan FailSafeMaxDuration = TimeSpan.FromDays(1);

    /// <summary>How often a load is tried again while fail-safe is serving a stale value.</summary>
    public static readonly TimeSpan FailSafeThrottleDuration = TimeSpan.FromSeconds(30);

    /// <summary>A load slower than this serves the stale value, when there is one, and finishes in the background.</summary>
    public static readonly TimeSpan FactorySoftTimeout = TimeSpan.FromSeconds(2);

    /// <summary>One entry per guild and document.</summary>
    public static string Document(SettingsDocument document, GuildId guildId) =>
        $"Settings_{document}_{guildId.Value}";

    extension(IServiceCollection services)
    {
        /// <summary>
        ///     Registers the settings cache with a 1-hour expiry and fail-safe for a day, so an outage serves the last
        ///     good value.
        /// </summary>
        public IServiceCollection AddSettingsCache()
        {
            services
                .AddFusionCache(Name)
                .WithDefaultEntryOptions(options =>
                {
                    options.Duration = Duration;
                    options.IsFailSafeEnabled = true;
                    options.FailSafeMaxDuration = FailSafeMaxDuration;
                    options.FailSafeThrottleDuration = FailSafeThrottleDuration;
                    options.FactorySoftTimeout = FactorySoftTimeout;
                });
            return services;
        }
    }
}
