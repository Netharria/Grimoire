// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Capabilities;
using LanguageExt;
using static LanguageExt.Prelude;

namespace Grimoire.TestShared;

internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => this._now;

    public void Advance(TimeSpan by) => this._now += by;
}

internal static class AlertTestHelpers
{
    /// <summary>
    ///     How a batch merges into what's already there, one rule in C# (<c>PendingWarning.Merge</c>) and one in SQL
    ///     (<c>AlertSql.Add</c>): the stored warning, the arriving one, and the result.
    /// </summary>
    public static readonly (
        string Name,
        PendingWarning Stored,
        PendingWarning Arriving,
        PendingWarning Merged
    )[] MergeCases = BuildMergeCases();

    public static Alert Warning(
        AlertType type = AlertType.SlowCommand,
        string? discriminator = "level",
        ulong? guild = 1,
        Exception? exception = null
    ) =>
        new()
        {
            Severity = AlertSeverity.Warning,
            Type = type,
            Discriminator = Optional(discriminator),
            Message = "message",
            Exception = Optional(exception),
            Guild = Optional(guild).Map(id => new GuildId(id)),
        };

    public static Alert Urgent(
        AlertType type = AlertType.UnhandledException,
        string? discriminator = null,
        string message = "it broke",
        Exception? exception = null
    ) =>
        Warning(type, discriminator, null, exception) with
        {
            Severity = AlertSeverity.Urgent,
            Message = message,
        };

    /// <summary>Throws and catches so the exception has a stack trace, like a real one.</summary>
    public static Exception Thrown(Func<Exception> create)
    {
        try
        {
            throw create();
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    /// <summary>A pending warning of one key, with the guilds given, in order.</summary>
    public static PendingWarning Pending(
        int count,
        DateTimeOffset first,
        DateTimeOffset last,
        params ulong[] guilds
    ) =>
        new(
            AlertKey.Of(AlertType.GuildIssue, Some("code"), None),
            AlertType.GuildIssue,
            Some("code"),
            None,
            "sample",
            Count(count),
            first,
            last,
            toSeq(guilds).Map(id => new GuildId(id))
        );

    public static OccurrenceCount Count(int count) => OccurrenceCount.From(count).ShouldSucceed();

    private static (string, PendingWarning, PendingWarning, PendingWarning)[] BuildMergeCases()
    {
        var t0 = new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);
        var t1 = t0.AddMinutes(1);
        var t2 = t0.AddMinutes(2);
        var many = Enumerable.Range(1, 15).Select(id => (ulong)id).ToArray();
        var more = Enumerable.Range(10, 15).Select(id => (ulong)id).ToArray();
        return
        [
            (
                "counts add, times widen",
                Pending(2, t1, t1, 1),
                Pending(3, t0, t2, 1),
                Pending(5, t0, t2, 1)
            ),
            (
                "stored guilds first, then new ones",
                Pending(1, t0, t0, 3, 1),
                Pending(1, t1, t1, 2, 1),
                Pending(2, t0, t1, 3, 1, 2)
            ),
            ("no guilds", Pending(1, t0, t0), Pending(1, t1, t1, 4), Pending(2, t0, t1, 4)),
            (
                "stored times widen",
                Pending(1, t0, t2, 1),
                Pending(1, t1, t1, 1),
                Pending(2, t0, t2, 1)
            ),
            (
                "guilds stop at 20",
                Pending(1, t0, t0, many),
                Pending(1, t1, t1, more),
                Pending(2, t0, t1, [.. Enumerable.Range(1, 20).Select(id => (ulong)id)])
            ),
        ];
    }
}
