// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Runtime;
using LanguageExt;
using Microsoft.Extensions.Hosting;

namespace Grimoire.Features.Shared.PluralKit;

/// <summary>
///     Runs <see cref="DeletedMessageLookup{RT}" /> for <c>DeleteMessageEvent</c>.
/// </summary>
public interface IPluralkitService
{
    /// <summary>
    ///     What PluralKit says about a deleted message. A failure, or cancellation at shutdown, is answered as
    ///     NotProxied.
    /// </summary>
    ValueTask<ProxyLookup> Lookup(MessageId deleted, DateTimeOffset createdAt);
}

public sealed class PluralkitService(GrimoireEnv env, IHostApplicationLifetime lifetime) : IPluralkitService
{
    public async ValueTask<ProxyLookup> Lookup(MessageId deleted, DateTimeOffset createdAt)
    {
        using var linkedEnvIO = LinkedEnvIO.To(lifetime.ApplicationStopping);
        var envIO = linkedEnvIO.Env;
        var result = await DeletedMessageLookup<GrimoireRuntime>.Run(deleted, createdAt)
            .RunAsync(new GrimoireRuntime(env), envIO);
        return result.Match(Succ: lookup => lookup, Fail: _ => new ProxyLookup.NotProxied());
    }
}
