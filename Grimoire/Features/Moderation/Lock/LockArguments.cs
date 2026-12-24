// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using DSharpPlus.Commands.Converters;
using DSharpPlus.Commands.Processors.TextCommands;
using Grimoire.Features.Shared;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using static DSharpPlus.Entities.Optional;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>
///     Reads <see cref="LockLead" />: slash's length, or text's optional channel then the length. After a channel, the
///     length is the next word (and its unit); with no word left the length is empty, which validation refuses.
/// </summary>
public sealed class LockLeadConverter
    : ITextArgumentConverter<LockLead>,
        ISlashArgumentConverter<LockLead>
{
    public DiscordApplicationCommandOptionType ParameterType =>
        DiscordApplicationCommandOptionType.String;
    public string ReadableName => "Duration";
    public ConverterInputType RequiresText => ConverterInputType.Always;

    public Task<Optional<LockLead>> ConvertAsync(ConverterContext context)
    {
        var word = context.Argument?.ToString() ?? string.Empty;
        if (context is not TextConverterContext text)
            return Task.FromResult(FromValue(new LockLead(None, new DurationText(word))));

        var target = LockArguments.Shape(context, word);
        if (target.IsNone)
            return Task.FromResult(
                FromValue(
                    new LockLead(
                        None,
                        new DurationText(DurationArgumentConverter.ReadLength(text, word))
                    )
                )
            );

        var length = text.NextArgument()
            ? DurationArgumentConverter.ReadLength(text, text.Argument)
            : string.Empty;
        return Task.FromResult(FromValue(new LockLead(target, new DurationText(length))));
    }
}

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

    /// <summary>The raw text from the current word to the end, as typed.</summary>
    internal static string RestOf(TextConverterContext text) =>
        text.RawArguments[Math.Clamp(text.CurrentArgumentIndex, 0, text.RawArguments.Length)..]
            .TrimStart();

    /// <summary>The channel slash resolved for this option. None in an autocomplete, which resolves nothing.</summary>
    internal static Option<ChannelSnapshot> Picked(InteractionConverterContext context) =>
        context.Interaction.Data.Resolved is { } resolved
        && ulong.TryParse(context.Argument?.RawValue, CultureInfo.InvariantCulture, out var id)
        && resolved.Channels.TryGetValue(id, out var channel)
            ? ChannelSnapshot.From(channel)
            : None;

    internal static Option<ChannelId> Shape(ConverterContext context, string word) =>
        context.Guild is { } guild ? ChannelShape.Parse(word, new GuildId(guild.Id)) : None;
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

/// <summary>Reads <see cref="TrailingChannel" />: slash's pick; in text, always the rest (the reason).</summary>
public sealed class TrailingChannelConverter
    : ITextArgumentConverter<TrailingChannel>,
        ISlashArgumentConverter<TrailingChannel>
{
    public DiscordApplicationCommandOptionType ParameterType =>
        DiscordApplicationCommandOptionType.Channel;
    public string ReadableName => "Discord Channel";
    public ConverterInputType RequiresText => ConverterInputType.Always;

    public Task<Optional<TrailingChannel>> ConvertAsync(ConverterContext context) =>
        Task.FromResult(
            FromValue(
                new TrailingChannel(
                    context switch
                    {
                        InteractionConverterContext slash => new ChannelArgument(
                            LockArguments.Picked(slash),
                            None,
                            None
                        ),
                        TextConverterContext text => new ChannelArgument(
                            None,
                            None,
                            Some(LockArguments.RestOf(text))
                        ),
                        _ => default,
                    }
                )
            )
        );
}

/// <summary><c>/Lock</c>'s channel: in text it comes first (in <see cref="LockLead" />), so here it's always the reason.</summary>
public readonly record struct TrailingChannel(ChannelArgument Value) : ISpanOption
{
    public Seq<OptionTag> SpanTags => this.Value.SpanTags;
}

/// <summary>Reads <see cref="LeadingChannel" />: slash's pick; in text a channel by shape, else the rest.</summary>
public sealed class LeadingChannelConverter
    : ITextArgumentConverter<LeadingChannel>,
        ISlashArgumentConverter<LeadingChannel>
{
    public DiscordApplicationCommandOptionType ParameterType =>
        DiscordApplicationCommandOptionType.Channel;
    public string ReadableName => "Discord Channel";
    public ConverterInputType RequiresText => ConverterInputType.Always;

    public Task<Optional<LeadingChannel>> ConvertAsync(ConverterContext context) =>
        Task.FromResult(
            FromValue(
                new LeadingChannel(
                    context switch
                    {
                        InteractionConverterContext slash => new ChannelArgument(
                            LockArguments.Picked(slash),
                            None,
                            None
                        ),
                        TextConverterContext text => LockArguments
                            .Shape(context, text.Argument)
                            .Match(
                                id => new ChannelArgument(None, id, None),
                                () =>
                                    new ChannelArgument(
                                        None,
                                        None,
                                        Some(LockArguments.RestOf(text))
                                    )
                            ),
                        _ => default,
                    }
                )
            )
        );
}

/// <summary><c>/Unlock</c>'s channel: in text a channel when the first word has its shape, else the reason.</summary>
public readonly record struct LeadingChannel(ChannelArgument Value) : ISpanOption
{
    public Seq<OptionTag> SpanTags => this.Value.SpanTags;
}
