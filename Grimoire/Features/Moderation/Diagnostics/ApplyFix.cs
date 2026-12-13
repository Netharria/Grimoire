// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.Diagnostics;

/// <summary>The command that runs Fix: its progress title and its name in the audit log and the mod log.</summary>
public sealed record FixCaller(string Title, string Command);

/// <summary>
///     Fix's work, shared by <c>/Diagnostics Fix</c> and <c>/Mutes Create</c>: plan from the layout, write the plan's
///     overwrites one at a time with the command's progress shown, work out what's left from what was written, post the
///     mod log line and the telemetry. Its milestones are steps 2 and 3 of 3; the caller's step 1 is the reading.
/// </summary>
public static class ApplyFix<RT>
    where RT : Has<Eff<RT>, ICommandIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, ILogIO>, Has<Eff<RT>, ITelemetryIO>,
    Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IGuildLogIO>
{
    public static Eff<RT, FixOutcome> Run(ModeratorCall call, GuildLayout layout, Option<RoleId> muteRole,
        DiagnosticsIgnoreList ignores, FixCaller caller)
    {
        var found = ModerationDiagnostics.Analyze(layout, muteRole, ignores);
        var plan = FixPlan.Of(layout, MuteRoleState.Of(muteRole, layout));
        var groups = FixSteps.Of(plan);
        return
            from results in Write(call, groups, caller)
            let after = layout.Apply(FixOutcome.Written(results))
            from left in CheckAgain(groups, after, muteRole, ignores, caller, found)
            let outcome = new FixOutcome(layout, found, plan, results, after, left,
                FixPlan.Of(after, MuteRoleState.Of(muteRole, after)))
            from _ in Logged(call, caller, outcome)
            from __ in ModerationDiagnosticsTelemetry<RT>.Fixed(outcome)
            select outcome;
    }

    /// <summary>Every write in order, with the milestone first and a counted update after each channel.</summary>
    private static Eff<RT, Seq<StepResult>> Write(ModeratorCall call, Seq<FixGroup> groups, FixCaller caller)
    {
        var total = FixSteps.Channels(groups);
        var reason = FixEmbeds.Reason(caller, call);
        var channels = groups.Bind(group => group.Channels.Map(channel => (Group: group, channel.Steps)));
        return Effect.When(total > 0, Command<RT>.Progress(caller.Title, FixEmbeds.Updating(total)))
            .Bind(_ => channels.Fold(Eff<RT, (Seq<StepResult> Results, int Done)>.Pure(([], 0)),
                (sofar, channel) => sofar.Bind(state =>
                    Channel(call.Guild, state.Results, channel.Group, channel.Steps, reason)
                        .Bind(results => Command<RT>.Progress(caller.Title,
                                FixEmbeds.Updated(state.Done + 1, total), state.Done + 1, total)
                            .Map(_ => (results, state.Done + 1))))))
            .Map(state => state.Results);
    }

    /// <summary>The channel's writes in order, each tried unless <c>FixSteps.Skip</c> says otherwise.</summary>
    private static Eff<RT, Seq<StepResult>> Channel(GuildId guild, Seq<StepResult> sofar, FixGroup group,
        Seq<FixStep> steps, string reason) =>
        steps.Fold(Eff<RT, Seq<StepResult>>.Pure(sofar), (results, step) => results.Bind(done =>
            FixSteps.Skip(done, group, step).Match(
                Some: because => Eff<RT, Seq<StepResult>>.Pure(done.Add(new StepResult.NotTried(step, because))),
                None: () => Step(guild, step, reason).Map(done.Add))));

    /// <summary>One write. A refusal, a gone channel or an outage is the step's result; anything else fails the command.</summary>
    private static Eff<RT, StepResult> Step(GuildId guild, FixStep step, string reason) =>
        Discord<RT>.SetOverwrite(guild, step.Channel.Id, step.Target, step.Value, reason)
            .Match(Succ: _ => Fin.Succ<StepResult>(new StepResult.Done(step)), Fail: Fin.Fail<StepResult>)
            .Bind(written => written.Match(
                Succ: Eff<RT, StepResult>.Pure,
                Fail: error => FixSteps.IsResult(error)
                    ? Eff<RT, StepResult>.Pure(new StepResult.Failed(step, error))
                    : Eff<RT, StepResult>.Fail(error)));

    /// <summary>The checks again over the layout as the writes left it; with nothing written, what was found.</summary>
    private static Eff<RT, DiagnosticsResult> CheckAgain(Seq<FixGroup> groups, GuildLayout after,
        Option<RoleId> muteRole, DiagnosticsIgnoreList ignores, FixCaller caller, DiagnosticsResult found) =>
        groups.IsEmpty
            ? Eff<RT, DiagnosticsResult>.Pure(found)
            : Command<RT>.Progress(caller.Title, FixEmbeds.CheckingAgain)
                .Bind(_ => ModerationDiagnostics<RT>.Check(after, muteRole, ignores, caller.Title));

    /// <summary>The mod log line, when a write succeeded.</summary>
    private static Eff<RT, Unit> Logged(ModeratorCall call, FixCaller caller, FixOutcome outcome) =>
        Effect.When(outcome.ChannelsChanged > 0, GuildLogs<RT>.Post(FixEmbeds.Logged(call, caller, outcome)));
}
