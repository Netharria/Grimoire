// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation;

/// <summary>
///     The outbox's shared steps for mutes and locks: an apply or a lift never fails its caller, it settles into a
///     value the caller turns into a retry or a reply. Shutdown still stops it, so a stopping bot records no false
///     failure.
/// </summary>
public static class OutboxSteps<RT>
    where RT : Has<Eff<RT>, ILogIO>
{
    /// <summary>Turns any failure into <paramref name="settle" />'s value, except shutdown, which still stops the work.</summary>
    public static Eff<RT, A> Settled<A>(Eff<RT, A> work, Func<Error, A> settle) =>
        Boundary<RT>
            .Attempt(work)
            .Bind(result =>
                result.Match(Eff<RT, A>.Pure, error =>
                    RethrowAtShutdown(error).Map(_ => settle(error))
                )
            );

    /// <summary>Fails with <paramref name="error" /> at shutdown; otherwise does nothing.</summary>
    public static Eff<RT, Unit> RethrowAtShutdown(Error error) =>
        Boundary<RT>.ShuttingDown.Bind(shuttingDown =>
            shuttingDown ? Eff<RT, Unit>.Fail(error) : Effect.Done<RT>()
        );
}
