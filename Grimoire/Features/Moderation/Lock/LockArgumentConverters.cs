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

        var target = LockArgumentReads.Shape(context, word);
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
                            LockArgumentReads.Picked(slash),
                            None,
                            None
                        ),
                        TextConverterContext text => new ChannelArgument(
                            None,
                            None,
                            Some(LockArgumentReads.RestOf(text))
                        ),
                        _ => default,
                    }
                )
            )
        );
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
                            LockArgumentReads.Picked(slash),
                            None,
                            None
                        ),
                        TextConverterContext text => LockArgumentReads
                            .Shape(context, text.Argument)
                            .Match(
                                id => new ChannelArgument(None, id, None),
                                () =>
                                    new ChannelArgument(
                                        None,
                                        None,
                                        Some(LockArgumentReads.RestOf(text))
                                    )
                            ),
                        _ => default,
                    }
                )
            )
        );
}

/// <summary>What the lock converters read from DSharpPlus's converter contexts.</summary>
internal static class LockArgumentReads
{
    /// <summary>The channel slash resolved for this option. None in an autocomplete, which resolves nothing.</summary>
    public static Option<ChannelSnapshot> Picked(InteractionConverterContext context) =>
        context.Interaction.Data.Resolved is { } resolved
        && ulong.TryParse(context.Argument?.RawValue, CultureInfo.InvariantCulture, out var id)
        && resolved.Channels.TryGetValue(id, out var channel)
            ? ChannelSnapshot.From(channel)
            : None;

    /// <summary>The raw text from the current word to the end, as typed.</summary>
    public static string RestOf(TextConverterContext text) =>
        TextArguments.RestFrom(text.RawArguments, text.CurrentArgumentIndex);

    /// <summary>The channel <paramref name="word" /> names by its shape, in the context's guild.</summary>
    public static Option<ChannelId> Shape(ConverterContext context, string word) =>
        context.Guild is { } guild ? ChannelShape.Parse(word, new GuildId(guild.Id)) : None;
}
