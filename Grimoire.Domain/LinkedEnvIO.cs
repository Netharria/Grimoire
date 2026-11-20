// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Domain;

/// <summary>
///     An <see cref="EnvIO" /> cancelled by a longer-lived token, safe to dispose while that token is being cancelled
///     (spec 3.1, section 11). language-ext 5.0.0-beta-78's <c>EnvIO.New(token: …)</c> isn't: disposing it while the
///     parent token cancels on another thread makes the parent's <c>Cancel()</c> throw <c>ObjectDisposedException</c>
///     (a stress test hit it 5,430 times in 20,000), which surfaced as a failed host shutdown. Here the registration on
///     the parent is ours, and it is disposed first: <c>CancellationTokenRegistration.Dispose</c> waits for a callback
///     that is already running, so nothing cancels the <c>EnvIO</c> after it is gone.
/// </summary>
public sealed class LinkedEnvIO : IDisposable
{
    private readonly CancellationTokenRegistration _registration;

    private LinkedEnvIO(CancellationToken token)
    {
        this.Env = EnvIO.New();
        this._registration = token.Register(static state => ((EnvIO)state!).Source.Cancel(), this.Env);
    }

    public EnvIO Env { get; }

    public static LinkedEnvIO To(CancellationToken token) => new(token);

    public void Dispose()
    {
        this._registration.Dispose();
        this.Env.Dispose();
    }
}
