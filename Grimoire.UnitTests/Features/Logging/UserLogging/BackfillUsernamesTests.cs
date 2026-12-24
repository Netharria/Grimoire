// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.UserLogging;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Logging.UserLogging;

/// <summary>The username backfill: its decisions, and the run against the fake runtime.</summary>
public sealed class BackfillUsernamesTests
{
    private readonly TestEnv _env = new();

    private Seq<string> Outcomes =>
        this
            ._env.Telemetry.Counts.Filter(count => count.Counter == Counter.UsernameBackfill)
            .Choose(count =>
                count.Tags.Find(UserLogTelemetry.BackfillOutcomeTag).Map(value => (string)value)
            );

    private static Seq<UserId> Ids(int first, int count) =>
        toSeq(Enumerable.Range(first, count).Select(id => new UserId((ulong)id)));

    private void Named(UserId id, string username) =>
        this._env.Discord.Has(User(id) with { Username = Username.FromDiscord(username) });

    [Theory]
    [InlineData("someone", 1, BackfillOutcome.Recorded)]
    [InlineData("deleted_user_5a1b", 1, BackfillOutcome.Deleted)]
    [InlineData("someone", 0, BackfillOutcome.Unchanged)]
    [InlineData("deleted_user_5a1b", 0, BackfillOutcome.Unchanged)]
    public void Outcome(string username, int rows, BackfillOutcome outcome) =>
        BackfillUsernames.Outcome(Username.FromDiscord(username), rows).ShouldBe(outcome);

    [Fact]
    public void EveryOutcome_HasATag() =>
        Enum.GetValues<BackfillOutcome>()
            .Select(UserLogTelemetry.TagOf)
            .ShouldBe(["recorded", "deleted", "unchanged", "unknown"]);

    [Fact]
    public async Task EachUser_IsAsked_Recorded_AndCounted()
    {
        this.Named(new UserId(41), "known");
        this.Named(new UserId(42), "deleted_user_1");
        this._env.Database.Returns(
            UserLogSql.UnnamedName,
            new UserId(41),
            new UserId(42),
            new UserId(43)
        );
        this._env.Database.Affects(UserLogSql.LockName, 1);
        this._env.Database.Affects(UserLogSql.RecordUsernameName, 1);

        (await this._env.Run(BackfillUsernames<GrimoireRuntime>.Page(new UserId(0))))
            .ShouldSucceed()
            .ShouldBe(None);

        this.Outcomes.ShouldBe(["recorded", "deleted", "unknown"]);
        this._env.Database.Calls.Count(call => call.Name == UserLogSql.RecordUsernameName)
            .ShouldBe(2);
    }

    [Fact]
    public void AFullPage_GivesItsLastUser_AndAShortPage_Ends()
    {
        BackfillUsernames.Next(Ids(1, 3), 3).ShouldBe(Some(new UserId(3)));
        BackfillUsernames.Next(Ids(1, 2), 3).ShouldBe(None);
        BackfillUsernames.Next([], 3).ShouldBe(None);
    }

    /// <summary>A page reads only users after the cursor, at most one batch, and hands back where the next begins.</summary>
    [Fact]
    public async Task APage_ReadsAfterTheCursor_AndReturnsTheNext()
    {
        this._env.Database.Returns(
            UserLogSql.UnnamedName,
            Ids(101, BackfillUsernames<GrimoireRuntime>.Batch).ToArray()
        );

        var next = await this
            ._env.Run(BackfillUsernames<GrimoireRuntime>.Page(new UserId(100)))
            .ShouldSucceed();

        next.ShouldBe(Some(new UserId(100 + (ulong)BackfillUsernames<GrimoireRuntime>.Batch)));
        var read = this
            ._env.Database.Calls.Single(call => call.Name == UserLogSql.UnnamedName)
            .Parameters!;
        read.GetType().GetProperty("After")!.GetValue(read).ShouldBe(new UserId(100));
        read.GetType()
            .GetProperty("Batch")!
            .GetValue(read)
            .ShouldBe(BackfillUsernames<GrimoireRuntime>.Batch);
        this.Outcomes.Count.ShouldBe(BackfillUsernames<GrimoireRuntime>.Batch);
    }

    [Fact]
    public async Task AFailureOtherThanUnknown_FailsThePage()
    {
        this._env.Database.Returns(UserLogSql.UnnamedName, new UserId(41), new UserId(42));
        this._env.Discord.Fails("Discord.GetUser", new Unavailable("down"));

        (await this._env.Run(BackfillUsernames<GrimoireRuntime>.Page(new UserId(0))))
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();
        this.Outcomes.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnUnknownUser_IsSkipped_AndThePageGoesOn()
    {
        this.Named(new UserId(42), "known");
        this._env.Database.Returns(UserLogSql.UnnamedName, new UserId(41), new UserId(42));
        this._env.Database.Affects(UserLogSql.LockName, 1);
        this._env.Database.Affects(UserLogSql.RecordUsernameName, 1);

        await this._env.Run(BackfillUsernames<GrimoireRuntime>.Page(new UserId(0))).ShouldSucceed();

        this.Outcomes.ShouldBe(["unknown", "recorded"]);
    }

    /// <summary>A deleted account is recorded under the placeholder Discord gives it.</summary>
    [Fact]
    public async Task ADeletedAccount_IsRecordedAsNamed()
    {
        this.Named(new UserId(41), "deleted_user_1");
        this._env.Database.Returns(UserLogSql.UnnamedName, new UserId(41));
        this._env.Database.Affects(UserLogSql.LockName, 1);
        this._env.Database.Affects(UserLogSql.RecordUsernameName, 1);

        await this._env.Run(BackfillUsernames<GrimoireRuntime>.Page(new UserId(0))).ShouldSucceed();

        var record = this
            ._env.Database.Calls.Single(call => call.Name == UserLogSql.RecordUsernameName)
            .Parameters!;
        record
            .GetType()
            .GetProperties()
            .Select(property => property.GetValue(record)?.ToString())
            .ShouldContain("deleted_user_1");
    }

    /// <summary>One page a tick, from where the last stopped; after a short page the ticks read nothing.</summary>
    [Fact]
    public async Task TheWorker_ReadsAPageATick_UntilAShortPage()
    {
        var batch = BackfillUsernames<GrimoireRuntime>.Batch;
        this._env.Database.Returns(UserLogSql.UnnamedName, sql =>
            (
                (UserId)sql.Parameters!.GetType().GetProperty("After")!.GetValue(sql.Parameters)!
            ).Value == 0
                ? Ids(1, batch)
                : Ids(batch + 1, 2)
        );
        var worker = new UsernameBackfill(this._env.Env);

        foreach (var _ in Enumerable.Range(0, 3))
            await worker.RunTickAsync(CancellationToken.None);

        this._env.Database.Calls.Filter(call => call.Name == UserLogSql.UnnamedName)
            .Map(call =>
                (UserId)call.Parameters!.GetType().GetProperty("After")!.GetValue(call.Parameters)!
            )
            .ShouldBe([new UserId(0), new UserId((ulong)batch)]);
    }

    /// <summary>A failed page is read again from the same place on the next tick.</summary>
    [Fact]
    public async Task AFailedPage_IsReadAgain_OnTheNextTick()
    {
        this._env.Database.Returns(UserLogSql.UnnamedName, new UserId(41));
        this._env.Discord.Fails("Discord.GetUser", new Unavailable("down"), 1);
        var worker = new UsernameBackfill(this._env.Env);

        await worker.RunTickAsync(CancellationToken.None);
        this._env.Clock.Advance(TimeSpan.FromMinutes(1));
        await worker.RunTickAsync(CancellationToken.None);

        this._env.Database.Calls.Count(call => call.Name == UserLogSql.UnnamedName).ShouldBe(2);
        this.Outcomes.ShouldBe(["unknown"]);
    }
}
