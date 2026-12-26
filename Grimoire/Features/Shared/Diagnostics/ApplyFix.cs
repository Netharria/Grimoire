// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>
///     Fix's work, shared by <c>/Diagnostics Fix</c> and <c>/Mutes Create</c>: plan from the layout (each module's
///     changes, and the repairs), write the plan's overwrites one at a time with the command's progress
///     shown, work out what's left from what was written, post the mod log line and the telemetry. Its milestones are
///     steps 2 and 3 of 3; the caller's step 1 is the reading.
/// </summary>
public static class ApplyFix<RT>
    where RT : Has<Eff<RT>, ICommandIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IGuildLogIO>
{
    /// <param name="modules">The rules of the modules Fix runs for.</param>
    /// <param name="repairs">The repairs' changes over a layout: over the layout read, then over the one Fix left.</param>
    public static Eff<RT, FixOutcome> Run(
        ModeratorCall call,
        GuildLayout layout,
        Seq<ModuleRules> modules,
        Func<GuildLayout, Seq<ChannelChange>> repairs,
        FixCaller caller
    )
    {
        var found = modules.Map(module => module.Analyze(layout));
        var plan = FixPlan.Of(layout, FixChanges.Of(layout, modules, repairs));
        var groups = FixSteps.Of(plan);
        return from results in Write(call, groups, caller)
            let after = layout.Apply(FixOutcome.Written(results))
            from left in CheckAgain(groups, after, modules, caller, found)
            let outcome = new FixOutcome(
                layout,
                modules,
                found,
                plan,
                results,
                after,
                left,
                FixPlan.Of(after, FixChanges.Of(after, modules, repairs))
            )
            from _ in Logged(call, caller, outcome)
            from __ in FixTelemetry<RT>.Fixed(outcome)
            select outcome;
    }

    /// <summary>Every write in order, with the milestone first and a counted update after each channel.</summary>
    private static Eff<RT, Seq<StepResult>> Write(
        ModeratorCall call,
        Seq<FixGroup> groups,
        FixCaller caller
    )
    {
        var total = FixSteps.Channels(groups);
        var channels = groups.Bind(group =>
            group.Channels.Map(channel => (Group: group, channel.Steps))
        );
        return Effect
            .When(total > 0, Command<RT>.Progress(caller.Title, ApplyFix.Updating(total)))
            .Bind(_ =>
                channels.Fold(
                    Eff<RT, (Seq<StepResult> Results, int Done)>.Pure(([], 0)),
                    (sofar, channel) =>
                        sofar.Bind(state =>
                            Next(call, caller, total, state, channel.Group, channel.Steps)
                        )
                )
            )
            .Map(state => state.Results);
    }

    /// <summary>One channel's writes, then the counted update.</summary>
    private static Eff<RT, (Seq<StepResult> Results, int Done)> Next(
        ModeratorCall call,
        FixCaller caller,
        int total,
        (Seq<StepResult> Results, int Done) state,
        FixGroup group,
        Seq<FixStep> steps
    ) =>
        Channel(call, caller, state.Results, group, steps)
            .Bind(results =>
                Command<RT>
                    .Progress(
                        caller.Title,
                        ApplyFix.Updated(state.Done + 1, total),
                        state.Done + 1,
                        total
                    )
                    .Map(_ => (results, state.Done + 1))
            );

    /// <summary>The channel's writes in order, each tried unless <c>FixSteps.Skip</c> says otherwise.</summary>
    private static Eff<RT, Seq<StepResult>> Channel(
        ModeratorCall call,
        FixCaller caller,
        Seq<StepResult> sofar,
        FixGroup group,
        Seq<FixStep> steps
    ) =>
        steps.Fold(Eff<RT, Seq<StepResult>>.Pure(sofar), (results, step) =>
            results.Bind(done =>
                FixSteps
                    .Skip(done, group, step)
                    .Match(
                        because =>
                            Eff<RT, Seq<StepResult>>.Pure(
                                done.Add(new StepResult.NotTried(step, because))
                            ),
                        () =>
                            Step(call.Guild, step, FixEmbeds.Reason(caller, call, step.Purposes))
                                .Map(done.Add)
                    )
            )
        );

    /// <summary>One write. A refusal, a gone channel or an outage is the step's result; anything else fails the command.</summary>
    private static Eff<RT, StepResult> Step(GuildId guild, FixStep step, string reason) =>
        Discord<RT>
            .SetOverwrite(guild, step.Channel.Id, step.Target, step.Value, reason)
            .Match(_ => Fin.Succ(new StepResult.Done(step).As()), Fin.Fail<StepResult>)
            .Bind(written =>
                written.Match(Eff<RT, StepResult>.Pure, error =>
                    FixSteps.IsResult(error)
                        ? Eff<RT, StepResult>.Pure(new StepResult.Failed(step, error))
                        : Eff<RT, StepResult>.Fail(error)
                )
            );

    /// <summary>The checks again over the layout as the writes left it; with nothing written, what was found.</summary>
    private static Eff<RT, Seq<PartFindings>> CheckAgain(
        Seq<FixGroup> groups,
        GuildLayout after,
        Seq<ModuleRules> modules,
        FixCaller caller,
        Seq<PartFindings> found
    ) =>
        groups.IsEmpty
            ? Eff<RT, Seq<PartFindings>>.Pure(found)
            : Command<RT>
                .Progress(caller.Title, ApplyFix.CheckingAgain)
                .Bind(_ => DiagnosticsScan<RT>.Run(after, modules, caller.Title));

    /// <summary>The mod log line, when a write succeeded.</summary>
    private static Eff<RT, Unit> Logged(ModeratorCall call, FixCaller caller, FixOutcome outcome) =>
        Effect.When(
            outcome.ChannelsChanged > 0,
            GuildLogs<RT>.Post(ApplyFix.Logged(call, caller, outcome))
        );
}

/// <summary>Every change Fix makes over a layout. Pure.</summary>
public static class FixChanges
{
    /// <summary>Every change Fix makes over a layout: each module's, then the repairs.</summary>
    [Pure]
    public static Seq<ChannelChange> Of(
        GuildLayout layout,
        Seq<ModuleRules> modules,
        Func<GuildLayout, Seq<ChannelChange>> repairs
    ) => modules.Bind(module => module.Changes(layout)) + repairs(layout);
}

public static class ApplyFix
{
    public const string CheckingAgain = "Step 3 of 3: checking again…";

    /// <summary>
    ///     The mod log line, with no channel names: "@admin ran `/Diagnostics Fix`: updated 15 channels so mutes and
    ///     locks keep working; 2 channels couldn't be updated. 1 problem is left to fix by hand."
    /// </summary>
    [Pure]
    public static GuildLogMessage Logged(ModeratorCall call, FixCaller caller, FixOutcome outcome)
    {
        var failed = outcome.Failures.Count;
        var byHand = FixEmbeds.ByHand(outcome);
        var text =
            $"<@{call.Acting.Moderator.Value}> ran `{caller.Command}`: updated "
            + $"{DiagnosticsEmbeds.Count(outcome.ChannelsChanged, "channel")}{FixEmbeds.SoThat(outcome)}"
            + (
                failed > 0
                    ? $"; {DiagnosticsEmbeds.Count(failed, "channel")} couldn't be updated."
                    : "."
            )
            + (
                byHand > 0
                    ? $" {DiagnosticsEmbeds.Count(byHand, "problem")} {(byHand == 1 ? "is" : "are")} left to fix by hand."
                    : string.Empty
            );
        return GuildLogMessage.Text(
            call.Guild,
            GuildLogType.Moderation,
            call.At,
            text,
            GrimoireColor.Purple
        );
    }

    [Pure]
    public static string Updated(int done, int total) => $"Updated {done} of {total} channels…";

    [Pure]
    public static string Updating(int channels) =>
        $"Step 2 of 3: updating {DiagnosticsEmbeds.Count(channels, "channel")}…";
}

/// <summary>The command that runs Fix: its progress title and its name in the audit log and the mod log.</summary>
public sealed record FixCaller(string Title, string Command);
