// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using LanguageExt;
using Npgsql;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Database.Dapper;

/// <summary>A transaction cancelled while its body runs, or whose body fails, rolls back and gives its connection back.</summary>
[Collection(TestCollections.Database)]
public sealed class TransactionCancellationTests(GrimoireCoreFactory factory) : IAsyncLifetime
{
    private const string Marker = "SELECT 'transaction-cancellation'";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await factory.ResetDatabase();

    public async ValueTask DisposeAsync() => await factory.ResetDatabase();

    [Fact]
    public async Task ACancelledTransaction_LeavesNoSessionInATransaction()
    {
        await using var env = new DatabaseTestEnv(factory.ConnectionString);
        using var cancel = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        var run = env.Run(
            Db<DatabaseRuntime>.Transaction(session =>
                from _ in session.Query<string>(Sql.Read("Test.Marker", Marker, new { }))
                from __ in IO.liftAsync(async io =>
                {
                    started.SetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, io.Token);
                    return unit;
                })
                select unit
            ),
            cancel.Token
        );
        await started.Task.WaitAsync(Token);

        await cancel.CancelAsync();

        (await run).IsFail.ShouldBeTrue();
        (await this.OpenTransactions()).ShouldBe(0);
    }

    [Fact]
    public async Task ATransactionWhoseBodyFailsAtOnce_GivesItsConnectionBack()
    {
        await using var env = new DatabaseTestEnv(
            factory.ConnectionString + ";Maximum Pool Size=1;Timeout=3"
        );

        var failed = await env.Run(
            Db<DatabaseRuntime>.Transaction(_ => IO.fail<Unit>(Error.New("refused"))),
            Token
        );
        var next = await env.Run(
            Db<DatabaseRuntime>.Transaction(session =>
                session.Query<string>(Sql.Read("Test.Marker", Marker, new { }))
            ),
            Token
        );

        failed.ShouldFail().Message.ShouldBe("refused");
        next.ShouldSucceed().ShouldBe(["transaction-cancellation"]);
    }

    private async Task<long> OpenTransactions()
    {
        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE state = 'idle in transaction' AND query = @Marker",
            connection
        )
        {
            Parameters = { new NpgsqlParameter("Marker", Marker) },
        };
        return (long)(await command.ExecuteScalarAsync(Token))!;
    }
}
