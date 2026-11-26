// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Data.Dapper;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Data;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Settings;
using Grimoire.Settings.Services;
using Grimoire.Functional.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

using Grimoire.Features.Moderation.Ban;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.Features.Shared;

namespace Grimoire.Functional;

internal static class FunctionalServiceRegistration
{
    extension(IServiceCollection services)
    {
        /// <summary>
        ///     Registers the language-ext runtime: the live capabilities, the <see cref="GrimoireEnv" /> that bundles
        ///     them, and the command and event runners. All singletons: the capabilities hold no per-request state, and
        ///     the per-command reply capability is built by <see cref="CommandRunner" /> for each run. The database
        ///     capability uses the <see cref="NpgsqlDataSource" /> registered by <c>AddGrimoire</c>, which the EF
        ///     contexts share (spec 1.3, OQ-1). <see cref="ITelemetryIO" /> takes the <c>ActivitySource</c> and
        ///     <see cref="GrimoireMetrics" /> that <c>AddTelemetry</c> registers (spec 1.6). <see cref="IPluralKitIO" /> comes from <c>AddPluralKit</c>, which reads its
        ///     settings (spec 1.5). <see cref="ISettingsIO" /> uses the <c>Settings</c> cache that
        ///     <c>AddSettingsServices</c> registers (spec 3.1).
        /// </summary>
        public IServiceCollection AddEffectRuntime()
        {
            DapperTypeHandlers.Register();
            SettingsSql.RegisterDocuments();
            return services
                .AddSingleton<ITimeIO, LiveTimeIO>()
                .AddSingleton<ILogIO, LiveLogIO>()
                .AddSingleton<IAlertIO, LiveAlertIO>()
                .AddSingleton<IGuildLogIO, LiveGuildLogIO>()
                .AddSingleton<ITelemetryIO, LiveTelemetryIO>()
                .AddSingleton<IDatabaseIO, NpgsqlDatabaseIO>()
                .AddSingleton<IDiscordIO, LiveDiscordIO>()
                .AddSingleton<IGuildIssueIO, LiveGuildIssueIO>()
                .AddSingleton<ISettingsIO, LiveSettingsIO>()
                .AddSingleton<IBanHandoffIO>(provider =>
                    new LiveBanHandoffIO(provider.GetRequiredService<TimeProvider>()))
                .AddSingleton<IThreadLockIO, LiveThreadLockIO>()
                .AddSingleton<IBotDeletionIO>(provider =>
                    new LiveBotDeletionIO(provider.GetRequiredService<TimeProvider>()))
                .AddSingleton<ISpamTrackerIO, LiveSpamTrackerIO>()
                .AddSingleton(provider => new GrimoireEnv(
                    provider.GetRequiredService<ITimeIO>(),
                    provider.GetRequiredService<ILogIO>(),
                    provider.GetRequiredService<IAlertIO>(),
                    provider.GetRequiredService<IGuildLogIO>(),
                    provider.GetRequiredService<ITelemetryIO>(),
                    provider.GetRequiredService<IDatabaseIO>(),
                    provider.GetRequiredService<IDiscordIO>(),
                    provider.GetRequiredService<IGuildIssueIO>(),
                    provider.GetRequiredService<IPluralKitIO>(),
                    provider.GetRequiredService<ISettingsIO>(),
                    provider.GetRequiredService<IBanHandoffIO>(),
                    provider.GetRequiredService<IThreadLockIO>(),
                    provider.GetRequiredService<IBotDeletionIO>(),
                    provider.GetRequiredService<ISpamTrackerIO>()))
                .AddSingleton<CommandRunner>()
                .AddSingleton<EventRunner>();
        }
    }
}
