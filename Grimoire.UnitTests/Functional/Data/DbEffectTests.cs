// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Functional.Data;

/// <summary><c>Db&lt;RT&gt;</c> against the fake database: which calls are retried, and transactions.</summary>
public sealed class DbEffectTests
{
    private static readonly Sql _read = Sql.Read("Test.Count", "SELECT count(*) FROM x");
    private static readonly Sql _write = Sql.Write("Test.Update", "UPDATE x SET y = 1");
    private static readonly Sql _returning = Sql.Write(
        "Test.Insert",
        "INSERT INTO x DEFAULT VALUES RETURNING id"
    );

    private readonly TestEnv _env = new();

    private static Error Transient(Sql sql) =>
        DatabaseErrors.Classify(
            new TimeoutException(),
            sql,
            false,
            "db:5432",
            CancellationToken.None
        );

    private static Error Defect(Sql sql) =>
        DatabaseErrors.Classify(
            DatabaseErrorsTests.Postgres("42703"),
            sql,
            false,
            "db:5432",
            CancellationToken.None
        );

    [Fact]
    public async Task ARead_ThatFailsTwice_IsRetried_AndSucceeds()
    {
        this._env.Database.Returns(_read.Name, 7L).Fails(_read.Name, Transient(_read), 2);

        (await this._env.Run(Db<GrimoireRuntime>.QuerySingle<long>(_read)))
            .ShouldSucceed()
            .ShouldBe(7L);

        this._env.Database.Calls.Count.ShouldBe(3);
    }

    [Fact]
    public async Task ARead_ThatKeepsFailing_IsUnavailable_AfterThreeRetries()
    {
        this._env.Database.Returns(_read.Name, 7L).Fails(_read.Name, Transient(_read));

        (await this._env.Run(Db<GrimoireRuntime>.QuerySingle<long>(_read)))
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();

        this._env.Database.Calls.Count.ShouldBe(4);
    }

    [Fact]
    public async Task ARead_ThatFailsWithADefect_IsNotRetried()
    {
        this._env.Database.Returns(_read.Name, 7L).Fails(_read.Name, Defect(_read), 1);

        (await this._env.Run(Db<GrimoireRuntime>.Query<long>(_read))).ShouldFail();

        this._env.Database.Calls.Count.ShouldBe(1);
    }

    [Fact]
    public async Task AWrite_IsNeverRetried()
    {
        this._env.Database.Affects(_write.Name, 1).Fails(_write.Name, Transient(_write), 1);

        (await this._env.Run(Db<GrimoireRuntime>.Execute(_write)))
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();

        this._env.Database.Calls.Count.ShouldBe(1);
    }

    [Fact]
    public async Task AWriteWithReturning_ThroughQuery_IsNotRetried()
    {
        this._env.Database.Returns(_returning.Name, 1L)
            .Fails(_returning.Name, Transient(_returning), 1);

        (await this._env.Run(Db<GrimoireRuntime>.Query<long>(_returning))).ShouldFail();

        this._env.Database.Calls.Count.ShouldBe(1);
    }

    [Fact]
    public async Task QueryOptional_IsNone_WhenThereIsNoRow()
    {
        this._env.Database.Returns<long>(_read.Name);

        (await this._env.Run(Db<GrimoireRuntime>.QueryOptional<long>(_read)))
            .ShouldSucceed()
            .ShouldBe(None);
    }

    [Fact]
    public async Task AStatementWithNoAnswer_FailsWithItsName()
    {
        var result = await this._env.Run(Db<GrimoireRuntime>.Query<long>(_write));

        result.ShouldFail().Message.ShouldContain(_write.Name);
    }

    [Fact]
    public async Task ATransaction_CommitsWhenTheBodySucceeds()
    {
        this._env.Database.Returns(_returning.Name, 42L).Affects(_write.Name, 1);

        var result = await this._env.Run(
            Db<GrimoireRuntime>.Transaction(session =>
                from id in session.QuerySingle<long>(_returning)
                from _ in session.Execute(_write)
                select id
            )
        );

        result.ShouldSucceed().ShouldBe(42L);
        this._env.Journal.Entries.ShouldBe([
            "begin",
            $"db {_returning.Name}",
            $"db {_write.Name}",
            "commit",
        ]);
    }

    [Fact]
    public async Task ATransaction_RollsBack_WhenAStatementFails_AndIsNotRetried()
    {
        this._env.Database.Returns(_returning.Name, 42L)
            .Fails(_returning.Name, Transient(_returning), 1);

        var result = await this._env.Run(
            Db<GrimoireRuntime>.Transaction(session => session.QuerySingle<long>(_returning))
        );

        result.ShouldFail().ShouldBeOfType<Unavailable>();
        this._env.Journal.Entries.ShouldBe(["begin", $"db {_returning.Name}", "rollback"]);
    }

    [Fact]
    public async Task ATransaction_KeepsTheBodysCase_WhenItRollsBack()
    {
        this._env.Database.Returns<long>(_read.Name);

        var result = await this._env.Run(
            Db<GrimoireRuntime>.Transaction(session =>
                session
                    .QueryOptional<long>(_read)
                    .Bind(row =>
                        row.Match(IO.pure, () =>
                            IO.fail<long>(new NotFound("That sin doesn't exist."))
                        )
                    )
            )
        );

        result.ShouldFail().ShouldBeOfType<NotFound>().Message.ShouldBe("That sin doesn't exist.");
        this._env.Journal.Entries.ShouldContain("rollback");
    }

    [Fact]
    public async Task Fold_RunsThePureStepOverEveryRow()
    {
        this._env.Database.Returns(_read.Name, 1L, 2L, 3L);

        (
            await this._env.Run(
                Db<GrimoireRuntime>.Fold<long, long>(_read, 0, (sum, row) => sum + row)
            )
        )
            .ShouldSucceed()
            .ShouldBe(6L);
    }

    [Fact]
    public async Task CommandsHaveTheDatabaseToo()
    {
        this._env.Database.Returns(_read.Name, 7L);

        (await this._env.Run(Db<CommandRuntime>.QuerySingle<long>(_read)))
            .ShouldSucceed()
            .ShouldBe(7L);
    }

    [Fact]
    public async Task WriteReturning_RunsTheWriteOnce_AndReturnsItsRow()
    {
        this._env.Database.Returns(_returning.Name, 42L);

        (await this._env.Run(Db<GrimoireRuntime>.WriteReturning<long>(_returning)))
            .ShouldSucceed()
            .ShouldBe(42L);

        this._env.Journal.Entries.ShouldBe(["db Test.Insert"]);
    }

    [Fact]
    public async Task WriteReturning_IsNeverRetried()
    {
        this._env.Database.Returns(_returning.Name, 42L)
            .Fails(_returning.Name, Transient(_returning), 1);

        (await this._env.Run(Db<GrimoireRuntime>.WriteReturning<long>(_returning)))
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();

        this._env.Database.Calls.Count.ShouldBe(1);
    }

    [Fact]
    public async Task WriteReturning_GivenARead_IsADefect_AndNeverReachesTheDatabase()
    {
        this._env.Database.Returns(_read.Name, 7L);

        var error = await this
            ._env.Run(Db<GrimoireRuntime>.WriteReturning<long>(_read))
            .ShouldFail();

        error
            .Exception.ShouldBeSome()
            .ShouldBeOfType<InvariantViolationException>()
            .Message.ShouldContain("Test.Count");
        this._env.Database.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task WriteReturning_WithNoRow_IsADefect()
    {
        this._env.Database.Returns<long>(_returning.Name);

        (await this._env.Run(Db<GrimoireRuntime>.WriteReturning<long>(_returning)))
            .ShouldFail()
            .ShouldNotBeOfType<Unavailable>();
    }
}

public sealed class DatabaseRetryTests
{
    private static readonly Sql _read = Sql.Read("Test.Read", "SELECT 1");

    [Fact]
    public void TheReadSchedule_IsThreeRetries_UnderASecond()
    {
        var delays = DatabaseRetry.Reads.Run().Take(10).Select(delay => (double)delay).ToList();

        delays.Count.ShouldBe(3);
        delays[0].ShouldBeInRange(90, 110);
        delays[1].ShouldBeInRange(180, 220);
        delays[2].ShouldBeInRange(360, 440);
        delays.Sum().ShouldBeLessThan(1000);
        delays.ShouldNotBe([100d, 200d, 400d]);
    }

    [Fact]
    public void OnlyTransientUnavailable_IsRetried()
    {
        DatabaseRetry
            .IsTransient(
                DatabaseErrors.Classify(
                    new TimeoutException(),
                    _read,
                    false,
                    "db:5432",
                    CancellationToken.None
                )
            )
            .ShouldBeTrue();

        DatabaseRetry.IsTransient(new Unavailable("Discord could not be reached.")).ShouldBeFalse();
        DatabaseRetry.IsTransient(new Invalid("bad")).ShouldBeFalse();
        DatabaseRetry.IsTransient(new NotFound("gone")).ShouldBeFalse();
        DatabaseRetry.IsTransient(Error.New(new InvalidOperationException())).ShouldBeFalse();
    }
}
