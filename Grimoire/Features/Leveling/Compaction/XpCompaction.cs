// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Compaction;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;

namespace Grimoire.Features.Leveling.Compaction;

/// <summary>The XP compaction worker: folds each member's earned entries older than 30 days into one.</summary>
internal sealed class XpCompaction(GrimoireEnv env)
    : CompactionWorker<XpMember, XpSql.Candidate, XpSql.MemberTotal>(env, XpLedger.Value);

/// <summary>The XP ledger as compaction folds it: each member's earned and compacted entries.</summary>
public static class XpLedger
{
    public static CompactionLedger<XpMember, XpSql.Candidate, XpSql.MemberTotal> Value { get; } =
        new(
            "xp ledger",
            "XP",
            "member",
            TimeSpan.FromDays(30),
            XpSql.CompactionCandidates,
            candidate => candidate.Member,
            XpSql.Totals,
            total => (total.Member, total.Total),
            XpSql.Fold,
            new CompactionNames(
                Counter.XpCompacted,
                LevelingTelemetry.XpCompactedKind,
                "members",
                LevelingTelemetry.XpCompactionCheck
            )
        );
}
