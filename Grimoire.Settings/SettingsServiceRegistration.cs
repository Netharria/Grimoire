// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license.See LICENSE file in the project root for full license information.

using EntityFramework.Exceptions.PostgreSQL;
using Grimoire.Settings.Helpers;
using Grimoire.Settings.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ZiggyCreatures.Caching.Fusion;

namespace Grimoire.Settings;

public static class SettingsServiceRegistration
{
    /// <summary>
    ///     Registers the settings context over the <see cref="NpgsqlDataSource" /> the host registers, so it shares
    ///     the bot's one connection pool, and the settings cache (spec 3.1, section 3.4): one named FusionCache with a
    ///     1-hour expiry (Q19) and fail-safe for a day (SET-10), so an outage serves the last good value. There is no
    ///     distributed level: cached documents are immutable records, shared by every reader. <see cref="ISettingsIO" />
    ///     is registered by the effect runtime in Grimoire.
    /// </summary>
    public static IServiceCollection AddSettingsServices(this IServiceCollection services)
    {
        services.AddPooledDbContextFactory<SettingsDbContext>((provider, options) =>
            options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>(),
                    npgsqlOptionsAction => npgsqlOptionsAction.EnableRetryOnFailure())
                .UseExceptionProcessor());
        services.AddSettingsCache();
        services.AddSingleton<SettingsModule>();

        return services;
    }

    /// <summary>The settings cache alone, as production configures it, for tests that build the module by hand.</summary>
    public static IServiceCollection AddSettingsCache(this IServiceCollection services)
    {
        services.AddFusionCache(SettingsCache.Name)
            .WithDefaultEntryOptions(options =>
            {
                options.Duration = SettingsCache.Duration;
                options.IsFailSafeEnabled = true;
                options.FailSafeMaxDuration = SettingsCache.FailSafeMaxDuration;
                options.FailSafeThrottleDuration = SettingsCache.FailSafeThrottleDuration;
                options.FactorySoftTimeout = SettingsCache.FactorySoftTimeout;
            });
        return services;
    }
}
