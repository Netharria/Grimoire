// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text.Json.Serialization;
using LanguageExt;

namespace Grimoire.Functional.PluralKit;

/// <summary>
///     The parts of PluralKit's message object the bot reads.
/// </summary>
public sealed record PluralKitMessage(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("original")] string? OriginalId,
    [property: JsonPropertyName("system")] PluralKitMessage.Entity? PluralKitSystem,
    [property: JsonPropertyName("member")] PluralKitMessage.Entity? Member
)
{
    /// <summary>
    ///     What this answer means for the message that was deleted, with PluralKit's ids parsed. An answer that can't
    ///     be read, or that is about another message, is <c>Unavailable</c>.
    /// </summary>
    public Fin<ProxyLookup> Classify(MessageId deleted)
    {
        if (
            Snowflake(Id).Case is not ulong proxy
            || Snowflake(OriginalId).Case is not ulong original
        )
            return PluralKitErrors.Unreadable("the message ids are missing or not snowflakes");
        if (proxy == deleted.Value)
            return new ProxyLookup.IsTheProxy();
        return original == deleted.Value
            ? Replaced(new MessageId(proxy), new MessageId(original))
            : PluralKitErrors.Unreadable("the answer is about another message");
    }

    private Fin<ProxyLookup> Replaced(MessageId proxy, MessageId original) =>
        (PluralKitSystem?.Id, Member?.Id) switch
        {
            (null, _) or (_, null) => new ProxyLookup.ReplacedByProxyOfDeletedMember(proxy),
            var (system, member) => (
                from systemId in PluralKitSystemId.Create(system).ToFin()
                from memberId in PluralKitMemberId.Create(member).ToFin()
                select (ProxyLookup)
                    new ProxyLookup.ReplacedByProxy(
                        new ProxiedMessageLink
                        {
                            ProxyMessageId = proxy,
                            OriginalMessageId = original,
                            SystemId = systemId,
                            MemberId = memberId,
                        }
                    )
            ).MapFail(_ => PluralKitErrors.Unreadable("a system or member id is blank")),
        };

    private static Option<ulong> Snowflake(string? value) =>
        ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? Some(id)
            : None;

    /// <summary>A system or member, by PluralKit's short id.</summary>
    public sealed record Entity([property: JsonPropertyName("id")] string? Id);
}
