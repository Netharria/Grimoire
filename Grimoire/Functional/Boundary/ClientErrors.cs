// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Exceptions;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Capabilities;
using LanguageExt;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Grimoire.Functional.Boundary;

/// <summary>DSharpPlus's handler for an event handler's or the gateway's unhandled exception: logged and alerted.</summary>
public sealed partial class ClientErrors(IServiceProvider services, ILogger<ClientErrors> logger)
    : IClientErrorHandler
{
    public ValueTask HandleEventHandlerError(
        string name,
        Exception exception,
        Delegate invokedDelegate,
        object sender,
        object args
    )
    {
        LogEventHandlerError(logger, exception, name);
        ErrorAlerts.Send(services, name, exception);
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleGatewayError(Exception exception)
    {
        LogGatewayError(logger, exception);
        ErrorAlerts.Raise(
            services,
            new Alert
            {
                Severity = AlertSeverity.Warning,
                Type = AlertType.GatewayError,
                Message = exception.Message,
                Exception = exception,
            }
        );
        return ValueTask.CompletedTask;
    }

    [LoggerMessage(LogLevel.Error, "Unhandled exception in event handler {HandlerName}")]
    private static partial void LogEventHandlerError(
        ILogger logger,
        Exception exception,
        string handlerName
    );

    [LoggerMessage(LogLevel.Error, "Gateway error")]
    private static partial void LogGatewayError(ILogger logger, Exception exception);
}

/// <summary>The alerts the client's and the commands' unhandled exceptions raise.</summary>
internal static class ErrorAlerts
{
    /// <summary>
    ///     An unhandled exception's alert: a warning for a null reference or a missing entity, urgent otherwise. Never
    ///     fails or waits.
    /// </summary>
    internal static void Send(
        IServiceProvider services,
        string action,
        Exception exception,
        Option<string> errorId = default,
        Option<GuildId> guild = default
    ) =>
        Raise(
            services,
            new Alert
            {
                Severity = exception is NullReferenceException or NotFoundException
                    ? AlertSeverity.Warning
                    : AlertSeverity.Urgent,
                Type = AlertType.UnhandledException,
                Discriminator = action,
                Message = errorId.Match(
                    id => $"Encountered exception while executing {action} [Id `{id}`]",
                    () => $"Encountered exception while executing {action}"
                ),
                Exception = exception,
                Guild = guild,
            }
        );

    /// <summary>Raises the alert through the alert capability. Never fails or waits.</summary>
    internal static void Raise(IServiceProvider services, Alert alert) =>
        services.GetRequiredService<IAlertIO>().Send(alert).Run();
}
