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
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using JetBrains.Annotations;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.Diagnostics;

internal sealed partial class DiagnosticsCommands
{
    /// <summary>
    ///     <c>/Diagnostics Ignore</c>: the roles and members the diagnostics leave out of Moderation's checks. Replies
    ///     publicly. Moderation's, so gated on it.
    /// </summary>
    [Command("Ignore")]
    [ModuleGate(Module.Moderation)]
    [Description("Manage the roles and members that the diagnostics leave out.")]
    internal sealed partial class IgnoreCommands(CommandRunner runner)
    {
        [UsedImplicitly]
        [Command("Add")]
        [Description(
            "Leave roles or members out of the diagnostics, e.g. moderators who may speak in locked channels.")]
        public Task AddAsync(CommandContext ctx,
            [Parameter("items")] [Description("The roles or members to ignore.")]
            params SnowflakeObject[] items)
            => runner.Run(ctx,
                (invocation, call) => IgnoreRequest.Validate(invocation, IgnoreInput.From(call, items),
                    DiagnosticsEmbeds.NothingToIgnore),
                IgnoreForDiagnostics<CommandRuntime>.Run);
    }
}

/// <summary>What the shell copied: the call, the roles and members it understood, and how many it couldn't.</summary>
public sealed record IgnoreInput(ModeratorCallInput Call, Seq<DiagnosticsTarget> Targets, int Skipped)
{
    /// <summary>A role (not @everyone) or a user becomes a target; anything else is counted as skipped.</summary>
    public static IgnoreInput From(ModeratorCallInput call, IEnumerable<SnowflakeObject> items)
    {
        var guild = call.Acting.Invoker.Guild.Value;
        var targets = items.Select(item => item switch
        {
            DiscordRole role when role.Id != guild => Some<DiagnosticsTarget>(
                new DiagnosticsTarget.Role(new RoleId(role.Id))),
            DiscordUser user => Some<DiagnosticsTarget>(new DiagnosticsTarget.Member(new UserId(user.Id))),
            _ => None
        }).ToArray();
        return new IgnoreInput(call, toSeq(targets).Somes(),
            targets.Count(target => target.IsNone));
    }
}

/// <summary>A change to the ignore list. Only <see cref="Validate" /> makes one, with at least one target.</summary>
public sealed record IgnoreRequest
{
    private IgnoreRequest(ModeratorCall call, Seq<DiagnosticsTarget> targets, int skipped)
    {
        Call = call;
        Targets = targets;
        Skipped = skipped;
    }

    public ModeratorCall Call { get; }
    public Seq<DiagnosticsTarget> Targets { get; }
    public int Skipped { get; }

    /// <summary>
    ///     Pure and applicative: the call, and at least one target, else <c>Invalid</c> with
    ///     <paramref name="noTargets" />.
    /// </summary>
    [System.Diagnostics.Contracts.Pure]
    public static Validation<Error, IgnoreRequest> Validate(Invocation invocation, IgnoreInput input,
        string noTargets) =>
        (ModeratorCall.Of(invocation, input.Call),
            input.Targets.IsEmpty
                ? Fail<Error, Seq<DiagnosticsTarget>>(new Invalid(noTargets))
                : Success<Error, Seq<DiagnosticsTarget>>(input.Targets))
        .Apply((call, targets) => new IgnoreRequest(call, targets, input.Skipped))
        .As();
}

/// <summary>
///     <c>/Diagnostics Ignore Add</c>: one write. Saved names only the targets it added, and is posted to the mod log;
///     a write that changed nothing says so, and isn't.
/// </summary>
public static class IgnoreForDiagnostics<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(IgnoreRequest request) =>
        Settings<RT>.Update<DiagnosticsIgnoreList, Seq<DiagnosticsTarget>>(request.Call, list =>
            {
                var (document, added) = list.Add(request.Targets);
                return Fin.Succ((document, toSeq(added)));
            })
            .Map(write => write.Match(
                added => DiagnosticsEmbeds.Saved(request, added, true),
                () => Reply.Of(GrimoireColor.Yellow, DiagnosticsEmbeds.AlreadyIgnored)));
}
