// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Functional.PluralKit;

/// <summary>What PluralKit says about a message that was just deleted, from the delete handler's side.</summary>
public closed record ProxyLookup
{
    /// <summary>Not asked: PluralKit is off, or the message is over 60 s old.</summary>
    public sealed record NotAsked : ProxyLookup;

    /// <summary>PluralKit doesn't know it (404, code 20006), or the lookup failed and the delete is logged as usual.</summary>
    public sealed record NotProxied : ProxyLookup;

    /// <summary>PluralKit deleted this original and posted a proxy. Link them; log nothing.</summary>
    public sealed record ReplacedByProxy(ProxiedMessageLink Link) : ProxyLookup;

    /// <summary>
    ///     As above, but PluralKit sent no system or member: the member was deleted. Log nothing and save no link.
    /// </summary>
    public sealed record ReplacedByProxyOfDeletedMember(MessageId Proxy) : ProxyLookup;

    /// <summary>The deleted message is the proxy itself. Logged as usual; the stored link names the author.</summary>
    public sealed record IsTheProxy : ProxyLookup;

    /// <summary>This case as a <see cref="ProxyLookup" />.</summary>
    public ProxyLookup As() => this;
}

/// <summary>Which deletes are worth asking PluralKit about.</summary>
public static class PluralKitWindow
{
    /// <summary>The oldest a deleted message may be for PluralKit to be asked about it.</summary>
    public static readonly TimeSpan Age = TimeSpan.FromSeconds(60);

    /// <summary>True up to and including <see cref="Age" />, and for a creation time ahead of the clock.</summary>
    public static bool ShouldAsk(DateTimeOffset createdAt, DateTimeOffset now) =>
        now - createdAt <= Age;
}
