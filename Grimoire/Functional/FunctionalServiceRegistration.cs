// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Data.Dapper;
using Grimoire.Features.CustomCommands;
using Grimoire.Features.Leveling.Gain;
using Grimoire.Features.Logging;
using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Features.Logging.UserLogging;
using Grimoire.Features.Moderation.Ban;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Features.Shared.Gateway;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Data;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Settings;
using Grimoire.Functional.Telemetry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using ZiggyCreatures.Caching.Fusion;

namespace Grimoire.Functional;

internal static class FunctionalServiceRegistration
{
    extension(IServiceCollection services)
    {
        /// <summary>
        ///     Registers the language-ext runtime: the live capabilities, the <see cref="GrimoireEnv" /> that bundles
        ///     them, and the command and event runners, all as singletons. The capabilities hold no per-request state;
        ///     the per-command reply capability is built by <see cref="CommandRunner" /> for each run. The database
        ///     capability uses the <see cref="NpgsqlDataSource" /> registered by <c>AddGrimoire</c>, which the
        ///     migrations context shares. <see cref="ITelemetryIO" /> takes the <c>ActivitySource</c> and
        ///     <see cref="GrimoireMetrics" /> that <c>AddTelemetry</c> registers. <see cref="IPluralKitIO" /> comes
        ///     from <c>AddPluralKit</c>, which reads its settings. <see cref="ISettingsIO" /> uses the <c>Settings</c>
        ///     cache and <see cref="ICommandCatalogIO" /> the <c>CustomCommands</c> cache, both registered here.
        /// </summary>
        public IServiceCollection AddEffectRuntime()
        {
            DapperTypeHandlers.Register();
            SettingsSql.RegisterDocuments();
            services.AddSettingsCache();
            services
                .AddFusionCache(CommandCatalogCache.Name)
                .WithDefaultEntryOptions(options =>
                {
                    options.Duration = CommandCatalogCache.Duration;
                    options.IsFailSafeEnabled = true;
                    options.FailSafeMaxDuration = CommandCatalogCache.FailSafeMaxDuration;
                    options.FailSafeThrottleDuration = SettingsCache.FailSafeThrottleDuration;
                    options.FactorySoftTimeout = SettingsCache.FactorySoftTimeout;
                });
            return services
                .AddSingleton<ITimeIO, LiveTimeIO>()
                .AddSingleton<ILogIO, LiveLogIO>()
                .AddSingleton(provider =>
                    AlertSettings.FromConfiguration(
                        provider.GetRequiredService<IConfiguration>(),
                        provider.GetRequiredService<ILogger<AlertSettings>>()
                    )
                )
                .AddSingleton<LiveAlertIO>()
                .AddSingleton<IAlertIO>(provider => provider.GetRequiredService<LiveAlertIO>())
                .AddSingleton<IWarningsIO>(provider => provider.GetRequiredService<LiveAlertIO>())
                .AddSingleton<IIssueThrottleIO, LiveIssueThrottleIO>()
                .AddSingleton<LiveGatewayHealthIO>()
                .AddSingleton<IGatewayHealthIO>(provider =>
                    provider.GetRequiredService<LiveGatewayHealthIO>()
                )
                .AddSingleton<IGuildLogIO, LiveGuildLogIO>()
                .AddSingleton<ITelemetryIO, LiveTelemetryIO>()
                .AddSingleton<IDatabaseIO, NpgsqlDatabaseIO>()
                .AddSingleton<IDiscordIO, LiveDiscordIO>()
                .AddSingleton<IGuildIssueIO, LiveGuildIssueIO>()
                .AddSingleton<ISettingsIO, LiveSettingsIO>()
                .AddSingleton<IBanHandoffIO>(provider => new LiveBanHandoffIO(
                    provider.GetRequiredService<TimeProvider>()
                ))
                .AddSingleton<IThreadLockIO, LiveThreadLockIO>()
                .AddSingleton<IBotDeletionIO>(provider => new LiveBotDeletionIO(
                    provider.GetRequiredService<TimeProvider>()
                ))
                .AddSingleton<ISpamTrackerIO, LiveSpamTrackerIO>()
                .AddSingleton<IDeleteClaimIO, LiveDeleteClaimIO>()
                .AddSingleton<IAttachmentIO, LiveAttachmentIO>()
                .AddSingleton<IKnownProfilesIO, LiveKnownProfilesIO>()
                .AddSingleton<IInviteTrackerIO, LiveInviteTrackerIO>()
                .AddSingleton<IXpCooldownIO, LiveXpCooldownIO>()
                .AddSingleton<ICommandCatalogIO, LiveCommandCatalogIO>()
                .AddSingleton<ICommandDraftsIO, LiveCommandDraftsIO>()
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
                    provider.GetRequiredService<ISpamTrackerIO>(),
                    provider.GetRequiredService<IDeleteClaimIO>(),
                    provider.GetRequiredService<IAttachmentIO>(),
                    provider.GetRequiredService<IKnownProfilesIO>(),
                    provider.GetRequiredService<IInviteTrackerIO>(),
                    provider.GetRequiredService<IXpCooldownIO>(),
                    provider.GetRequiredService<ICommandCatalogIO>(),
                    provider.GetRequiredService<ICommandDraftsIO>(),
                    provider.GetRequiredService<IWarningsIO>(),
                    provider.GetRequiredService<IIssueThrottleIO>(),
                    provider.GetRequiredService<IGatewayHealthIO>()
                ))
                .AddSingleton<CommandRunner>()
                .AddSingleton<InteractionRunner>()
                .AddSingleton<EventRunner>();
        }
    }
}
