// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>The plan's edits as writes, in order, and the rules for which to try. Pure.</summary>
public static class FixSteps
{
    /// <summary>
    ///     The plan's edits as writes, in the plan's order: each category with its synced channels, category first,
    ///     then the other channels, in the layout's order; in each channel the bot's overwrite, then the others.
    /// </summary>
    [Pure]
    public static Seq<FixGroup> Of(FixPlan plan) =>
        toSeq(
            plan.Edits.Map(edit => new FixStep(
                    edit.Channel,
                    edit.FixedAt,
                    edit.Target,
                    edit.Before,
                    edit.After,
                    edit.Purposes
                ))
                .GroupBy(step => step.FixedAt)
                .Select(group => new FixGroup(
                    group.Key,
                    toSeq(
                        group
                            .GroupBy(step => step.Channel.Id)
                            .Select(channel =>
                                (
                                    channel.First().Channel,
                                    toSeq(
                                        channel.OrderBy(step =>
                                            step.Target is OverwriteTarget.Member ? 0 : 1
                                        )
                                    )
                                )
                            )
                    )
                ))
        );

    /// <summary>The distinct channels with a write.</summary>
    [Pure]
    public static int Channels(Seq<FixGroup> groups) => groups.Sum(group => group.Channels.Count);

    /// <summary>
    ///     Why a write isn't tried, given the results so far: after an outage, nothing is; after a failure in its
    ///     channel, nothing more there; after its category's failure, nothing in the group.
    /// </summary>
    [Pure]
    public static Option<NotTriedBecause> Skip(Seq<StepResult> sofar, FixGroup group, FixStep step)
    {
        if (sofar.Exists(result => result is StepResult.Failed { Error: Unavailable }))
            return NotTriedBecause.Outage;

        var head = group.Channels.Head.Map(channel => channel.Channel.Id);
        if (head.Exists(category => category != step.Channel.Id && FailedIn(sofar, category)))
            return NotTriedBecause.CategoryFailed;

        return FailedIn(sofar, step.Channel.Id) ? NotTriedBecause.ChannelFailed : None;
    }

    /// <summary>A write's failure that's a result, not the command's: a refusal, a gone channel, an outage.</summary>
    [Pure]
    public static bool IsResult(Error error) => error is Forbidden or NotFound or Unavailable;

    [Pure]
    private static bool FailedIn(Seq<StepResult> sofar, ChannelId channel) =>
        sofar.Exists(result => result is StepResult.Failed && result.Step.Channel.Id == channel);
}

/// <summary>One overwrite Fix writes, exactly: Discord replaces the target's overwrite with it.</summary>
/// <param name="FixedAt">Where the fix is made: the channel, or the category it's synced with.</param>
public sealed record FixStep(
    ChannelSnapshot Channel,
    ChannelId FixedAt,
    OverwriteTarget Target,
    Overwrite Before,
    Overwrite Value,
    Set<FixReason> Purposes
)
{
    /// <summary>The step as the edit it carries out.</summary>
    public PlannedEdit Edit =>
        new(this.Channel, this.FixedAt, this.Target, this.Before, this.Value, this.Purposes);
}

/// <summary>
///     The writes where one fix is made: a channel alone, or a category then every channel synced with it, each
///     channel's writes together.
/// </summary>
public sealed record FixGroup(
    ChannelId FixedAt,
    Seq<(ChannelSnapshot Channel, Seq<FixStep> Steps)> Channels
);

/// <summary>What happened to one write.</summary>
public closed record StepResult
{
    public abstract FixStep Step { get; init; }

    /// <summary>The result's outcome as the counter tags it.</summary>
    public string Outcome =>
        this switch
        {
            Done => "done",
            Failed { Error: Forbidden } => "forbidden",
            Failed { Error: NotFound } => "not_found",
            Failed => "unavailable",
            NotTried => "not_tried",
        };

    public sealed record Done(FixStep Step) : StepResult;

    /// <summary><c>Forbidden</c>, <c>NotFound</c> or <c>Unavailable</c>, as the Discord edge mapped it.</summary>
    public sealed record Failed(FixStep Step, Error Error) : StepResult;

    public sealed record NotTried(FixStep Step, NotTriedBecause Because) : StepResult;

    /// <summary>This case as a <see cref="StepResult" />.</summary>
    public StepResult As() => this;
}

/// <summary>Why a write wasn't tried.</summary>
public enum NotTriedBecause
{
    /// <summary>Discord stopped answering earlier in the run.</summary>
    Outage,

    /// <summary>The group's category failed, so its synced channels were left as they are.</summary>
    CategoryFailed,

    /// <summary>An earlier write in the same channel failed.</summary>
    ChannelFailed,
}

/// <summary>A run of Fix: the server before, what was written, and the server after, as Fix worked it out.</summary>
/// <param name="Modules">The rules of the modules Fix ran for.</param>
/// <param name="Found">What each module found before the writes.</param>
/// <param name="Left">What each finds over <see cref="After" />, the layout with every write that succeeded.</param>
/// <param name="Still">What a second Fix would still change: the failed and untried writes.</param>
public sealed record FixOutcome(
    GuildLayout Before,
    Seq<ModuleRules> Modules,
    Seq<PartFindings> Found,
    FixPlan Plan,
    Seq<StepResult> Results,
    GuildLayout After,
    Seq<PartFindings> Left,
    FixPlan Still
)
{
    /// <summary>The problems after that another Fix could resolve.</summary>
    public int LeftAutomatic => this.Left.Sum(part => part.Automatic);

    /// <summary>A write failed for an outage, so the rest weren't tried.</summary>
    public bool StoppedByOutage =>
        this.Results.Exists(result => result is StepResult.Failed { Error: Unavailable });

    /// <summary>The distinct channels with a write that succeeded.</summary>
    public int ChannelsChanged => this.ChangedChannels.Count;

    /// <summary>The channels with a write that succeeded, in the order they were written.</summary>
    public Seq<ChannelSnapshot> ChangedChannels =>
        toSeq(
            this.Results.Filter(result => result is StepResult.Done)
                .Map(result => result.Step.Channel)
                .DistinctBy(channel => channel.Id)
        );

    /// <summary>The distinct channels Fix meant to write.</summary>
    public int ChannelsPlanned => this.Plan.Channels;

    /// <summary>The channels with a write that failed, but not those deleted while Fix worked.</summary>
    public Seq<StepResult.Failed> Failures =>
        toSeq(
            this.Results.Choose(result =>
                    result is StepResult.Failed { Error: not NotFound } failed ? Some(failed) : None
                )
                .DistinctBy(failed => failed.Step.Channel.Id)
        );

    /// <summary>The channels deleted while Fix worked: a write answered <c>NotFound</c>.</summary>
    public Seq<ChannelSnapshot> Gone =>
        toSeq(
            this.Results.Filter(result => result is StepResult.Failed { Error: NotFound })
                .Map(result => result.Step.Channel)
                .DistinctBy(channel => channel.Id)
        );

    /// <summary>The channels not tried at all, with why: none of their writes ran.</summary>
    public Seq<StepResult.NotTried> Untried =>
        toSeq(
            this.Results.Choose(result =>
                    result is StepResult.NotTried notTried
                    && notTried.Because is not NotTriedBecause.ChannelFailed
                    && !this.Results.Exists(other =>
                        other is not StepResult.NotTried
                        && other.Step.Channel.Id == notTried.Step.Channel.Id
                    )
                        ? Some(notTried)
                        : None
                )
                .DistinctBy(notTried => notTried.Step.Channel.Id)
        );

    /// <summary>The problems fixed: those found before and not after.</summary>
    public int Fixed => Math.Max(0, this.FoundProblems - this.LeftProblems);

    /// <summary>Every problem the modules found before the writes.</summary>
    public int FoundProblems => this.Found.Sum(part => part.Problems);

    /// <summary>Channels synced with their category before the run and not after.</summary>
    public Seq<ChannelSnapshot> Unsynced
    {
        get
        {
            var before = this.Before.Groups();
            var after = this.After.Groups();
            return this
                .Before.Channels.Filter(channel =>
                    before.CategoryOf(channel).IsSome
                    && this.After.Channel(channel.Channel.Id)
                        .Exists(now => after.CategoryOf(now).IsNone)
                )
                .Map(channel => channel.Channel);
        }
    }

    /// <summary>Every problem they find after.</summary>
    public int LeftProblems => this.Left.Sum(part => part.Problems);

    /// <summary>The distinct channels with a write for <paramref name="reason" /> that succeeded.</summary>
    [Pure]
    public Seq<ChannelId> DoneFor(FixReason reason) =>
        this
            .Results.Filter(result =>
                result is StepResult.Done && result.Step.Purposes.Contains(reason)
            )
            .Map(result => result.Step.Channel.Id)
            .Distinct();

    /// <summary>The writes that succeeded, as <c>GuildLayout.Apply</c> takes them.</summary>
    [Pure]
    public static Seq<(ChannelId Channel, OverwriteTarget Target, Overwrite Value)> Written(
        Seq<StepResult> results
    ) =>
        results
            .Filter(result => result is StepResult.Done)
            .Map(result => (result.Step.Channel.Id, result.Step.Target, result.Step.Value));
}
