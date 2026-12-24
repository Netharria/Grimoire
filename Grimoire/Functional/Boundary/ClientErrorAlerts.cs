// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Exceptions;
using Grimoire.Functional.Capabilities;
using LanguageExt;

namespace Grimoire.Functional.Boundary;

/// <summary>The alerts for unhandled exceptions from the client, the gateway and commands. Pure.</summary>
public static class ClientErrorAlerts
{
    /// <summary>An unhandled exception's alert: a warning for a null reference or a missing entity, urgent otherwise.</summary>
    [Pure]
    public static Alert Unhandled(
        string action,
        Exception exception,
        Option<string> errorId,
        Option<GuildId> guild
    ) =>
        new()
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
        };

    /// <summary>A gateway error's alert: a warning carrying the exception and its message.</summary>
    [Pure]
    public static Alert Gateway(Exception exception) =>
        new()
        {
            Severity = AlertSeverity.Warning,
            Type = AlertType.GatewayError,
            Message = exception.Message,
            Exception = exception,
        };
}
