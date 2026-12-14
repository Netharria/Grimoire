// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.Diagnostics;

internal sealed partial class DiagnosticsCommands
{
    internal sealed partial class IgnoreCommands
    {
        [JetBrains.Annotations.UsedImplicitly]
        [Command("Remove")]
        [Description("Include roles or members in the diagnostics again.")]
        public Task RemoveAsync(CommandContext ctx,
            [Parameter("items")] [Description("The roles or members to stop ignoring.")]
            params SnowflakeObject[] items)
            => runner.Run(ctx,
                (invocation, call) => IgnoreRequest.Validate(invocation, IgnoreInput.From(call, items),
                    DiagnosticsEmbeds.NothingToStopIgnoring),
                StopIgnoringForDiagnostics<CommandRuntime>.Run);
    }
}

/// <summary>
///     <c>/Diagnostics Ignore Remove</c>: one write. Saved names only the targets it took off, and is posted to the mod
///     log; a write that changed nothing says so, and isn't.
/// </summary>
public static class StopIgnoringForDiagnostics<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(IgnoreRequest request) =>
        Settings<RT>.Update<DiagnosticsIgnoreList, Seq<DiagnosticsTarget>>(request.Call, list =>
            {
                var (document, removed) = list.Remove(request.Targets);
                return Fin.Succ((document, toSeq(removed)));
            })
            .Map(write => write.Match(
                saved: removed => DiagnosticsEmbeds.Saved(request, removed, false),
                unchanged: () => Reply.Of(GrimoireColor.Yellow, DiagnosticsEmbeds.NotIgnored)));
}
