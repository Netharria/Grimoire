// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;
using Grimoire.Functional.Telemetry;
using LanguageExt;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>
///     <c>/Lock</c>'s first parameter. Slash: the length. Text: an optional channel (a mention, link or id, never a
///     name), then the length.
/// </summary>
public readonly record struct LockLead(Option<ChannelId> Target, DurationText Duration)
    : ISpanOption
{
    /// <summary>The length's tags, and <c>channel</c>: the target's id when text gave one.</summary>
    public Seq<OptionTag> SpanTags =>
        this.Duration.SpanTags
        + this.Target.Map(id => new OptionTag("channel", CommandOptions.Id(id.Value))).ToSeq();
}

/// <summary>
///     Puts a command's target and reason together from either form. Pure. Text puts the target first:
///     <c>!lock [#channel] 2h [reason]</c> and <c>!unlock [#channel] [reason]</c>; slash takes duration, channel and
///     reason. The converters never fail: each carries what it read, and <see cref="Assemble" /> puts it together.
/// </summary>
public static class LockArguments
{
    /// <summary>
    ///     The target is slash's pick, else the text channel, else the channel the command was run in. The reason is
    ///     the text rest when there is one (it's the reason as typed), else the reason parameter.
    /// </summary>
    [Pure]
    public static (TargetInput Target, string? Reason) Assemble(
        ChannelSnapshot current,
        Option<ChannelId> leadTarget,
        ChannelArgument channel,
        string? reason
    ) =>
        (
            channel.Picked.Match(
                picked => new TargetInput.Known(picked).As(),
                () =>
                    (channel.Named.IsSome ? channel.Named : leadTarget).Match(
                        id => new TargetInput.ById(id).As(),
                        () => new TargetInput.Known(current).As()
                    )
            ),
            channel.Rest.Match(rest => rest, () => reason)
        );
}

/// <summary>
///     A channel parameter. Slash: Discord's picker, so <see cref="Picked" />. Text: a channel by its shape
///     (<see cref="Named" />), or the raw rest of the text from this word on (<see cref="Rest" />), which is the reason.
///     Default: nothing given.
/// </summary>
public readonly record struct ChannelArgument(
    Option<ChannelSnapshot> Picked,
    Option<ChannelId> Named,
    Option<string> Rest
) : ISpanOption
{
    /// <summary>The picked or named channel's id; <c>text</c> for the rest of a text command, never the text.</summary>
    public Seq<OptionTag> SpanTags => TagsOf(this.Picked, this.Named, this.Rest.IsSome);

    private static Seq<OptionTag> TagsOf(
        Option<ChannelSnapshot> picked,
        Option<ChannelId> named,
        bool isText
    ) =>
        (picked.Map(channel => channel.Id) | named).Match(
            id => Seq(OptionTag.Of(CommandOptions.Id(id.Value))),
            () => isText ? Seq(OptionTag.Of("text")) : Seq<OptionTag>()
        );
}

/// <summary><c>/Lock</c>'s channel: in text it comes first (in <see cref="LockLead" />), so here it's always the reason.</summary>
public readonly record struct TrailingChannel(ChannelArgument Value) : ISpanOption
{
    public Seq<OptionTag> SpanTags => this.Value.SpanTags;
}

/// <summary><c>/Unlock</c>'s channel: in text a channel when the first word has its shape, else the reason.</summary>
public readonly record struct LeadingChannel(ChannelArgument Value) : ISpanOption
{
    public Seq<OptionTag> SpanTags => this.Value.SpanTags;
}
