// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.UnitTests.Domain;

/// <summary>The safely linked <c>EnvIO</c> (spec 3.1, section 11).</summary>
public sealed class LinkedEnvIOTests
{
    [Fact]
    public void CancellingTheParent_CancelsTheEnvIO()
    {
        using var parent = new CancellationTokenSource();
        using var linked = LinkedEnvIO.To(parent.Token);

        parent.Cancel();

        linked.Env.Token.IsCancellationRequested.ShouldBeTrue();
    }

    [Fact]
    public void AnAlreadyCancelledParent_StartsCancelled()
    {
        using var linked = LinkedEnvIO.To(new CancellationToken(canceled: true));

        linked.Env.Token.IsCancellationRequested.ShouldBeTrue();
    }

    [Fact]
    public async Task ARunningIO_IsCancelledByTheParent()
    {
        using var parent = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        using var linked = LinkedEnvIO.To(parent.Token);
        var slow = IO.liftAsync(async env =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), env.Token);
            return 1;
        });

        await Should.ThrowAsync<OperationCanceledException>(async () => await slow.RunAsync(linked.Env));
    }

    /// <summary>
    ///     The race <c>EnvIO.New(token: …)</c> loses: disposing while the parent cancels on another thread. The parent's
    ///     <c>Cancel()</c> must never throw.
    /// </summary>
    [Fact]
    public async Task DisposingWhileTheParentCancels_NeverThrows()
    {
        var token = TestContext.Current.CancellationToken;
        for (var i = 0; i < 2000; i++)
        {
            using var parent = new CancellationTokenSource();
            var linked = LinkedEnvIO.To(parent.Token);
            using var go = new Barrier(2);
            var disposer = Task.Run(() =>
            {
                go.SignalAndWait(token);
                linked.Dispose();
            }, token);

            go.SignalAndWait(token);
            Should.NotThrow(() => parent.Cancel());
            await disposer;
        }
    }
}
