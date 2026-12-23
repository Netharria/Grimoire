// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.Compaction;

/// <summary>A ledger's compaction telemetry names.</summary>
/// <param name="Counter">The counter of folded rows and keys.</param>
/// <param name="KindTag">The counter's tag saying which: <c>rows</c> or <see cref="KeyLabel" />.</param>
/// <param name="KeyLabel">The kind tag's value for keys: "members".</param>
/// <param name="CheckTag">The item span's tag saying whether the totals matched.</param>
public sealed record CompactionNames(
    Counter Counter,
    string KindTag,
    string KeyLabel,
    string CheckTag
);

/// <summary>Compaction's counters and span tags, under each ledger's own names.</summary>
public static class CompactionTelemetry<RT>
    where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>Whether the last batch's totals matched, on the item span.</summary>
    public static Eff<RT, Unit> Checked(CompactionNames names, bool matched) =>
        Telemetry<RT>.Tag(Tags.Of((names.CheckTag, matched ? "matched" : "mismatched")));

    /// <summary>The rows and keys a committed batch folded.</summary>
    public static Eff<RT, Unit> Compacted(CompactionNames names, int keys, int rows) =>
        from _ in Effect.When(
            rows > 0,
            Telemetry<RT>.Add(names.Counter, rows, Tags.Of((names.KindTag, "rows")))
        )
        from __ in Effect.When(
            keys > 0,
            Telemetry<RT>.Add(names.Counter, keys, Tags.Of((names.KindTag, names.KeyLabel)))
        )
        select unit;
}
