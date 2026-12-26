// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DSharpPlus;
using DSharpPlus.Clients;
using DSharpPlus.Commands;
using DSharpPlus.Entities;
using DSharpPlus.Net;
using DSharpPlus.Net.Gateway;
using Grimoire.Features.Leveling.Leaderboard;
using Grimoire.Features.Logging.Retention;
using Grimoire.Features.Logging.UserLogging;
using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Features.Shared.Commands;
using Grimoire.Features.Shared.Gateway;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Features.Shared.GuildStatus;
using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Workers;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using Module = Grimoire.Settings.Enums.Module;

namespace Grimoire.IntegrationTests;

/// <summary>
///     The real Grimoire host, built by <c>AddGrimoire</c> exactly as in production, with only the two ends of the
///     Discord connection replaced: the gateway websocket and the REST HTTP handler. Everything in between runs for
///     real, including command routing, context checks, settings and their cache, EF Core, and the Postgres
///     database from <see cref="GrimoireCoreFactory" />.
/// </summary>
public sealed class GrimoireTestBot : IAsyncDisposable
{
    /// <summary>Added to the second guild's ids. Users are shared between the guilds.</summary>
    public const ulong SecondGuildIdOffset = 1_000_000;

    private const int ButtonComponentType = 2;
    private const int StringSelectComponentType = 3;
    private const int RoleSelectComponentType = 6;
    private const int MentionableSelectComponentType = 7;
    private const int ChannelSelectComponentType = 8;
    private const int TextDisplayComponentType = 10;
    private const int TextInputComponentType = 4;
    private const int LabelComponentType = 18;
    private const int MessageComponentInteractionType = 3;
    private const int ModalSubmitInteractionType = 5;
    private static readonly TimeSpan _startupTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    ///     Timer-driven background services, which the test host leaves out: a test sees only the work its own events
    ///     cause. A test for one of them can start it explicitly from <see cref="Services" />.
    /// </summary>
    private static readonly Type[] _scheduledServices =
    [
        typeof(GatewayWatchdog),
        typeof(WarningReports),
        typeof(LogRetention),
        typeof(LockProcessor),
        typeof(MuteProcessor),
        typeof(LeaderboardRefresh),
        typeof(GuildStatusRotation),
        typeof(UsernameBackfill),
        typeof(SettingsScanService),
        typeof(StrandedItemsService),
    ];

    private static readonly TimeSpan _settleTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _settlePoll = TimeSpan.FromMilliseconds(2);

    private static readonly ModerationDuration _anHour = ModerationDuration
        .From(DurationType.Hours, 1)
        .ShouldSucceed();
    private readonly Dictionary<Type, object> _backgroundServices = [];
    private readonly TrackingEventDispatcher _events;
    private readonly GuildLog _guildLog;

    private readonly IHost _host;
    private readonly ConcurrentDictionary<Activity, byte> _openSpans = new();
    private readonly ActivityListener _spans;
    private readonly List<IHostedService> _startedServices = [];
    private int _interactionCount;
    private long _snowflakeCount;

    private GrimoireTestBot(
        IHost host,
        FakeGuild guild,
        FakeGatewayTransport gateway,
        FakeDiscordRest rest,
        TestLogSink logs
    )
    {
        this._host = host;
        this.Guild = guild;
        this.Gateway = gateway;
        this.Rest = rest;
        this.Logs = logs;
        this._events = host.Services.GetRequiredService<TrackingEventDispatcher>();
        this._guildLog = host.Services.GetRequiredService<GuildLog>();
        var source = host.Services.GetRequiredService<ActivitySource>();
        this._spans = new ActivityListener
        {
            ShouldListenTo = candidate => ReferenceEquals(candidate, source),
            Sample = (ref _) => ActivitySamplingResult.None,
            ActivityStarted = activity =>
            {
                if (activity.Parent is null)
                    this._openSpans.TryAdd(activity, 0);
            },
            ActivityStopped = activity => this._openSpans.TryRemove(activity, out _),
        };
        ActivitySource.AddActivityListener(this._spans);
    }

    public FakeGuild Guild { get; }

    /// <summary>A second guild with its own channels and roles and the same users, when the test asked for one.</summary>
    public FakeGuild? SecondGuild { get; private init; }

    public FakeGatewayTransport Gateway { get; }
    public FakeDiscordRest Rest { get; }
    public TestLogSink Logs { get; }

    /// <summary>Image downloads the bot made, for avatars and attachments in log embeds.</summary>
    public FakeCdn Cdn { get; private init; } = null!;

    public IServiceProvider Services => this._host.Services;

    private bool IsBusy =>
        !this._openSpans.IsEmpty || this._guildLog.PendingCount > 0 || this.Rest.InFlight > 0;

    /// <summary>The host's live settings capability, whose cache the bot reads.</summary>
    public ISettingsIO Settings => this.Services.GetRequiredService<ISettingsIO>();

    public async ValueTask DisposeAsync()
    {
        using var stopping = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        foreach (var service in this._startedServices)
            await service.StopAsync(stopping.Token);
        await this._host.StopAsync(stopping.Token);
        this._host.Dispose();
        this._spans.Dispose();
    }

    /// <summary>The guild a channel belongs to, so helpers given a second-guild channel act in that guild.</summary>
    public FakeGuild GuildOf(FakeChannel channel) =>
        this.SecondGuild is { } second
        && (second.Channels.Contains(channel) || second.Threads.Contains(channel))
            ? second
            : this.Guild;

    /// <param name="database">The shared Postgres fixture. Reset it before starting a bot.</param>
    /// <param name="configureGuild">Changes the fake guild before the bot connects, such as narrower bot permissions.</param>
    /// <param name="unregisteredCommands">
    ///     Command classes that production does not register, added only to this test bot.
    /// </param>
    public static async Task<GrimoireTestBot> StartAsync(
        GrimoireCoreFactory database,
        Action<FakeGuild>? configureGuild = null,
        IReadOnlyList<Type>? unregisteredCommands = null,
        Action<HostApplicationBuilder>? configureHost = null,
        bool secondGuild = false,
        string? connectionString = null
    )
    {
        var guild = new FakeGuild();
        configureGuild?.Invoke(guild);
        var second = secondGuild ? new FakeGuild(SecondGuildIdOffset) : null;

        var gateway = new FakeGatewayTransport(guild, second);
        var rest = new FakeDiscordRest(guild) { SecondGuild = second };
        var logs = new TestLogSink();

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["token"] = "fake.discord.token",
                ["ConnectionStrings:Grimoire"] = connectionString ?? database.ConnectionString,
                ["pluralkitApiEndpoint"] = "http://pluralkit.fake.invalid/",
                ["pluralkitUserAgent"] = "Grimoire.Tests",
                ["validImageExtensions"] = ".jpg,.jpeg,.png,.webp,.gif",
            }
        );

        builder.Services.AddGrimoire(builder.Configuration);
        if (connectionString is null)
            builder.Services.Replace(ServiceDescriptor.Singleton(database.DataSource));
        configureHost?.Invoke(builder);

        builder.Services.Replace(ServiceDescriptor.Singleton<ITransportService>(gateway));
        builder.Services.AddTimedTransport();
        builder
            .Services.AddHttpClient("DSharpPlus.Rest.HttpClient")
            .ConfigurePrimaryHttpMessageHandler(() => rest);
        var cdn = new FakeCdn();
        builder.Services.AddHttpClient("Default").ConfigurePrimaryHttpMessageHandler(() => cdn);

        builder.Services.Configure<RestClientOptions>(options =>
            options.MaximumConcurrentRestRequests = 1_000
        );
        builder.Services.Configure<DiscordConfiguration>(options =>
            options.LogUnknownEvents = false
        );
        builder.Services.AddSingleton<TrackingEventDispatcher>();
        builder.Services.Replace(
            ServiceDescriptor.Singleton<IEventDispatcher>(provider =>
                provider.GetRequiredService<TrackingEventDispatcher>()
            )
        );

        builder.Services.RemoveAll<ILoggerFactory>();
        builder.Services.AddSerilog(
            logger =>
                logger
                    .MinimumLevel.Debug()
                    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
                    .MinimumLevel.Override("System.Net.Http", LogEventLevel.Warning)
                    .WriteTo.Sink(logs)
                    .WriteTo.Sink(new TestOutputSink()),
            true
        );

        foreach (
            var scheduled in builder
                .Services.Where(descriptor =>
                    descriptor.ServiceType == typeof(IHostedService)
                    && _scheduledServices.Contains(descriptor.ImplementationType)
                )
                .ToArray()
        )
            builder.Services.Remove(scheduled);

        var host = builder.Build();
        var bot = new GrimoireTestBot(host, guild, gateway, rest, logs)
        {
            Cdn = cdn,
            SecondGuild = second,
        };
        rest.Dispatch = gateway.Dispatch;
        if (unregisteredCommands is { Count: > 0 })
            host.Services.GetRequiredService<CommandsExtension>().AddCommands(unregisteredCommands);

        try
        {
            using var starting = new CancellationTokenSource(_startupTimeout);
            await host.StartAsync(starting.Token);
            await bot.WaitUntilReadyAsync();
        }
        catch
        {
            await bot.DisposeAsync();
            throw;
        }

        return bot;
    }

    /// <summary>
    ///     Ready means slash commands are mapped, which it learns from the line DSharpPlus logs once the mapping is
    ///     built, and each guild is cached with all its members and with channels that can reach their guild.
    /// </summary>
    private async Task WaitUntilReadyAsync()
    {
        await this.Logs.WaitForAsync(
            logEvent =>
                logEvent.MessageTemplate.Text.Contains(
                    "top-level slash commands",
                    StringComparison.Ordinal
                ),
            _startupTimeout
        );

        var client = this.Services.GetRequiredService<DiscordClient>();
        using var timeout = new CancellationTokenSource(_startupTimeout);
        while (
            !IsCached(client, this.Guild)
            || (this.SecondGuild is { } second && !IsCached(client, second))
        )
            await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
    }

    /// <summary>
    ///     Whether the guild is cached with every member the fake sent, and every cached channel's
    ///     <see cref="DiscordChannel.Guild" /> answers, which it doesn't, throwing, until the channel has its client.
    /// </summary>
    private static bool IsCached(DiscordClient client, FakeGuild fake)
    {
        try
        {
            return client.Guilds.TryGetValue(fake.Id, out var guild)
                && guild.Members.Count >= fake.Members.Count
                && guild.Channels.Values.All(channel => channel.Guild is not null);
        }
        catch (NullReferenceException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Waits until the bot has finished everything the test has caused so far: every gateway event sent before the
    ///     call is dispatched and its handlers have finished, no span of this host is open, the guild log queue is
    ///     empty and no REST request is being answered. Work that causes more events is followed until a whole pass
    ///     finds nothing running. A test asserts that something didn't happen right after this.
    /// </summary>
    public async Task SettleAsync()
    {
        using var deadline = new CancellationTokenSource(_settleTimeout);
        try
        {
            while (!await this.SettlePassAsync(deadline.Token)) { }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"The bot was still busy after {_settleTimeout.TotalSeconds:0} s: {this._events.Running.Length} event runs, "
                    + $"{this._openSpans.Count} spans ({string.Join(", ", this._openSpans.Keys.Select(span => span.DisplayName))}), "
                    + $"{this._guildLog.PendingCount} pending logs, {this.Rest.InFlight} REST requests."
            );
        }
    }

    /// <returns>Whether the pass found nothing running from start to end.</returns>
    private async Task<bool> SettlePassAsync(CancellationToken cancellationToken)
    {
        var busyBefore = this.IsBusy;
        var (id, dispatched) = this._events.NewMarker();
        this.Gateway.Dispatch(TrackingEventDispatcher.MarkerEvent, new JsonObject { ["id"] = id });
        await dispatched.WaitAsync(cancellationToken);

        var running = this._events.Running;
        await Task.WhenAll(running).WaitAsync(cancellationToken);
        var busyAfter = this.IsBusy;
        while (this.IsBusy)
            await Task.Delay(_settlePoll, cancellationToken);

        return !busyBefore && running.Length == 0 && !busyAfter;
    }

    /// <summary>Whether the bot sent a matching REST request, asked once it has settled.</summary>
    public async Task<bool> SentAfterSettlingAsync(Func<RecordedRequest, bool> match)
    {
        await this.SettleAsync();
        return this.Rest.Requests.Any(match);
    }

    /// <summary>Reads once the bot has settled, for an assertion that something didn't happen.</summary>
    public async Task<T> AfterSettlingAsync<T>(Func<Task<T>> read)
    {
        await this.SettleAsync();
        return await read();
    }

    /// <summary>Turns on a module and points its log channel at the guild's mod-log channel.</summary>
    public async Task ConfigureModerationAsync(FakeGuild? guild = null)
    {
        guild ??= this.Guild;
        await this.SetModuleAsync(Module.Moderation, true, guild);
        await this.SetLogChannelAsync(GuildLogType.Moderation, guild.ModLog, guild);
    }

    /// <summary>Points a guild log at <paramref name="channel" />, or turns it off when null, as the guild's owner.</summary>
    public Task SetLogChannelAsync(
        GuildLogType type,
        FakeChannel? channel,
        FakeGuild? guild = null
    ) =>
        this.Settings.SetLogChannelAsync(
            type,
            new GuildId((guild ?? this.Guild).Id),
            new ModeratorId((guild ?? this.Guild).Owner.Id),
            channel is null ? null : new ChannelId(channel.Id)
        );

    /// <summary>The id of the channel a guild log posts in, or null while the log is off.</summary>
    public async Task<ulong?> LogChannelOfAsync(GuildLogType type, FakeGuild? guild = null) =>
        (await this.Settings.LogChannelAsync(type, new GuildId((guild ?? this.Guild).Id))).Match(
            channel => (ulong?)channel.Value,
            () => null
        );

    /// <summary>Points a guild log at the channel with this id, or turns it off when null, as the guild's owner.</summary>
    public Task SetLogChannelIdAsync(
        GuildLogType type,
        ulong? channelId,
        FakeGuild? guild = null
    ) =>
        this.Settings.SetLogChannelAsync(
            type,
            new GuildId((guild ?? this.Guild).Id),
            new ModeratorId((guild ?? this.Guild).Owner.Id),
            channelId is { } id ? new ChannelId(id) : null
        );

    /// <summary>Changes a guild's settings document as its owner, through the bot's cache.</summary>
    public async Task UpdateSettingAsync<T>(Func<T, T> change, FakeGuild? guild = null)
        where T : class, ISettingsDocument<T> =>
        (
            await this.Settings.Update(
                new GuildId((guild ?? this.Guild).Id),
                new ModeratorId((guild ?? this.Guild).Owner.Id),
                change
            )
        ).ShouldBeSetOrUnchanged();

    /// <summary>A guild's settings document, through the bot's cache.</summary>
    public Task<T> ReadSettingAsync<T>(FakeGuild? guild = null)
        where T : class, ISettingsDocument<T> =>
        this.Settings.ReadAsync<T>(new GuildId((guild ?? this.Guild).Id));

    /// <summary>Sets the server's mute role, or turns it off with <c>null</c>.</summary>
    public Task SetMuteRoleAsync(ulong? role, FakeGuild? guild = null) =>
        this.UpdateSettingAsync<ModerationConfig>(
            moderation => moderation with { MuteRole = role is { } id ? new RoleId(id) : null },
            guild
        );

    /// <summary>Sets the user command channel.</summary>
    public Task SetUserCommandChannelAsync(FakeChannel channel) =>
        this.UpdateSettingAsync<GeneralConfig>(general =>
            general with
            {
                UserCommandChannel = new ChannelId(channel.Id),
            }
        );

    /// <summary>The user command channel, if one is set.</summary>
    public async Task<ChannelId?> UserCommandChannelAsync() =>
        (await this.ReadSettingAsync<GeneralConfig>()).UserCommandChannel;

    /// <summary>The server's mute role, if one is set.</summary>
    public async Task<RoleId?> MuteRoleAsync() =>
        (await this.ReadSettingAsync<ModerationConfig>()).MuteRole;

    public bool IsModLogPost(RecordedRequest request) =>
        request.Method == HttpMethod.Post
        && request.Path == $"channels/{this.Guild.ModLog.Id}/messages";

    /// <summary>Waits for a mod-log post whose first embed matches, and returns that embed.</summary>
    public async Task<JsonNode> WaitForModLogEmbedAsync(Func<JsonNode, bool> match) =>
        (
            await this.Rest.WaitForRequestAsync(request =>
                this.IsModLogPost(request)
                && request.Json?["embeds"]?[0] is { } embed
                && match(embed)
            )
        ).Json!["embeds"]![0]!;

    public bool IsLevelLogPost(RecordedRequest request) =>
        request.Method == HttpMethod.Post
        && request.Path == $"channels/{this.Guild.LevelLog.Id}/messages";

    /// <summary>Waits for a leveling-log post whose first embed matches, and returns that embed.</summary>
    public async Task<JsonNode> WaitForLevelLogEmbedAsync(Func<JsonNode, bool> match) =>
        (
            await this.Rest.WaitForRequestAsync(request =>
                this.IsLevelLogPost(request)
                && request.Json?["embeds"]?[0] is { } embed
                && match(embed)
            )
        ).Json!["embeds"]![0]!;

    /// <summary>Runs <c>/Log</c> <paramref name="group" /> with <paramref name="subcommand" />, as the guild's admin.</summary>
    public Task<FakeReply> LogCommandAsync(string group, SlashOption subcommand) =>
        this.RunSlashCommandAndWaitAsync(
            "log",
            this.Guild.Admin,
            SlashOption.Group(group, subcommand)
        );

    /// <summary><c>/Log</c> <paramref name="group" /> <c>Set</c>: the setting, the option, and the channel when given.</summary>
    public Task<FakeReply> SetLogAsync<TSetting>(
        string group,
        TSetting setting,
        ChannelOption option,
        FakeChannel? channel = null
    )
        where TSetting : struct, Enum =>
        this.LogCommandAsync(
            group,
            SlashOption.Subcommand(
                "set",
                [
                    SlashOption.Enum("setting", setting),
                    SlashOption.Enum("option", option),
                    .. channel is null
                        ? Array.Empty<SlashOption>()
                        : [SlashOption.Channel("value", channel)],
                ]
            )
        );

    /// <summary>
    ///     Waits for a message posted in <paramref name="channel" />, containing <paramref name="containing" /> when
    ///     given, and returns its body.
    /// </summary>
    public async Task<JsonNode> WaitForPostAsync(FakeChannel channel, string? containing = null) =>
        (
            await this.Rest.WaitForRequestAsync(request =>
                request.Method == HttpMethod.Post
                && request.Path == $"channels/{channel.Id}/messages"
                && (
                    containing is null
                    || request.Body?.Contains(containing, StringComparison.Ordinal) == true
                )
            )
        ).Json!;

    /// <summary>Whether a request posts a message containing the text, in the channel or, with none given, in any channel.</summary>
    public static Func<RecordedRequest, bool> IsPost(FakeChannel? channel, string containing) =>
        request =>
            request.Method == HttpMethod.Post
            && (
                channel is null
                    ? request.Path.StartsWith("channels/", StringComparison.Ordinal)
                    : request.Path == $"channels/{channel.Id}/messages"
            )
            && request.Body?.Contains(containing, StringComparison.Ordinal) == true;

    /// <summary>Runs a slash command and waits for the reply the invoking member sees.</summary>
    public Task<FakeReply> RunSlashCommandAndWaitAsync(
        string commandName,
        FakeUser invoker,
        params SlashOption[] options
    ) => FakeReply.WaitForAsync(this.Rest, this.RunSlashCommand(commandName, invoker, options));

    public Task<FakeReply> RunSlashCommandAndWaitAsync(
        FakeChannel channel,
        string commandName,
        FakeUser invoker,
        params SlashOption[] options
    ) =>
        FakeReply.WaitForAsync(
            this.Rest,
            this.RunSlashCommand(channel, commandName, invoker, options)
        );

    /// <summary>
    ///     Runs one supervised tick of an <see cref="EffectBackgroundService" /> now, as its schedule would: failures
    ///     are reported and absorbed. The same instance is reused, so item backoff carries over between ticks.
    /// </summary>
    public Task RunEffectTickAsync<T>()
        where T : EffectBackgroundService =>
        (
            (T)(
                this._backgroundServices.TryGetValue(typeof(T), out var existing)
                    ? existing
                    : this._backgroundServices[typeof(T)] = ActivatorUtilities.CreateInstance<T>(
                        this.Services
                    )
            )
        ).RunTickAsync(CancellationToken.None);

    /// <summary>
    ///     Starts a background service that the test host leaves out, on its real timer. Its first tick comes after
    ///     a random delay of up to one period plus one period, so allow about twice its interval. It stops with the bot.
    /// </summary>
    public async Task StartBackgroundServiceAsync<T>()
        where T : BackgroundService
    {
        var service = this.BackgroundService<T>();
        await service.StartAsync(CancellationToken.None);
        this._startedServices.Add(service);
    }

    /// <summary>The member's mute in force, read with the production statement.</summary>
    public async Task<Option<Mute>> MuteInForceAsync(GuildId guild, UserId user) =>
        (
            await this.RunEffectAsync(
                Db<GrimoireRuntime>.QueryOptional<MuteSql.MuteRecord>(MuteSql.InForce(guild, user))
            )
        ).Map(row => row.ToMute());

    /// <summary>
    ///     A test's setup: an hour's Active mute by <paramref name="by" />, recorded with the production statements (the
    ///     sin and a Pending mute in one transaction, then Active), without touching the role.
    /// </summary>
    public async Task<Mute> SeedActiveMuteAsync(
        GuildId guild,
        UserId user,
        ModeratorId by,
        RoleId role
    )
    {
        var now = DateTimeOffset.UtcNow;
        var moderator = new ModerationActor.Moderator(by);
        var mute = await this.RunEffectAsync(
            Db<GrimoireRuntime>.Transaction(
                MuteSql.Record(
                    NewSin.Mute(moderator, user, guild, now, Option<ModerationReason>.None),
                    new MuteOrder(guild, user, moderator, now, _anHour, role),
                    by
                )
            )
        );
        await this.RunEffectAsync(
            Db<GrimoireRuntime>.Execute(MuteSql.Activate(mute.Sin, mute.SetAt))
        );
        return mute;
    }

    /// <summary>Ends the member's mute in force as <c>/Unmute</c> would, without touching the role.</summary>
    public Task EndMuteAsync(GuildId guild, UserId user, ModeratorId by) =>
        this.RunEffectAsync(
            Db<GrimoireRuntime>.Execute(MuteSql.Remove(guild, user, by, DateTimeOffset.UtcNow))
        );

    /// <summary>
    ///     Saves a version of a custom command as the editor's Save does, by <paramref name="by" /> (the admin when
    ///     null), now or at <paramref name="at" />, whatever is newest; then the catalog forgets the server, as after
    ///     any write.
    /// </summary>
    public async Task LearnCommandAsync(
        string name,
        string content,
        bool embed = false,
        string? colour = null,
        IEnumerable<ulong>? allow = null,
        IEnumerable<ulong>? deny = null,
        FakeUser? by = null,
        FakeGuild? guild = null,
        DateTimeOffset? at = null
    )
    {
        var server = new GuildId((guild ?? this.Guild).Id);
        var command = new LearnedCommand(
            CustomCommandName.Create(name).ShouldSucceed(),
            embed
                ? new CommandFormat.Embed(
                    Prelude
                        .Optional(colour)
                        .Map(value => CustomCommandEmbedColor.Create(value).ShouldSucceed())
                )
                : CommandFormat.PlainText,
            CustomCommandContent
                .Create(content, embed ? ContentLimit.Embed : ContentLimit.Plain)
                .ShouldSucceed(),
            new CommandAccess(
                Prelude.toHashSet((allow ?? []).Select(id => new RoleId(id))),
                Prelude.toHashSet((deny ?? []).Select(id => new RoleId(id)))
            ),
            new ModerationActor.Moderator(new ModeratorId((by ?? (guild ?? this.Guild).Admin).Id)),
            Microseconds(at ?? DateTimeOffset.UtcNow)
        );
        (
            await this.RunEffectAsync(
                Db<GrimoireRuntime>.WriteReturning<CustomCommandSql.Saving>(
                    CustomCommandSql.Save(server, command, SaveBasis.Anything)
                )
            )
        ).Saved.ShouldBeTrue();
        await this.RunEffectAsync(CommandCatalog<GrimoireRuntime>.Forget(server));
    }

    private static DateTimeOffset Microseconds(DateTimeOffset at) =>
        new(at.UtcTicks - (at.UtcTicks % 10), TimeSpan.Zero);

    /// <summary>Runs an effect against the host's live runtime.</summary>
    public async Task<A> RunEffectAsync<A>(Eff<GrimoireRuntime, A> effect)
    {
        using var linked = LinkedEnvIO.To(CancellationToken.None);
        return (
            await effect.RunAsync(
                new GrimoireRuntime(this.Services.GetRequiredService<GrimoireEnv>()),
                linked.Env
            )
        ).ShouldSucceed();
    }

    private T BackgroundService<T>()
        where T : BackgroundService =>
        (T)(
            this._backgroundServices.TryGetValue(typeof(T), out var existing)
                ? existing
                : this._backgroundServices[typeof(T)] = ActivatorUtilities.CreateInstance<T>(
                    this.Services
                )
        );

    /// <summary>A moderator deletes a channel or thread, and the gateway tells the bot.</summary>
    public void DeleteChannel(FakeChannel channel)
    {
        var json = this.Guild.ChannelJson(channel);
        this.Guild.DeleteChannel(channel);
        this.Gateway.Dispatch(channel.IsThread ? "THREAD_DELETE" : "CHANNEL_DELETE", json);
    }

    /// <summary>
    ///     Deletes a channel while <paramref name="module" /> is off, then turns it back on: the cleanup on delete leaves
    ///     that module's settings naming the channel, as after a deletion the bot missed.
    /// </summary>
    public async Task DeleteChannelWhileOffAsync(FakeChannel channel, Module module)
    {
        await this.SetModuleAsync(module, false);
        this.DeleteChannel(channel);
        await this.SettleAsync();
        await this.SetModuleAsync(module, true);
    }

    /// <summary>
    ///     The bot is kicked from a guild, or the guild is deleted, and the gateway sends <c>GUILD_DELETE</c> without
    ///     <c>unavailable</c>, which is how Discord tells a removal from an outage. Sending <c>GUILD_CREATE</c> again
    ///     afterwards adds the bot back.
    /// </summary>
    public void BotLeavesGuild(FakeGuild guild) =>
        this.Gateway.Dispatch(
            "GUILD_DELETE",
            new JsonObject { ["id"] = FakeUser.Snowflake(guild.Id) }
        );

    /// <summary>The member leaves the guild, and the gateway tells the bot.</summary>
    public void MemberLeaves(FakeUser user)
    {
        this.Guild.Depart(user);
        this.Gateway.Dispatch(
            "GUILD_MEMBER_REMOVE",
            new JsonObject
            {
                ["guild_id"] = FakeUser.Snowflake(this.Guild.Id),
                ["user"] = user.ToJson(),
            }
        );
    }

    /// <summary>
    ///     A member joins with an invite. Its use count goes up, and a single-use invite is used up and disappears,
    ///     as on Discord.
    /// </summary>
    public void MemberJoinsWithInvite(FakeUser user, FakeInvite invite)
    {
        invite.Uses++;
        if (invite.MaxUses > 0 && invite.Uses >= invite.MaxUses)
            this.Guild.Invites.Remove(invite);
        this.MemberJoins(user);
    }

    /// <summary>The member joins again with no roles, and the gateway tells the bot.</summary>
    public void MemberJoins(FakeUser user)
    {
        this.Guild.Return(user);
        var member = FakeGuild.MemberJson(this.Guild.GetMember(user));
        member["guild_id"] = FakeUser.Snowflake(this.Guild.Id);
        member["joined_at"] = DateTimeOffset.UtcNow.ToString("O");
        this.Gateway.Dispatch("GUILD_MEMBER_ADD", member);
    }

    /// <summary>
    ///     A member changes their nickname, username or avatar, and the gateway sends <c>GUILD_MEMBER_UPDATE</c>. Pass
    ///     only what changes. A nickname of "" clears it. <paramref name="guildAvatarHash" /> is the avatar set for this
    ///     server only, which shows here instead of the global one.
    /// </summary>
    public void UpdateProfile(
        FakeUser user,
        string? nickname = null,
        string? username = null,
        string? avatarHash = null,
        string? guildAvatarHash = null
    )
    {
        var member = FakeGuild.MemberJson(this.Guild.GetMember(user));
        member["guild_id"] = FakeUser.Snowflake(this.Guild.Id);
        if (nickname is not null)
            member["nick"] = nickname.Length == 0 ? null : nickname;
        if (guildAvatarHash is not null)
            member["avatar"] = guildAvatarHash;
        var userJson = member["user"]!.AsObject();
        if (username is not null)
        {
            userJson["username"] = username;
            userJson["global_name"] = username;
        }

        if (avatarHash is not null)
            userJson["avatar"] = avatarHash;
        this.Gateway.Dispatch("GUILD_MEMBER_UPDATE", member);
    }

    /// <summary>A moderator changes a member's roles by hand, and the gateway tells the bot.</summary>
    public void SetRolesByHand(FakeUser user, params ulong[] roleIds)
    {
        this.Guild.SetRoles(user, roleIds);
        var member = FakeGuild.MemberJson(this.Guild.GetMember(user));
        member["guild_id"] = FakeUser.Snowflake(this.Guild.Id);
        this.Gateway.Dispatch("GUILD_MEMBER_UPDATE", member);
    }

    /// <summary>
    ///     Takes a member out of DSharpPlus's member cache for the guild, as if it had never been cached. The fake
    ///     REST still knows them, so a cache-first lookup asks it.
    /// </summary>
    public void EvictCachedMember(FakeUser user) =>
        (
            (ConcurrentDictionary<ulong, DiscordMember>)
                this.Services.GetRequiredService<DiscordClient>().Guilds[this.Guild.Id].Members
        )
            .TryRemove(user.Id, out _)
            .ShouldBeTrue();

    /// <summary>A moderator bans someone from Discord's own client, not through the bot.</summary>
    public void BanFromClient(FakeUser moderator, FakeUser target, string? reason = null)
    {
        this.Rest.RememberUser(target);
        this.Rest.ApplyBan(moderator, target.Id, reason);
    }

    /// <summary>A moderator lifts a ban from Discord's own client.</summary>
    public void UnbanFromClient(FakeUser moderator, FakeUser target) =>
        this.Rest.ApplyUnban(moderator, target.Id);

    /// <summary>
    ///     Records a thread lock the way <c>/Lock</c> does: the production record, which puts it in the
    ///     index, without going through the command. The duration is in whole minutes.
    /// </summary>
    public Task LockThreadAsync(FakeChannel thread, TimeSpan duration) =>
        this.RunEffectAsync(
            LockActions<GrimoireRuntime>.Record(
                new NewThreadLock(
                    new LockOrder(
                        new GuildId(this.Guild.Id),
                        new ChannelId(thread.Id),
                        new ModeratorId(this.Guild.Moderator.Id),
                        DateTimeOffset.UtcNow,
                        ModerationDuration
                            .From(DurationType.Minutes, (int)duration.TotalMinutes)
                            .ShouldSucceed(),
                        Option<ModerationReason>.None
                    )
                )
            )
        );

    /// <summary>Ends the thread's lock as <c>/Unlock</c> does: Removed, and out of the index.</summary>
    public Task UnlockThreadAsync(FakeChannel thread) =>
        this.RunEffectAsync(
            Db<GrimoireRuntime>
                .Execute(
                    LockSql.RemoveThread(
                        new GuildId(this.Guild.Id),
                        new ChannelId(thread.Id),
                        new ModeratorId(this.Guild.Moderator.Id),
                        Option<ModerationReason>.None,
                        DateTimeOffset.UtcNow
                    )
                )
                .Bind(_ =>
                    ThreadLocks<GrimoireRuntime>.Remove(
                        new GuildId(this.Guild.Id),
                        new ChannelId(thread.Id)
                    )
                )
        );

    public Task SetModuleAsync(Module module, bool enabled, FakeGuild? guild = null) =>
        this.UpdateSettingAsync<ModuleStates>(
            modules => modules.With(Enum.Parse<ToggleableModule>(module.ToString()), enabled),
            guild
        );

    /// <summary>Turns on the message log, which logs every channel unless an override says otherwise.</summary>
    public Task ConfigureMessageLogAsync() => this.SetModuleAsync(Module.MessageLog, true);

    /// <summary>
    ///     Sends a <c>MESSAGE_CREATE</c> and returns the message id. Ids are minted from the current time.
    /// </summary>
    public ulong SendMessage(
        FakeUser author,
        FakeChannel channel,
        string content,
        params string[] attachmentFileNames
    )
    {
        var messageId = this.NextSnowflake();
        var message = this.MessageJson(messageId, author, channel, content, false);
        message["attachments"] = new JsonArray([
            .. attachmentFileNames
                .Select(fileName => (fileName, id: this.NextSnowflake()))
                .Select(attachment =>
                    (JsonNode)
                        new JsonObject
                        {
                            ["id"] = FakeUser.Snowflake(attachment.id),
                            ["filename"] = attachment.fileName,
                            ["size"] = 68,
                            ["url"] = AttachmentUrl(channel, attachment.id, attachment.fileName),
                            ["proxy_url"] = AttachmentUrl(
                                channel,
                                attachment.id,
                                attachment.fileName
                            ),
                        }
                ),
        ]);
        this.Gateway.Dispatch("MESSAGE_CREATE", message);
        return messageId;
    }

    /// <summary>
    ///     Sends a <c>MESSAGE_CREATE</c> of Discord's message type <paramref name="type" />, such as 6 for "pinned a
    ///     message" or 7 for a member joining: system messages that carry the member as author.
    /// </summary>
    public ulong SendSystemMessage(FakeUser author, FakeChannel channel, int type)
    {
        var messageId = this.NextSnowflake();
        var message = this.MessageJson(messageId, author, channel, string.Empty, false);
        message["type"] = type;
        this.Gateway.Dispatch("MESSAGE_CREATE", message);
        return messageId;
    }

    /// <summary>
    ///     Sends a <c>MESSAGE_CREATE</c> whose <c>mentions</c> array lists <paramref name="mentioned" />, as Discord
    ///     resolves user mentions for the bot.
    /// </summary>
    public ulong SendMessageMentioning(
        FakeUser author,
        FakeChannel channel,
        string content,
        params FakeUser[] mentioned
    )
    {
        var messageId = this.NextSnowflake();
        var message = this.MessageJson(messageId, author, channel, content, false);
        message["mentions"] = new JsonArray([.. mentioned.Select(user => (JsonNode)user.ToJson())]);
        this.Gateway.Dispatch("MESSAGE_CREATE", message);
        return messageId;
    }

    /// <summary>A CDN attachment URL in Discord's signed form, with the expiry and signature in the query string.</summary>
    public static string AttachmentUrl(FakeChannel channel, ulong attachmentId, string fileName) =>
        $"https://cdn.discordapp.com/attachments/{channel.Id}/{attachmentId}/{fileName}?ex=6a1b2c3d&is=6a19dabd&hm=0123456789abcdef";

    /// <summary>The author edits a message, and the gateway sends <c>MESSAGE_UPDATE</c> with the new content.</summary>
    public void EditMessage(
        ulong messageId,
        FakeUser author,
        FakeChannel channel,
        string newContent
    ) =>
        this.Gateway.Dispatch(
            "MESSAGE_UPDATE",
            this.MessageJson(messageId, author, channel, newContent, true)
        );

    /// <summary>A message is deleted, and the gateway sends <c>MESSAGE_DELETE</c>.</summary>
    public void DeleteMessage(ulong messageId, FakeChannel channel) =>
        this.Gateway.Dispatch(
            "MESSAGE_DELETE",
            new JsonObject
            {
                ["id"] = FakeUser.Snowflake(messageId),
                ["channel_id"] = FakeUser.Snowflake(channel.Id),
                ["guild_id"] = FakeUser.Snowflake(this.GuildOf(channel).Id),
            }
        );

    /// <summary>Several messages are deleted at once, and the gateway sends <c>MESSAGE_DELETE_BULK</c>.</summary>
    public void BulkDeleteMessages(FakeChannel channel, params ulong[] messageIds) =>
        this.Gateway.Dispatch(
            "MESSAGE_DELETE_BULK",
            new JsonObject
            {
                ["ids"] = new JsonArray([
                    .. messageIds.Select(id => (JsonNode)FakeUser.Snowflake(id)),
                ]),
                ["channel_id"] = FakeUser.Snowflake(channel.Id),
                ["guild_id"] = FakeUser.Snowflake(this.GuildOf(channel).Id),
            }
        );

    /// <summary>
    ///     The server's members the content mentions as <c>&lt;@id&gt;</c> or <c>&lt;@!id&gt;</c>, as Discord resolves
    ///     them.
    /// </summary>
    private static IEnumerable<FakeUser> MentionedUsers(FakeGuild guild, string content) =>
        Regex
            .Matches(content, @"<@!?(\d+)>")
            .Select(match => ulong.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))
            .Distinct()
            .SelectMany(id =>
                guild.Members.Where(member => member.User.Id == id).Select(member => member.User)
            );

    /// <summary>The role ids the content mentions as <c>&lt;@&amp;id&gt;</c>.</summary>
    private static IEnumerable<ulong> MentionedRoles(string content) =>
        Regex
            .Matches(content, @"<@&(\d+)>")
            .Select(match => ulong.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))
            .Distinct();

    private JsonObject MessageJson(
        ulong messageId,
        FakeUser author,
        FakeChannel channel,
        string content,
        bool edited
    )
    {
        var guild = this.GuildOf(channel);
        return new JsonObject
        {
            ["id"] = FakeUser.Snowflake(messageId),
            ["channel_id"] = FakeUser.Snowflake(channel.Id),
            ["guild_id"] = FakeUser.Snowflake(guild.Id),
            ["author"] = author.ToJson(),
            ["member"] = guild.Members.Any(member => member.User.Id == author.Id)
                ? FakeGuild.MemberJson(guild.GetMember(author), false)
                : null,
            ["webhook_id"] = guild.Members.Any(member => member.User.Id == author.Id)
                ? null
                : FakeUser.Snowflake(author.Id),
            ["content"] = content,
            ["timestamp"] = DateTimeOffset.UtcNow.ToString("O"),
            ["edited_timestamp"] = edited ? DateTimeOffset.UtcNow.ToString("O") : null,
            ["tts"] = false,
            ["mention_everyone"] = false,
            ["mentions"] = new JsonArray([
                .. MentionedUsers(guild, content).Select(user => (JsonNode)user.ToJson()),
            ]),
            ["mention_roles"] = new JsonArray([
                .. MentionedRoles(content).Select(id => (JsonNode)FakeUser.Snowflake(id)),
            ]),
            ["attachments"] = new JsonArray(),
            ["embeds"] = new JsonArray(),
            ["components"] = new JsonArray(),
            ["pinned"] = false,
            ["type"] = 0,
            ["flags"] = 0,
        };
    }

    public void AddReaction(FakeUser user, FakeChannel channel, ulong messageId, FakeEmoji emoji) =>
        this.Gateway.Dispatch(
            "MESSAGE_REACTION_ADD",
            new JsonObject
            {
                ["user_id"] = FakeUser.Snowflake(user.Id),
                ["channel_id"] = FakeUser.Snowflake(channel.Id),
                ["message_id"] = FakeUser.Snowflake(messageId),
                ["guild_id"] = FakeUser.Snowflake(this.Guild.Id),
                ["member"] = FakeGuild.MemberJson(this.Guild.GetMember(user)),
                ["emoji"] = emoji.ToJson(),
                ["burst"] = false,
                ["type"] = 0,
            }
        );

    public void RemoveReaction(
        FakeUser user,
        FakeChannel channel,
        ulong messageId,
        FakeEmoji emoji
    ) =>
        this.Gateway.Dispatch(
            "MESSAGE_REACTION_REMOVE",
            new JsonObject
            {
                ["user_id"] = FakeUser.Snowflake(user.Id),
                ["channel_id"] = FakeUser.Snowflake(channel.Id),
                ["message_id"] = FakeUser.Snowflake(messageId),
                ["guild_id"] = FakeUser.Snowflake(this.Guild.Id),
                ["emoji"] = emoji.ToJson(),
                ["burst"] = false,
                ["type"] = 0,
            }
        );

    /// <summary>A moderator removing one emoji from a message for everyone.</summary>
    public void RemoveEmoji(FakeChannel channel, ulong messageId, FakeEmoji emoji) =>
        this.Gateway.Dispatch(
            "MESSAGE_REACTION_REMOVE_EMOJI",
            new JsonObject
            {
                ["channel_id"] = FakeUser.Snowflake(channel.Id),
                ["message_id"] = FakeUser.Snowflake(messageId),
                ["guild_id"] = FakeUser.Snowflake(this.Guild.Id),
                ["emoji"] = emoji.ToJson(),
            }
        );

    public void RemoveAllReactions(FakeChannel channel, ulong messageId) =>
        this.Gateway.Dispatch(
            "MESSAGE_REACTION_REMOVE_ALL",
            new JsonObject
            {
                ["channel_id"] = FakeUser.Snowflake(channel.Id),
                ["message_id"] = FakeUser.Snowflake(messageId),
                ["guild_id"] = FakeUser.Snowflake(this.Guild.Id),
            }
        );

    public ulong NextSnowflake()
    {
        const long discordEpochMilliseconds = 1_420_070_400_000;
        var sinceEpoch = (ulong)(
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - discordEpochMilliseconds
        );
        return (sinceEpoch << 22)
            | (ulong)(Interlocked.Increment(ref this._snowflakeCount) & 0xFFF);
    }

    /// <summary>
    ///     Polls until the bot's write is visible. Returns the last value read, so the assertion that follows reports
    ///     what was actually there.
    /// </summary>
    public static async Task<T> EventuallyAsync<T>(
        Func<Task<T>> read,
        Func<T, bool> isDone,
        TimeSpan? timeout = null
    )
    {
        using var deadline = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        var value = await read();
        while (!isDone(value) && !deadline.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(25), CancellationToken.None);
            value = await read();
        }

        return value;
    }

    /// <summary>Sends an <c>INTERACTION_CREATE</c> for a slash command, as Discord does when a member runs it.</summary>
    public FakeInteraction RunSlashCommand(
        string commandName,
        FakeUser invoker,
        params SlashOption[] options
    ) => this.RunSlashCommand(this.Guild.General, commandName, invoker, options);

    /// <summary>Runs a slash command from <paramref name="channel" />, which is what "Current Channel" options use.</summary>
    public FakeInteraction RunSlashCommand(
        FakeChannel channel,
        string commandName,
        FakeUser invoker,
        params SlashOption[] options
    )
    {
        var guild = this.GuildOf(channel);
        var number = Interlocked.Increment(ref this._interactionCount);
        var interaction = new FakeInteraction(
            this.NextSnowflake(),
            $"fake-interaction-token-{number}"
        );
        var member = guild.GetMember(invoker);
        var memberJson = FakeGuild.MemberJson(member);
        memberJson["permissions"] = guild
            .ChannelPermissionsOf(invoker, channel)
            .ToString(CultureInfo.InvariantCulture);

        var resolvedUsers = new JsonObject();
        var resolvedMembers = new JsonObject();
        foreach (var user in options.SelectMany(option => option.ResolvedUsers()).Distinct())
        {
            this.Rest.RememberUser(user);
            resolvedUsers[FakeUser.Snowflake(user.Id)] = user.ToJson();
            if (guild.Members.FirstOrDefault(m => m.User.Id == user.Id) is { } resolvedMember)
                resolvedMembers[FakeUser.Snowflake(user.Id)] = FakeGuild.MemberJson(
                    resolvedMember,
                    false
                );
        }

        var resolvedRoles = new JsonObject();
        foreach (var roleId in options.SelectMany(option => option.ResolvedRoles()).Distinct())
            if (guild.RoleJsonOf(roleId) is { } role)
                resolvedRoles[FakeUser.Snowflake(roleId)] = role;

        var resolvedChannels = new JsonObject();
        foreach (
            var resolvedChannel in options
                .SelectMany(option => option.ResolvedChannels())
                .Distinct()
        )
            resolvedChannels[FakeUser.Snowflake(resolvedChannel.Id)] = guild.ChannelJson(
                resolvedChannel
            );

        this.Rest.RememberInteractionChannel(interaction.Token, channel.Id);
        this.Gateway.Dispatch(
            "INTERACTION_CREATE",
            new JsonObject
            {
                ["id"] = FakeUser.Snowflake(interaction.Id),
                ["application_id"] = FakeUser.Snowflake(guild.ApplicationId),
                ["type"] = 2,
                ["token"] = interaction.Token,
                ["version"] = 1,
                ["guild_id"] = FakeUser.Snowflake(guild.Id),
                ["channel_id"] = FakeUser.Snowflake(channel.Id),
                ["channel"] = guild.ChannelJson(channel),
                ["member"] = memberJson,
                ["app_permissions"] = guild
                    .ChannelPermissionsOf(guild.Bot, channel)
                    .ToString(CultureInfo.InvariantCulture),
                ["locale"] = "en-US",
                ["guild_locale"] = "en-US",
                ["entitlements"] = new JsonArray(),
                ["authorizing_integration_owners"] = new JsonObject
                {
                    ["0"] = FakeUser.Snowflake(guild.Id),
                },
                ["context"] = 0,
                ["data"] = new JsonObject
                {
                    ["id"] = FakeUser.Snowflake(this.Rest.GetCommandId(commandName)),
                    ["name"] = commandName.ToLowerInvariant(),
                    ["type"] = 1,
                    ["guild_id"] = FakeUser.Snowflake(guild.Id),
                    ["options"] = new JsonArray([
                        .. options.Select(option => (JsonNode)option.ToJson()),
                    ]),
                    ["resolved"] = new JsonObject
                    {
                        ["users"] = resolvedUsers,
                        ["members"] = resolvedMembers,
                        ["channels"] = resolvedChannels,
                        ["roles"] = resolvedRoles,
                    },
                },
            }
        );

        return interaction;
    }

    /// <summary>
    ///     The original response the member now sees for <paramref name="interaction" />, with its components, or
    ///     null before the bot answered or after the message was deleted.
    /// </summary>
    public JsonObject? ResponseMessageOf(FakeInteraction interaction) =>
        this.Rest.OriginalResponseOf(interaction.Token);

    /// <summary>The <c>custom_id</c> of every button and select on a message, in the order Discord shows them.</summary>
    public static IReadOnlyList<string> ComponentIds(JsonNode message) =>
        [
            .. (message["components"]?.AsArray() ?? [])
                .SelectMany(row => row?["components"]?.AsArray() ?? [])
                .Select(component => component?["custom_id"]?.GetValue<string>())
                .OfType<string>(),
        ];

    /// <summary><paramref name="user" /> clicks the button <paramref name="customId" /> on a bot message.</summary>
    public FakeInteraction ClickButton(FakeUser user, JsonObject message, string customId) =>
        this.UseComponent(user, message, customId, ButtonComponentType, null);

    /// <summary><paramref name="user" /> picks <paramref name="values" /> in the string select <paramref name="customId" />.</summary>
    public FakeInteraction ChooseInSelect(
        FakeUser user,
        JsonObject message,
        string customId,
        params string[] values
    ) => this.UseComponent(user, message, customId, StringSelectComponentType, values);

    /// <summary>
    ///     <paramref name="user" /> picks <paramref name="roles" /> in the role select <paramref name="customId" />; an
    ///     empty pick clears it.
    /// </summary>
    public FakeInteraction ChooseRoles(
        FakeUser user,
        JsonObject message,
        string customId,
        params ulong[] roles
    ) =>
        this.UseComponent(
            user,
            message,
            customId,
            RoleSelectComponentType,
            [.. roles.Select(FakeUser.Snowflake)],
            roles
        );

    /// <summary>
    ///     <paramref name="user" /> picks <paramref name="channels" /> in the channel select <paramref name="customId" />
    ///     .
    /// </summary>
    public FakeInteraction ChooseChannels(
        FakeUser user,
        JsonObject message,
        string customId,
        params FakeChannel[] channels
    ) =>
        this.UseComponent(
            user,
            message,
            customId,
            ChannelSelectComponentType,
            [.. channels.Select(channel => FakeUser.Snowflake(channel.Id))]
        );

    /// <summary>
    ///     <paramref name="user" /> picks <paramref name="users" /> and <paramref name="roles" /> in the mentionable
    ///     select <paramref name="customId" />; the roles are resolved as roles.
    /// </summary>
    public FakeInteraction ChooseMentionables(
        FakeUser user,
        JsonObject message,
        string customId,
        FakeUser[] users,
        params ulong[] roles
    ) =>
        this.UseComponent(
            user,
            message,
            customId,
            MentionableSelectComponentType,
            [
                .. roles.Select(FakeUser.Snowflake),
                .. users.Select(picked => FakeUser.Snowflake(picked.Id)),
            ],
            roles
        );

    /// <summary>Runs a slash command that opens an editor as <paramref name="user" />, and returns the editor.</summary>
    public Task<JsonObject> OpenEditorAsync(
        FakeUser user,
        string commandName,
        params SlashOption[] options
    ) => this.AnswerOfAsync(this.RunSlashCommand(commandName, user, options));

    /// <summary>Runs a slash command that opens an editor in <paramref name="channel" />, and returns the editor.</summary>
    public Task<JsonObject> OpenEditorAsync(
        FakeChannel channel,
        FakeUser user,
        string commandName,
        params SlashOption[] options
    ) => this.AnswerOfAsync(this.RunSlashCommand(channel, commandName, user, options));

    /// <summary>
    ///     <paramref name="admin" /> adds <paramref name="users" /> and <paramref name="roles" /> to the XP ignore list
    ///     through <c>/Ignore Edit</c>'s members tab, run in <paramref name="channel" /> (General by default).
    /// </summary>
    public async Task<JsonObject> IgnoreForXpAsync(
        FakeUser admin,
        FakeUser[] users,
        ulong[]? roles = null,
        FakeChannel? channel = null
    )
    {
        var editor = await this.OpenEditorAsync(
            channel ?? this.Guild.General,
            admin,
            "ignore",
            SlashOption.Subcommand("edit")
        );
        editor = await this.AnswerOfAsync(
            this.ClickButton(admin, editor, ComponentIdOf(editor, "xpm", "page"))
        );
        return await this.AnswerOfAsync(
            this.ChooseMentionables(
                admin,
                editor,
                ComponentIdOf(editor, "xpm", "add"),
                users,
                roles ?? []
            )
        );
    }

    /// <summary><paramref name="admin" /> sets an XP channel rule (never, always or clear) through <c>/Ignore Edit</c>.</summary>
    public async Task<JsonObject> XpChannelRuleAsync(
        FakeUser admin,
        string action,
        params FakeChannel[] channels
    )
    {
        var editor = await this.OpenEditorAsync(admin, "ignore", SlashOption.Subcommand("edit"));
        return await this.AnswerOfAsync(
            this.ChooseChannels(admin, editor, ComponentIdOf(editor, "xpch", action), channels)
        );
    }

    /// <summary>
    ///     <paramref name="admin" /> adds or removes (<paramref name="action" />) members and roles on the diagnostics
    ///     ignore list through <c>/Diagnostics Ignore Edit</c>.
    /// </summary>
    public async Task<JsonObject> DiagnosticsIgnoreAsync(
        FakeUser admin,
        string action,
        FakeUser[] users,
        params ulong[] roles
    )
    {
        var editor = await this.OpenEditorAsync(
            admin,
            "diagnostics",
            SlashOption.Group("ignore", SlashOption.Subcommand("edit"))
        );
        return await this.AnswerOfAsync(
            this.ChooseMentionables(
                admin,
                editor,
                ComponentIdOf(editor, "diag", action),
                users,
                roles
            )
        );
    }

    /// <summary>The message that <paramref name="interaction" />'s answer left: a new one, or the one it redrew.</summary>
    public async Task<JsonObject> AnswerOfAsync(FakeInteraction interaction)
    {
        await this.Rest.WaitForRequestAsync(interaction.IsCallback);
        return this.ResponseMessageOf(interaction).ShouldNotBeNull();
    }

    /// <summary>The custom id on <paramref name="message" /> whose action is <paramref name="action" />.</summary>
    public static string ComponentIdOf(JsonNode message, string prefix, string action) =>
        ComponentIds(message)
            .Single(id => id.StartsWith($"{prefix}:{action}:", StringComparison.Ordinal));

    /// <summary>The text of every text display on a components message, one per line.</summary>
    public static string TextOf(JsonNode message) =>
        string.Join(
            '\n',
            (message["components"]?.AsArray() ?? [])
                .Where(component => component?["type"]?.GetValue<int>() == TextDisplayComponentType)
                .Select(component => component!["content"]!.GetValue<string>())
        );

    /// <summary>The modal the bot opened in answer to <paramref name="interaction" />, or null if it opened none.</summary>
    public JsonObject? ModalOf(FakeInteraction interaction) => this.Rest.ModalOf(interaction.Token);

    /// <summary>
    ///     <paramref name="user" /> submits <paramref name="modal" /> with <paramref name="fields" /> typed into its text
    ///     inputs, by custom id; an input left out is empty. A modal opened from a component carries that
    ///     <paramref name="message" />, whose redraw the answer may be; one opened from a command carries none.
    /// </summary>
    public FakeInteraction SubmitModal(
        FakeUser user,
        JsonObject modal,
        IReadOnlyDictionary<string, string> fields,
        JsonObject? message = null
    )
    {
        var channelId = message is null
            ? this.Guild.General.Id
            : ulong.Parse(message["channel_id"]!.ToString(), CultureInfo.InvariantCulture);
        var channel = this.Guild.Channels.Concat(this.Guild.Threads)
            .FirstOrDefault(c => c.Id == channelId)
            ?? this.Guild.General;
        var guild = this.GuildOf(channel);
        var number = Interlocked.Increment(ref this._interactionCount);
        var interaction = new FakeInteraction(
            this.NextSnowflake(),
            $"fake-interaction-token-{number}"
        );
        if (message is null)
            this.Rest.RememberInteractionChannel(interaction.Token, channel.Id);
        else
            this.Rest.RememberComponentTarget(
                interaction.Token,
                ulong.Parse(message["id"]!.ToString(), CultureInfo.InvariantCulture),
                channel.Id
            );
        var memberJson = FakeGuild.MemberJson(guild.GetMember(user));
        memberJson["permissions"] = guild
            .GuildPermissionsOf(user)
            .ToString(CultureInfo.InvariantCulture);
        var inputs = (modal["components"]?.AsArray() ?? [])
            .Select(component => component?["component"])
            .Where(component => component?["type"]?.GetValue<int>() == TextInputComponentType)
            .Select(component => component!["custom_id"]!.GetValue<string>());
        var payload = new JsonObject
        {
            ["id"] = FakeUser.Snowflake(interaction.Id),
            ["application_id"] = FakeUser.Snowflake(guild.ApplicationId),
            ["type"] = ModalSubmitInteractionType,
            ["token"] = interaction.Token,
            ["version"] = 1,
            ["guild_id"] = FakeUser.Snowflake(guild.Id),
            ["channel_id"] = FakeUser.Snowflake(channel.Id),
            ["channel"] = guild.ChannelJson(channel),
            ["member"] = memberJson,
            ["app_permissions"] = guild.BotPermissions.ToString(CultureInfo.InvariantCulture),
            ["locale"] = "en-US",
            ["guild_locale"] = "en-US",
            ["entitlements"] = new JsonArray(),
            ["authorizing_integration_owners"] = new JsonObject
            {
                ["0"] = FakeUser.Snowflake(guild.Id),
            },
            ["context"] = 0,
            ["data"] = new JsonObject
            {
                ["custom_id"] = modal["custom_id"]!.GetValue<string>(),
                ["components"] = new JsonArray([
                    .. inputs.Select(id =>
                        (JsonNode)
                            new JsonObject
                            {
                                ["type"] = LabelComponentType,
                                ["component"] = new JsonObject
                                {
                                    ["type"] = TextInputComponentType,
                                    ["custom_id"] = id,
                                    ["value"] = fields.TryGetValue(id, out var value)
                                        ? value
                                        : string.Empty,
                                },
                            }
                    ),
                ]),
            },
        };
        if (message is not null)
            payload["message"] = message.DeepClone();

        this.Gateway.Dispatch("INTERACTION_CREATE", payload);
        return interaction;
    }

    /// <summary>Sends <c>INTERACTION_CREATE</c> type 3, as Discord does when a member uses a component on a message.</summary>
    private FakeInteraction UseComponent(
        FakeUser user,
        JsonObject message,
        string customId,
        int componentType,
        string[]? values,
        ulong[]? roles = null
    )
    {
        var channelId = ulong.Parse(
            message["channel_id"]!.ToString(),
            CultureInfo.InvariantCulture
        );
        var channel = this.Guild.Channels.Concat(this.Guild.Threads)
            .Concat(this.SecondGuild is { } second ? second.Channels.Concat(second.Threads) : [])
            .FirstOrDefault(c => c.Id == channelId)
            ?? this.Guild.General;
        var guild = this.GuildOf(channel);
        var number = Interlocked.Increment(ref this._interactionCount);
        var interaction = new FakeInteraction(
            this.NextSnowflake(),
            $"fake-interaction-token-{number}"
        );
        this.Rest.RememberComponentTarget(
            interaction.Token,
            ulong.Parse(message["id"]!.ToString(), CultureInfo.InvariantCulture),
            channel.Id
        );
        var memberJson = FakeGuild.MemberJson(guild.GetMember(user));
        memberJson["permissions"] = guild
            .GuildPermissionsOf(user)
            .ToString(CultureInfo.InvariantCulture);
        var data = new JsonObject { ["custom_id"] = customId, ["component_type"] = componentType };
        if (values is not null)
            data["values"] = new JsonArray([.. values.Select(value => (JsonNode)value)]);
        if (roles is not null)
        {
            var resolved = new JsonObject();
            foreach (var roleId in roles)
                if (guild.RoleJsonOf(roleId) is { } role)
                    resolved[FakeUser.Snowflake(roleId)] = role;
            data["resolved"] = new JsonObject { ["roles"] = resolved };
        }

        this.Gateway.Dispatch(
            "INTERACTION_CREATE",
            new JsonObject
            {
                ["id"] = FakeUser.Snowflake(interaction.Id),
                ["application_id"] = FakeUser.Snowflake(guild.ApplicationId),
                ["type"] = MessageComponentInteractionType,
                ["token"] = interaction.Token,
                ["version"] = 1,
                ["guild_id"] = FakeUser.Snowflake(guild.Id),
                ["channel_id"] = FakeUser.Snowflake(channel.Id),
                ["channel"] = guild.ChannelJson(channel),
                ["member"] = memberJson,
                ["app_permissions"] = guild.BotPermissions.ToString(CultureInfo.InvariantCulture),
                ["locale"] = "en-US",
                ["guild_locale"] = "en-US",
                ["entitlements"] = new JsonArray(),
                ["authorizing_integration_owners"] = new JsonObject
                {
                    ["0"] = FakeUser.Snowflake(guild.Id),
                },
                ["context"] = 0,
                ["message"] = message.DeepClone(),
                ["data"] = data,
            }
        );

        return interaction;
    }
}

/// <summary>Identifies one interaction so a test can pick out the REST calls answering it.</summary>
public sealed record FakeInteraction(ulong Id, string Token)
{
    public bool IsCallback(RecordedRequest request) =>
        request.Path == $"interactions/{this.Id}/{this.Token}/callback";

    public bool IsOriginalResponseEdit(RecordedRequest request) =>
        request.Method == HttpMethod.Patch
        && request.Path.EndsWith($"/{this.Token}/messages/@original", StringComparison.Ordinal);

    public bool IsFollowup(RecordedRequest request) =>
        request.Method == HttpMethod.Post
        && request.Path.EndsWith($"/{this.Token}", StringComparison.Ordinal);

    /// <summary>The bot deleted its deferred response, which leaves the invoker with nothing.</summary>
    public bool IsOriginalResponseDelete(RecordedRequest request) =>
        request.Method == HttpMethod.Delete
        && request.Path.EndsWith($"/{this.Token}/messages/@original", StringComparison.Ordinal);
}

/// <summary>
///     What the member who ran a command sees: the bot's first reply, whether it answered straight away or deferred
///     first and edited the original response later.
/// </summary>
public sealed record FakeReply(JsonNode Message, bool IsEphemeral, bool WasDeferred)
{
    private const int EphemeralFlag = 1 << 6;
    private const int DeferredCallbackType = 5;

    public JsonNode? Embed => this.Message["embeds"]?.AsArray().FirstOrDefault();

    /// <summary>The embed's description, which is where <c>ReplyAsync</c> and the error handler put their text.</summary>
    public string? Description => this.Embed?["description"]?.GetValue<string>();

    public static async Task<FakeReply> WaitForAsync(
        FakeDiscordRest rest,
        FakeInteraction interaction
    )
    {
        var callback = (await rest.WaitForRequestAsync(interaction.IsCallback)).Json!;
        var data = callback["data"];
        var isEphemeral = ((data?["flags"]?.GetValue<int>() ?? 0) & EphemeralFlag) != 0;
        if (callback["type"]!.GetValue<int>() != DeferredCallbackType)
            return new FakeReply(data!, isEphemeral, false);

        var response = await rest.WaitForRequestAsync(request =>
            interaction.IsOriginalResponseEdit(request) || interaction.IsFollowup(request)
        );
        return interaction.IsFollowup(response)
            ? new FakeReply(
                response.Json!,
                ((response.Json!["flags"]?.GetValue<int>() ?? 0) & EphemeralFlag) != 0,
                true
            )
            : new FakeReply(response.Json!, isEphemeral, true);
    }

    /// <summary>
    ///     The reply of a command that shows its progress first: the edit of the deferred response that matches
    ///     <paramref name="isFinal" />, such as the one carrying a file.
    /// </summary>
    public static async Task<FakeReply> WaitForFinalAsync(
        FakeDiscordRest rest,
        FakeInteraction interaction,
        Func<RecordedRequest, bool> isFinal
    )
    {
        var callback = (await rest.WaitForRequestAsync(interaction.IsCallback)).Json!;
        var isEphemeral = ((callback["data"]?["flags"]?.GetValue<int>() ?? 0) & EphemeralFlag) != 0;
        var response = await rest.WaitForRequestAsync(request =>
            interaction.IsOriginalResponseEdit(request) && isFinal(request)
        );
        return new FakeReply(response.Json!, isEphemeral, true);
    }
}

/// <summary>
///     A slash command option as Discord sends it. Names are the registered (snake_case) names, such as
///     <c>mod_log_channel</c>. Enum options are integers holding the enum's numeric value.
/// </summary>
public sealed record SlashOption(
    string Name,
    int Type,
    JsonNode? Value,
    FakeUser? ResolvedUser = null,
    IReadOnlyList<SlashOption>? Options = null,
    FakeChannel? ResolvedChannel = null,
    ulong? ResolvedRoleId = null
)
{
    private const int SubcommandType = 1;
    private const int SubcommandGroupType = 2;

    public static SlashOption User(string name, FakeUser user) =>
        new(name, 6, FakeUser.Snowflake(user.Id), user);

    public static SlashOption String(string name, string value) => new(name, 3, value);

    public static SlashOption Integer(string name, long value) => new(name, 4, value);

    public static SlashOption Enum<TEnum>(string name, TEnum value)
        where TEnum : struct, Enum =>
        Integer(name, Convert.ToInt64(value, CultureInfo.InvariantCulture));

    public static SlashOption Boolean(string name, bool value) => new(name, 5, value);

    public static SlashOption Channel(string name, FakeChannel channel) =>
        new(name, 7, FakeUser.Snowflake(channel.Id), ResolvedChannel: channel);

    public static SlashOption Role(string name, ulong roleId) =>
        new(name, 8, FakeUser.Snowflake(roleId), ResolvedRoleId: roleId);

    /// <summary>A mentionable option (type 9) holding a member.</summary>
    public static SlashOption MentionableUser(string name, FakeUser user) =>
        new(name, 9, FakeUser.Snowflake(user.Id), user);

    /// <summary>A mentionable option (type 9) holding a role.</summary>
    public static SlashOption MentionableRole(string name, ulong roleId) =>
        new(name, 9, FakeUser.Snowflake(roleId), ResolvedRoleId: roleId);

    public static SlashOption Subcommand(string name, params SlashOption[] options) =>
        new(name, SubcommandType, null, Options: options);

    public static SlashOption Group(string name, params SlashOption[] subcommands) =>
        new(name, SubcommandGroupType, null, Options: subcommands);

    /// <summary>Users anywhere in this option tree, which Discord lists in the interaction's resolved data.</summary>
    public IEnumerable<FakeUser> ResolvedUsers() =>
        (this.ResolvedUser is { } user ? [user] : Array.Empty<FakeUser>()).Concat(
            (this.Options ?? []).SelectMany(option => option.ResolvedUsers())
        );

    /// <summary>Roles anywhere in this option tree, which Discord lists in the interaction's resolved data.</summary>
    public IEnumerable<ulong> ResolvedRoles() =>
        (this.ResolvedRoleId is { } roleId ? [roleId] : Array.Empty<ulong>()).Concat(
            (this.Options ?? []).SelectMany(option => option.ResolvedRoles())
        );

    /// <summary>Channels anywhere in this option tree, which Discord lists in the interaction's resolved data.</summary>
    public IEnumerable<FakeChannel> ResolvedChannels() =>
        (this.ResolvedChannel is { } channel ? [channel] : Array.Empty<FakeChannel>()).Concat(
            (this.Options ?? []).SelectMany(option => option.ResolvedChannels())
        );

    public JsonObject ToJson()
    {
        var json = new JsonObject { ["name"] = this.Name, ["type"] = this.Type };
        if (this.Options is not null)
            json["options"] = new JsonArray([
                .. this.Options.Select(option => (JsonNode)option.ToJson()),
            ]);
        else
            json["value"] = this.Value?.DeepClone();
        return json;
    }
}
