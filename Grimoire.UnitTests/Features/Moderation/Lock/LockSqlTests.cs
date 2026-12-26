// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Functional.Data;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Lock.LockFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Lock;

/// <summary>Each lock statement works on its own table, and the processor's rows become the lock of their kind.</summary>
public sealed class LockSqlTests
{
    private const string Channels = "\"Settings\".\"ChannelLocks\"";
    private const string Threads = "\"Settings\".\"ThreadLocks\"";

    private static ChannelLock Channel => AChannelLock(new ItemState.Active(At), At.AddHours(2));

    private static ThreadLock Thread => AThreadLock(At.AddHours(2));

    public static TheoryData<string> ChannelStatements => new(Statements(true).Keys);

    public static TheoryData<string> ThreadStatements => new(Statements(false).Keys);

    private static Dictionary<string, Func<Sql>> Statements(bool channels) =>
        channels
            ? new()
            {
                ["expire"] = () => LockSql.ExpireChannel(Channel, At, None),
                ["remove"] = () =>
                    LockSql.RemoveChannel(Guild, TextId, new ModeratorId(30), None, At),
                ["stranded"] = () => LockSql.ExpireStrandedChannels(Guild, At),
            }
            : new()
            {
                ["expire"] = () => LockSql.ExpireThread(Thread, At, None),
                ["remove"] = () =>
                    LockSql.RemoveThread(Guild, ThreadId, new ModeratorId(30), None, At),
                ["stranded"] = () => LockSql.ExpireStrandedThreads(Guild, At),
            };

    [Theory]
    [MemberData(nameof(ChannelStatements))]
    public void A_channel_statement_works_on_the_channel_locks(string statement) =>
        Statements(true)[statement]().Text.ShouldContain(Channels);

    [Theory]
    [MemberData(nameof(ThreadStatements))]
    public void A_thread_statement_works_on_the_thread_locks(string statement) =>
        Statements(false)[statement]().Text.ShouldContain(Threads);

    [Fact]
    public void The_processors_read_takes_both_kinds()
    {
        var due = LockSql.Due(At, [Guild], 10).Text;

        due.ShouldContain(Channels);
        due.ShouldContain(Threads);
    }

    [Fact]
    public void A_stored_row_in_an_unknown_state_names_its_table()
    {
        Should
            .Throw<InvariantViolationException>(() =>
                (RecordOf(Channel) with { State = "Bogus" }).ToLock()
            )
            .Message.ShouldContain("ChannelLocks");
        Should
            .Throw<InvariantViolationException>(() =>
                (RecordOf(Thread) with { State = "Bogus" }).ToLock()
            )
            .Message.ShouldContain("ThreadLocks");
    }

    [Fact]
    public void A_due_channel_row_is_a_channel_lock_with_its_overwrite()
    {
        var row = Due("Channel", 8, 16);

        row.ChannelLock.ShouldBeSome()
            .ShouldBe(AChannelLock(new ItemState.Active(At), At.AddHours(2), 8, 16));
        row.ThreadLock.ShouldBe(None);
    }

    [Fact]
    public void A_due_channel_row_without_an_overwrite_had_none()
    {
        var channelLock = Due("Channel", null, null).ChannelLock.ShouldBeSome();

        (
            channelLock.PreviouslyAllowed.Permissions,
            channelLock.PreviouslyDenied.Permissions
        ).ShouldBe((0L, 0L));
    }

    [Fact]
    public void A_due_thread_row_is_a_thread_lock()
    {
        var row = Due("Thread", null, null);

        row.ThreadLock.ShouldBeSome().Channel.ShouldBe(TextId);
        row.ChannelLock.ShouldBe(None);
    }

    private static LockSql.DueRecord Due(string kind, long? allowed, long? denied) =>
        new(
            kind,
            Guild,
            TextId,
            At,
            null,
            new ModeratorId(30),
            At.AddHours(2),
            "Active",
            At,
            null,
            None,
            null,
            0,
            null,
            null,
            allowed,
            denied
        );
}
