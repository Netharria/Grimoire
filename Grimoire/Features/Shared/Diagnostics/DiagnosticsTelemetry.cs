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
using System.Text.RegularExpressions;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>The diagnostics' tag values. Every value is bounded. Pure.</summary>
public static partial class DiagnosticsTelemetry
{
    /// <summary>A problem's kind as the counter tags it: <c>MuteRoleAboveBot</c> becomes <c>mute_role_above_bot</c>.</summary>
    [Pure]
    public static string KindOf<T>(T kind) where T : struct, Enum =>
        Words().Replace(kind.ToString(), "_$1").ToLowerInvariant();

    [GeneratedRegex("(?<=[a-z])([A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex Words();
}

public static class DiagnosticsTelemetry<RT> where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>The totals and each module's tags on the root span, and each problem counted by its kind.</summary>
    public static Eff<RT, Unit> Diagnosed(Diagnosis diagnosis) =>
        from _ in Telemetry<RT>.Tag(diagnosis.Modules.Fold(Tags.Of(
                (TelemetryNames.DiagnosticsAutomatic, diagnosis.Automatic),
                (TelemetryNames.DiagnosticsByHand, diagnosis.Problems - diagnosis.Automatic),
                (TelemetryNames.DiagnosticsFixChannels, diagnosis.FixChannels)),
            (tags, module) => tags.Add(module.Embed.Tags)))
        from __ in Counted(diagnosis.Modules.Bind(module => module.Embed.Kinds))
        select unit;

    private static Eff<RT, Unit> Counted(Seq<string> kinds) =>
        kinds.Fold(Effect.Done<RT>(), (counted, kind) => counted.Bind(_ =>
            Telemetry<RT>.Count(Counter.DiagnosticsFindings, Tags.Of((TelemetryNames.DiagnosticsKind, kind)))));
}
