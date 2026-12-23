// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Grimoire.Features.Shared.GuildLog;

/// <summary>Posts the messages queued on <see cref="GuildLog" /> to each guild's configured log channel.</summary>
/// <remarks>
///     The post goes through <c>Discord&lt;RT&gt;</c> and isn't retried: one failed post loses that log only, and the
///     single reader moves straight on.
/// </remarks>
public sealed partial class GuildLogPublisher(
    GuildLog queue,
    GrimoireEnv env,
    ILogger<GuildLogPublisher> logger
) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        await foreach (var (message, origin) in queue.Reader.ReadAllAsync(cancellationToken))
            try
            {
                await TracedAsync(message, origin, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                LogProcessError(logger, ex, message.Guild, message.Type);
            }
            finally
            {
                queue.Finished();
            }
    }

    /// <summary>
    ///     One root span per post, linked to the span that queued it. Its outcome counts
    ///     <c>grimoire.guildlog.posts</c>.
    /// </summary>
    private async Task TracedAsync(
        GuildLogMessage message,
        ActivityContext? origin,
        CancellationToken cancellationToken
    )
    {
        var operation = Operation.GuildLogPost(message.Guild, message.Type.ToString()) with
        {
            LinkedTo = origin is { } context && context != default ? Some(context) : None,
        };
        using var linked = LinkedEnvIO.To(cancellationToken);
        await Telemetry<GrimoireRuntime>
            .Span(operation, PublishLog<GrimoireRuntime>.Post(message), ended => ended)
            .RunAsync(new GrimoireRuntime(env), linked.Env);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        queue.Complete();
        await base.StopAsync(cancellationToken);
    }

    [LoggerMessage(
        EventId = 1001,
        Level = LogLevel.Error,
        Message = "Failed to process guild log. GuildId={GuildId}, GuildLogType={GuildLogType}"
    )]
    private static partial void LogProcessError(
        ILogger logger,
        Exception exception,
        GuildId guildId,
        GuildLogType guildLogType
    );
}

/// <summary>
///     Posts one queued log to its channel, read when it's posted. A missing or refused channel is reported as a
///     guild issue; any other failure loses the post, logged.
/// </summary>
public static class PublishLog<RT>
    where RT : Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IGuildIssueIO>
{
    /// <returns>The post's outcome, for its span: "Success", "Off", or the error's case and tags.</returns>
    public static Eff<RT, SpanEnd> Post(GuildLogMessage message) =>
        from channel in LogChannels<RT>.Of(message.Guild, message.Type)
        from ended in channel.Match(
            logChannel => Send(message, logChannel),
            () => Eff<RT, SpanEnd>.Pure(SpanResult.Succeeded(Off))
        )
        select ended;

    private static Eff<RT, SpanEnd> Send(GuildLogMessage message, ChannelId channel) =>
        from result in Boundary<RT>.Attempt(Discord<RT>.SendMessage(channel, message.Message))
        from shuttingDown in Boundary<RT>.ShuttingDown
        from _ in result.Match(
            _ => Effect.Done<RT>(),
            error => Lost(message, channel, error, shuttingDown)
        )
        select result.Match(
            _ => SpanResult.Succeeded(),
            error => SpanResult.OfError(error, shuttingDown)
        );

    private static Eff<RT, Unit> Lost(
        GuildLogMessage message,
        ChannelId channel,
        Error error,
        bool shuttingDown
    ) =>
        error switch
        {
            NotFound => GuildIssues<RT>.Report(
                GuildIssueCatalog.LogChannelMissing(message.Guild, message.Type, channel)
            ),
            Forbidden => from _ in Log<RT>.Error(
                Category,
                None,
                "Failed to process guild log: Discord refused the post. GuildId={GuildId}, "
                    + "GuildLogType={GuildLogType}: {Reason}",
                message.Guild,
                message.Type,
                error.Message
            )
            from __ in GuildIssues<RT>.Report(
                GuildIssueCatalog.LogChannelCannotPost(message.Guild, message.Type, channel)
            )
            select unit,
            _ when shuttingDown => Log<RT>.Information(
                Category,
                "A guild log post was stopped by shutdown. GuildId={GuildId}, GuildLogType={GuildLogType}: {Reason}",
                message.Guild,
                message.Type,
                error.Message
            ),
            _ => Log<RT>.Warning(
                Category,
                Boundary<RT>.ExceptionOf(error),
                "A guild log post was lost, not retried. GuildId={GuildId}, GuildLogType={GuildLogType}: {Reason}",
                message.Guild,
                message.Type,
                error.Message
            ),
        };

    private const string Category = "Grimoire.Features.Shared.GuildLog.GuildLogPublisher";

    /// <summary>The module or the channel was turned off while the post waited.</summary>
    public const string Off = "Off";
}
