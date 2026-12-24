// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Features.Moderation;

/// <summary>Moderation failures as the moderator reads them. Pure.</summary>
public static class ModerationErrors
{
    /// <summary>
    ///     The error, saying that the member was already sent the <paramref name="action" /> message when
    ///     <paramref name="dm" /> is <see cref="DirectMessageOutcome.Sent" />. An <see cref="Invalid" />,
    ///     <see cref="NotFound" /> or <see cref="Forbidden" /> keeps its case; any other error is returned as it is.
    /// </summary>
    [Pure]
    public static Error AfterDirectMessage(Error error, DirectMessageOutcome dm, string action) =>
        dm is DirectMessageOutcome.Sent ? Noted(error, AlreadySent(action)) : error;

    [Pure]
    private static Error Noted(Error error, string note) =>
        error switch
        {
            Invalid invalid => new Invalid($"{invalid.Message}\n{note}"),
            NotFound notFound => new NotFound($"{notFound.Message}\n{note}"),
            Forbidden forbidden => new Forbidden($"{forbidden.Message}\n{note}", forbidden.Refusal),
            _ => error,
        };

    /// <summary>The note added to a refused action whose message was sent.</summary>
    [Pure]
    public static string AlreadySent(string action) =>
        $"They were already sent the {action} message.";
}
