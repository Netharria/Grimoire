// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using LanguageExt;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Grimoire.Functional.PluralKit;

/// <summary>Registers PluralKit from its settings, which are read when first needed, not at registration.</summary>
internal static class PluralKitServiceRegistration
{
    extension(IServiceCollection services)
    {
        /// <summary>
        ///     The settings are read from the built configuration: a source added after <c>AddGrimoire</c> still
        ///     counts. With a key missing, PluralKit is off and the client is never used.
        /// </summary>
        public IServiceCollection AddPluralKit()
        {
            services.AddSingleton(provider => new PluralKitConfiguration(
                PluralKitOptions.From(provider.GetRequiredService<IConfiguration>())
            ));
            services.AddSingleton<IPluralKitIO>(provider =>
                provider
                    .GetRequiredService<PluralKitConfiguration>()
                    .Options.Match<IPluralKitIO>(
                        Right: _ => ActivatorUtilities.CreateInstance<LivePluralKitIO>(provider),
                        Left: problems => new DisabledPluralKitIO(
                            problems,
                            provider.GetRequiredService<ILogger<DisabledPluralKitIO>>()
                        )
                    )
            );
            services
                .AddHttpClient(LivePluralKitIO.ClientName)
                .ConfigureHttpClient(
                    (provider, client) =>
                        provider
                            .GetRequiredService<PluralKitConfiguration>()
                            .Options.IfRight(options =>
                            {
                                client.BaseAddress = options.Endpoint;
                                client.Timeout = PluralKitRetry.AttemptTimeout;
                                client.DefaultRequestHeaders.TryAddWithoutValidation(
                                    "User-Agent",
                                    options.UserAgent
                                );
                                client.DefaultRequestHeaders.TryAddWithoutValidation(
                                    "Authorization",
                                    options.Token
                                );
                            })
                );
            return services;
        }
    }
}

/// <summary>The parsed settings, or what's missing. One per process.</summary>
internal sealed record PluralKitConfiguration(Either<Seq<string>, PluralKitOptions> Options);
