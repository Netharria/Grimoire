// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Functional.Effects;

/// <summary>
///     An <see cref="EnvIO" /> cancelled by a longer-lived token, safe to dispose while that token is being cancelled.
///     Disposing it first removes its registration on the parent token, waiting for a cancellation callback that is
///     already running, so nothing cancels the <c>EnvIO</c> after it is gone.
/// </summary>
public sealed class LinkedEnvIO : IDisposable
{
    private readonly CancellationTokenRegistration _registration;

    private LinkedEnvIO(CancellationToken token)
    {
        this.Env = EnvIO.New();
        this._registration = token.Register(
            static state => ((EnvIO)state!).Source.Cancel(),
            this.Env
        );
    }

    public EnvIO Env { get; }

    public void Dispose()
    {
        this._registration.Dispose();
        this.Env.Dispose();
    }

    public static LinkedEnvIO To(CancellationToken token) => new(token);
}
