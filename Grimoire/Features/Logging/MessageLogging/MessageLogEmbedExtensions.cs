// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Features.Logging.MessageLogging;

internal static class MessageLogEmbedExtensions
{
    extension(DiscordEmbedBuilder embed)
    {
        /// <summary>
        ///     Adds who wrote the message as a mention of the stored id. A PluralKit proxy names the account behind it
        ///     instead, with its system and member.
        /// </summary>
        public DiscordEmbedBuilder AddMessageAuthorFields(UserId author, ProxyAuthor? proxy)
            => proxy is null
                ? embed.AddField("Author", UserExtensions.Mention(author), true)
                : embed.AddField("Original Author", UserExtensions.Mention(proxy.OriginalUserId), true)
                    .AddField("System Id", proxy.SystemId.Value, true)
                    .AddField("Member Id", proxy.MemberId.Value, true);
    }
}

/// <summary>
///     The account and PluralKit ids behind a proxy, from its stored <see cref="ProxiedMessageLink" />. Every id is
///     present and non-blank.
/// </summary>
public sealed record ProxyAuthor(UserId OriginalUserId, PluralKitSystemId SystemId, PluralKitMemberId MemberId);
