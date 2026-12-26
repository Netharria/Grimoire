// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Compaction;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;

namespace Grimoire.Features.CustomCommands.Compaction;

/// <summary>The command usage compaction worker: folds each member's uses of a command older than 366 days into one.</summary>
internal sealed class UsageCompaction(GrimoireEnv env)
    : CompactionWorker<UsageKey, CustomCommandSql.Candidate, CustomCommandSql.KeyTotal>(
        env,
        UsageLedger.Value
    );

/// <summary>
///     The command usage ledger as compaction folds it: each member's uses of a command. Uses stay one row each for
///     longer than any count that reads them by date.
/// </summary>
public static class UsageLedger
{
    public static CompactionLedger<
        UsageKey,
        CustomCommandSql.Candidate,
        CustomCommandSql.KeyTotal
    > Value { get; } =
        new(
            "command usage",
            "Command usage",
            "member command",
            TimeSpan.FromDays(366),
            CustomCommandSql.CompactionCandidates,
            candidate => candidate.Key,
            CustomCommandSql.UseTotals,
            total => (total.Key, total.Total),
            CustomCommandSql.FoldUses,
            new CompactionNames(
                Counter.CustomCommandUsageCompacted,
                CustomCommandTelemetry.CustomCommandCompactedKind,
                "keys",
                CustomCommandTelemetry.CustomCommandCompactionCheck
            )
        );
}
