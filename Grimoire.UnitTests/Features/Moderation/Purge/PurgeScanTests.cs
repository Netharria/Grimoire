// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Purge;
using Grimoire.Functional.Discord;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Purge;

/// <summary>The pure scan, cut-off and batching of <c>/Purge</c>.</summary>
public sealed class PurgeScanTests
{
    private static readonly ChannelId _channel = new(20);
    private static readonly UserId _author1 = new(100);
    private static readonly UserId _author2 = new(200);
    private static readonly DateTimeOffset _cutoff = PurgeWindow.Cutoff(At);

    private static PurgeTarget Everyone => new PurgeTarget.Everyone();

    private static PurgeTarget TheAuthor(UserId id) => new PurgeTarget.Author(User(id));

    private static PurgeCount Count(int count) => PurgeCount.Of(count).ShouldSucceed();

    private static MessageSnapshot Message(ulong id, UserId author, DateTimeOffset? at = null) =>
        new(new MessageId(id), _channel, Guild, author, "text", at ?? At.AddMinutes(-1), None, []);

    /// <summary>Messages newest first, with ids counting down from <paramref name="newest" />.</summary>
    private static Seq<MessageSnapshot> Page(
        ulong newest,
        int count,
        Func<int, UserId>? author = null
    ) =>
        toSeq(
            Enumerable
                .Range(0, count)
                .Select(i => Message(newest - (ulong)i, author?.Invoke(i) ?? _author1))
        );

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(1000, true)]
    [InlineData(1001, false)]
    public void Count_IsOneToAThousand(int count, bool valid)
    {
        var result = PurgeCount.Of(count);

        if (valid)
            result.ShouldSucceed().Value.ShouldBe(count);
        else
            result.ShouldFail().ShouldBeOfType<Invalid>().Message.ShouldBe(PurgeCount.OutOfRange);
    }

    [Fact]
    public void Cutoff_IsFourteenDaysLessFiveMinutes() =>
        PurgeWindow.Cutoff(At).ShouldBe(At - TimeSpan.FromDays(14) + TimeSpan.FromMinutes(5));

    [Fact]
    public void AMessageAtTheCutoff_StopsTheScan_AndOneATickAfterIsTaken()
    {
        var scan = PurgeScan.Step(
            PurgeScan.Start(Everyone, Count(5), None),
            [
                Message(3, _author1, _cutoff.AddTicks(1)),
                Message(2, _author1, _cutoff),
                Message(1, _author1),
            ],
            _cutoff
        );

        scan.Found.ShouldBe([new MessageId(3)]);
        scan.Stop.ShouldBe(PurgeStop.Age);
    }

    [Fact]
    public void Everyone_AsksForTheCount_UpToAHundred()
    {
        PurgeScan
            .Start(Everyone, Count(5), None)
            .NextPage.ShouldBe(Some((Option<MessageId>.None, 5)));
        PurgeScan
            .Start(Everyone, Count(250), None)
            .NextPage.ShouldBe(Some((Option<MessageId>.None, 100)));
    }

    [Fact]
    public void Everyone_ReadsTwoHundredAndFifty_AsAHundred_AHundred_AndFifty()
    {
        var scan = PurgeScan.Start(Everyone, Count(250), None);
        var limits = new List<int>();
        var newest = 1000UL;
        while (scan.NextPage.Case is ValueTuple<Option<MessageId>, int>(var before, var limit))
        {
            limits.Add(limit);
            before.ShouldBe(scan.Before);
            scan = PurgeScan.Step(scan, Page(newest, limit), _cutoff);
            newest -= (ulong)limit;
        }

        limits.ShouldBe([100, 100, 50]);
        scan.Found.Count.ShouldBe(250);
        scan.Stop.ShouldBe(PurgeStop.Count);
        scan.Before.ShouldBe(new MessageId(751));
    }

    [Fact]
    public void AShortPage_IsTheEndOfTheChannel()
    {
        var scan = PurgeScan.Step(PurgeScan.Start(Everyone, Count(50), None), Page(10, 3), _cutoff);

        scan.Found.Count.ShouldBe(3);
        scan.Stop.ShouldBe(PurgeStop.End);
        scan.NextPage.ShouldBe(None);
    }

    [Fact]
    public void AnEmptyChannel_EndsAtOnce()
    {
        var scan = PurgeScan.Step(PurgeScan.Start(Everyone, Count(10), None), [], _cutoff);

        scan.Found.ShouldBeEmpty();
        scan.Stop.ShouldBe(PurgeStop.End);
    }

    [Fact]
    public void Age_StopsMidPage_KeepingTheNewerMessages()
    {
        var scan = PurgeScan.Step(
            PurgeScan.Start(Everyone, Count(10), None),
            [
                Message(5, _author1),
                Message(4, _author1),
                Message(3, _author1, At.AddDays(-20)),
                Message(2, _author1),
            ],
            _cutoff
        );

        scan.Found.ShouldBe([new MessageId(5), new MessageId(4)]);
        scan.Stop.ShouldBe(PurgeStop.Age);
    }

    [Fact]
    public void AStoppedScan_IsReturnedAsItIs()
    {
        var stopped = PurgeScan.Step(
            PurgeScan.Start(Everyone, Count(1), None),
            Page(10, 1),
            _cutoff
        );

        PurgeScan.Step(stopped, Page(9, 1), _cutoff).ShouldBe(stopped);
    }

    [Fact]
    public void TheStart_IsTheNextPagesBefore()
    {
        var scan = PurgeScan.Start(Everyone, Count(5), new MessageId(99));

        scan.NextPage.ShouldBe(Some((Some(new MessageId(99)), 5)));
    }

    [Fact]
    public void Author_CountsOnlyTheirs_AndReadsWholePages()
    {
        var start = PurgeScan.Start(TheAuthor(_author1), Count(3), None);
        start.NextPage.ShouldBe(Some((Option<MessageId>.None, 100)));

        var scan = PurgeScan.Step(
            start,
            Page(10, 10, i => i % 2 == 0 ? _author1 : _author2),
            _cutoff
        );

        scan.Found.ShouldBe([new MessageId(10), new MessageId(8), new MessageId(6)]);
        scan.Scanned.ShouldBe(5);
        scan.Stop.ShouldBe(PurgeStop.Count);
    }

    [Fact]
    public void Author_StopsAtAThousandRead()
    {
        var scan = PurgeScan.Start(TheAuthor(_author1), Count(10), None);
        var newest = 5000UL;
        var pages = 0;
        while (scan.NextPage.Case is ValueTuple<Option<MessageId>, int>(_, var limit))
        {
            scan = PurgeScan.Step(
                scan,
                Page(newest, limit, i => i == 0 && pages == 0 ? _author1 : _author2),
                _cutoff
            );
            newest -= (ulong)limit;
            pages++;
        }

        pages.ShouldBe(10);
        scan.Scanned.ShouldBe(PurgeScan.UserScanLimit);
        scan.Found.ShouldBe([new MessageId(5000)]);
        scan.Stop.ShouldBe(PurgeStop.ScanLimit);
    }

    [Fact]
    public void Author_StopsAtTheCutoff_EvenAtAnotherAuthorsMessage()
    {
        var scan = PurgeScan.Step(
            PurgeScan.Start(TheAuthor(_author1), Count(10), None),
            [Message(3, _author1), Message(2, _author2, At.AddDays(-20)), Message(1, _author1)],
            _cutoff
        );

        scan.Found.ShouldBe([new MessageId(3)]);
        scan.Stop.ShouldBe(PurgeStop.Age);
    }

    /// <summary>A webhook's message (a PluralKit proxy) is the webhook's, not its member's.</summary>
    [Fact]
    public void Author_IsMatchedById_NotThroughAWebhook()
    {
        var webhook = new UserId(900);

        var scan = PurgeScan.Step(
            PurgeScan.Start(TheAuthor(_author1), Count(10), None),
            [Message(3, webhook), Message(2, _author1), Message(1, BotId)],
            _cutoff
        );

        scan.Found.ShouldBe([new MessageId(2)]);
        PurgeScan
            .Step(PurgeScan.Start(TheAuthor(BotId), Count(10), None), [Message(1, BotId)], _cutoff)
            .Found.ShouldBe([new MessageId(1)]);
    }

    [Theory]
    [InlineData(0, new int[0])]
    [InlineData(1, new[] { 1 })]
    [InlineData(2, new[] { 2 })]
    [InlineData(100, new[] { 100 })]
    [InlineData(101, new[] { 100, 1 })]
    [InlineData(250, new[] { 100, 100, 50 })]
    public void Batches_AreAHundredAtMost_AndOneIsASingle(int count, int[] sizes)
    {
        var batches = PurgeBatches.Of(Ids(count), None);

        batches.Map(batch => batch.Messages.Count).ShouldBe(toSeq(sizes));
        batches
            .ForAll(batch => batch is PurgeBatch.Single == (batch.Messages.Count == 1))
            .ShouldBeTrue();
    }

    [Fact]
    public void Batches_KeepTheNewestFirst()
    {
        var batches = PurgeBatches.Of(Ids(101), None);

        batches.Head.ShouldBeSome().Messages.Head.ShouldBe(Some(new MessageId(1000)));
        batches.Last.ShouldBeSome().ShouldBe(new PurgeBatch.Single(new MessageId(900)));
    }

    [Fact]
    public void TheCommandsMessage_LeadsTheFirstBatch_Uncounted()
    {
        var command = new MessageId(2000);

        var batches = PurgeBatches.Of(Ids(3), command);

        var bulk = batches.ShouldHaveSingleItem().ShouldBeOfType<PurgeBatch.Bulk>();
        bulk.Messages.Head.ShouldBe(Some(command));
        PurgeBatches.Counted(bulk, command).ShouldBe(3);
    }

    [Fact]
    public void TheCommandsMessage_Alone_IsASingle()
    {
        var command = new MessageId(2000);

        var single = PurgeBatches.Of([], command).ShouldHaveSingleItem();

        single.ShouldBe(new PurgeBatch.Single(command));
        PurgeBatches.Counted(single, command).ShouldBe(0);
    }

    private static Seq<MessageId> Ids(int count) =>
        toSeq(Enumerable.Range(0, count).Select(i => new MessageId(1000 - (ulong)i)));
}
