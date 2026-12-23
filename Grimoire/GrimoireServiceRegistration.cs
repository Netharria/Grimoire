// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.Processors.TextCommands;
using DSharpPlus.Commands.Processors.TextCommands.Parsing;
using DSharpPlus.Extensions;
using DSharpPlus.Net.Gateway;
using Grimoire.Features.CustomCommands;
using Grimoire.Features.CustomCommands.Compaction;
using Grimoire.Features.CustomCommands.Use;
using Grimoire.Features.Leveling.Awards;
using Grimoire.Features.Leveling.Compaction;
using Grimoire.Features.Leveling.Ignores;
using Grimoire.Features.Leveling.Leaderboard;
using Grimoire.Features.Leveling.MemberLevel;
using Grimoire.Features.Leveling.Rewards;
using Grimoire.Features.Leveling.Settings;
using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Features.Logging.Retention;
using Grimoire.Features.Logging.Settings;
using Grimoire.Features.Logging.UserLogging;
using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Ban;
using Grimoire.Features.Moderation.Kick;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Moderation.ModSettings;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Features.Moderation.PublishSins;
using Grimoire.Features.Moderation.Purge;
using Grimoire.Features.Moderation.Sins;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.Features.Moderation.Warn;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Features.Shared.Gateway;
using Grimoire.Features.Shared.GeneralSettings;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Features.Shared.GuildStatus;
using Grimoire.Features.Shared.Messages;
using Grimoire.Features.Shared.Modules;
using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Features.Shared.SettingsHistory;
using Grimoire.Features.Shared.UserInfo;
using Grimoire.Functional;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.PluralKit;
using Grimoire.Functional.Telemetry;
using Grimoire.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Serilog;

namespace Grimoire;

internal static class GrimoireServiceRegistration
{
    extension(IServiceCollection services)
    {
        /// <summary>
        ///     Registers the whole bot: Discord client, event handlers, commands, databases and hosted services.
        /// </summary>
        public IServiceCollection AddGrimoire(IConfiguration configuration)
        {
            var token = configuration.GetValue<string>("token")!;
            var connectionString = configuration.GetConnectionString("Grimoire");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                var section = configuration.GetSection("ConnectionProperties");
                var hostname = section["Hostname"];
                var port = section["Port"];
                var dbName = section["DbName"];
                var username = section["Username"];
                var password = section["Password"];
                connectionString =
                    $"Host={hostname}; Port={port}; Database={dbName}; Username={username}; Password={password}; SSL Mode=Require; Trust Server Certificate=true";
            }

            services
                .AddSerilog(x =>
                    x.ReadFrom.Configuration(configuration).WithTelemetry(configuration)
                )
                .AddDiscordClient(token, Intents)
                .Configure<GatewayClientOptions>(options => options.ZombiedThreshold = 1)
                .Configure<DiscordConfiguration>(options =>
                {
                    options.SlidingMessageCacheExpiration = MessageCacheSliding;
                    options.AbsoluteMessageCacheExpiration = MessageCacheAbsolute;
                })
                .AddSingleton(_ => DataSource(connectionString))
                .AddMigrations()
                .AddSingleton(TimeProvider.System)
                .AddSingleton<GuildDownload>()
                .AddTelemetry(configuration)
                .AddEffectRuntime()
                .AddPluralKit()
                .ConfigureEventHandlers(eventHandlerBuilder =>
                    eventHandlerBuilder
                        .AddEventHandlers<MessageEvents>()
                        .AddEventHandlers<CommandEditorEvents>()
                        .AddEventHandlers<XpIgnoreEditorEvents>()
                        .AddEventHandlers<SpamFilterEditorEvents>()
                        .AddEventHandlers<MessageLogEditorEvents>()
                        .AddEventHandlers<DiagnosticsIgnoreEditorEvents>()
                        .AddEventHandlers<MessageDeleteEvents>()
                        .AddEventHandlers<BulkDeleteEvents>()
                        .AddEventHandlers<MessageEditEvents>()
                        .AddEventHandlers<ReactionAddEvents>()
                        .AddEventHandlers<ReactionRemoveEvents>()
                        .AddEventHandlers<ReactionClearEvents>()
                        .AddEventHandlers<MemberUpdateEvents>()
                        .AddEventHandlers<MemberJoinEvents>()
                        .AddEventHandlers<MemberLeaveEvents>()
                        .AddEventHandlers<ProfileSyncEvents>()
                        .AddEventHandlers<BanAddedHandler>()
                        .AddEventHandlers<BanRemovedHandler>()
                        .AddEventHandlers<MuteRejoinedHandler>()
                        .AddEventHandlers<MuteRestoreHandler>()
                        .AddEventHandlers<ThreadLockEvents>()
                        .AddEventHandlers<ChannelDeletedHandler>()
                        .AddEventHandlers<RoleDeletedHandler>()
                        .AddEventHandlers<GuildDownloadHandler>()
                        .AddEventHandlers<StrandedItemsRejoinHandler>()
                        .AddEventHandlers<SessionEvents>()
                        .AddEventHandlers<InviteEvents>()
                        .AddEventHandlers<GuildStatusEvents>()
                )
                .AddCommandsExtension(
                    (_, extension) =>
                    {
                        extension.AddCommands<ModuleCommands>();
                        extension.AddCommands<SettingsCommands>();
                        extension.AddCommands<GeneralSettingsCommands>();
                        extension.AddCommands<PurgeCommands>();
                        extension.AddCommands<UserInfoCommand>();
                        extension.AddCommands<DiagnosticsCommands>();

                        extension.AddCommands<AwardXpCommand>();
                        extension.AddCommands<ReclaimXpCommand>();
                        extension.AddCommands<RewardCommands>();
                        extension.AddCommands<IgnoreCommands>();
                        extension.AddCommands<LevelSettingsCommands>();
                        extension.AddCommands<LevelCommand>();
                        extension.AddCommands<LeaderboardCommand>();

                        extension.AddCommands<LogSettingsCommands>();

                        extension.AddCommands<Ban>();
                        extension.AddCommands<Unban>();
                        extension.AddCommands<LockCommand>();
                        extension.AddCommands<UnlockCommand>();
                        extension.AddCommands<MuteAdminCommands>();
                        extension.AddCommands<MuteCommand>();
                        extension.AddCommands<UnmuteCommand>();
                        extension.AddCommands<Kick>();
                        extension.AddCommands<PublishCommands>();
                        extension.AddCommands<ForgetSinCommand>();
                        extension.AddCommands<ModSettingsCommands>();
                        extension.AddCommands<PardonSinCommand>();
                        extension.AddCommands<SinLogCommand>();
                        extension.AddCommands<UpdateSinReasonCommand>();
                        extension.AddCommands<SpamFilterCommands>();
                        extension.AddCommands<Warn>();

                        extension.AddCommands<CustomCommandSettings>();
                        extension.AddCommands<CommandCommand>();

                        extension.AddCheck<RequireUserGuildPermissionsCheck>();
                        extension.CommandErrored += (sender, eventArgs) =>
                            CommandEvents.HandleEventAsync(sender.Client, eventArgs);
                        extension.CommandExecuted += (sender, eventArgs) =>
                            CommandEvents.HandleEventAsync(sender.Client, eventArgs);

                        var textCommandProcessor = new TextCommandProcessor(
                            new TextCommandConfiguration
                            {
                                PrefixResolver = new DefaultPrefixResolver(
                                    true,
                                    "!"
                                ).ResolvePrefixAsync,
                            }
                        );

                        var slashCommandProcessor = new SlashCommandProcessor();
                        slashCommandProcessor.AddConverters(
                            typeof(GrimoireServiceRegistration).Assembly
                        );

                        textCommandProcessor.AddConverters(
                            typeof(GrimoireServiceRegistration).Assembly
                        );

                        extension.AddProcessor(textCommandProcessor);
                        extension.AddProcessor(slashCommandProcessor);
                    },
                    new CommandsConfiguration { UseDefaultCommandErrorHandler = false }
                )
                .AddSingleton<GuildLog>()
                .AddHostedService<GuildLogPublisher>()
                .AddHostedService<UrgentAlertPoster>()
                .AddHostedService<DiscordStartService>()
                .AddHostedService<WarningReports>()
                .AddHostedService<GatewayWatchdog>()
                .AddHostedService<LogRetention>()
                .AddHostedService<XpCompaction>()
                .AddHostedService<UsageCompaction>()
                .AddSingleton<OutboxBacklog>()
                .AddHostedService<MuteProcessor>()
                .AddHostedService<LockProcessor>()
                .AddHostedService<SettingsScanService>()
                .AddHostedService<StrandedItemsService>()
                .AddHostedService<LeaderboardRefresh>()
                .AddHostedService<UsernameBackfill>()
                .AddHttpClient("Default")
                .AddStandardResilienceHandler();
            services.AddHttpClient();

            services.Replace(ServiceDescriptor.Singleton<IClientErrorHandler, ClientErrors>());
            services.AddTimedTransport();

            return services;
        }
    }

    /// <summary>The gateway events the bot handles: guilds, bans, invites, messages, reactions, members and DMs.</summary>
    private const DiscordIntents Intents =
        DiscordIntents.Guilds
        | DiscordIntents.GuildModeration
        | DiscordIntents.GuildInvites
        | DiscordIntents.GuildMessages
        | DiscordIntents.GuildMessageReactions
        | DiscordIntents.GuildMembers
        | DiscordIntents.MessageContents
        | DiscordIntents.DirectMessages;

    /// <summary>How long a message stays in DSharpPlus's message cache after it was last read.</summary>
    private static readonly TimeSpan MessageCacheSliding = TimeSpan.FromMinutes(5);

    /// <summary>The longest a message stays in DSharpPlus's message cache.</summary>
    private static readonly TimeSpan MessageCacheAbsolute = TimeSpan.FromHours(1);

    /// <summary>The pool's largest size when the connection string leaves it at Npgsql's default.</summary>
    internal const int MaxPoolSize = 10;

    /// <summary>How many statements each connection prepares when the connection string leaves it unset.</summary>
    internal const int MaxAutoPrepare = 50;

    /// <summary>How many runs make a statement worth preparing, with <see cref="MaxAutoPrepare" />.</summary>
    internal const int AutoPrepareMinUsages = 2;

    /// <summary>
    ///     The one data source, named <c>grimoire</c>. Connections aren't reset when returned to the pool. The pool
    ///     holds at most <see cref="MaxPoolSize" /> and statements are prepared automatically, each unless the
    ///     connection string sets its own value.
    /// </summary>
    internal static NpgsqlDataSource DataSource(string connectionString)
    {
        var builder = new NpgsqlDataSourceBuilder(connectionString) { Name = "grimoire" };
        var settings = builder.ConnectionStringBuilder;
        var defaults = new NpgsqlConnectionStringBuilder();
        settings.NoResetOnClose = true;
        if (settings.MaxPoolSize == defaults.MaxPoolSize)
            settings.MaxPoolSize = MaxPoolSize;
        if (settings.MaxAutoPrepare == defaults.MaxAutoPrepare)
        {
            settings.MaxAutoPrepare = MaxAutoPrepare;
            settings.AutoPrepareMinUsages = AutoPrepareMinUsages;
        }
        return builder.Build();
    }
}
