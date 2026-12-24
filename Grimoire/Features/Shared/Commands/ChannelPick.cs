// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using DSharpPlus.Commands.Converters;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using DSharpPlus.Commands.Processors.TextCommands;
using DSharpPlus.Commands.Trees;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using static DSharpPlus.Entities.Optional;

namespace Grimoire.Features.Shared.Commands;

public sealed class ChannelPickConverter
    : ITextArgumentConverter<ChannelPick>,
        ISlashArgumentConverter<ChannelPick>
{
    public DiscordApplicationCommandOptionType ParameterType =>
        DiscordApplicationCommandOptionType.Integer;
    public string ReadableName => "Off, here, or a channel";
    public ConverterInputType RequiresText => ConverterInputType.Always;

    public Task<Optional<ChannelPick>> ConvertAsync(ConverterContext context) =>
        Task.FromResult(
            context.Argument switch
            {
                string word when context.Guild is { } guild => ChannelPick
                    .Read(word, new GuildId(guild.Id))
                    .Match(FromValue, FromNoValue<ChannelPick>),
                string => FromNoValue<ChannelPick>(),
                IConvertible number when Choice(number) is { } option => FromValue(
                    new ChannelPick(option, None)
                ),
                _ => FromNoValue<ChannelPick>(),
            }
        );

    private static ChannelOption? Choice(IConvertible number)
    {
        var value = Convert.ToInt32(number, CultureInfo.InvariantCulture);
        return Enum.IsDefined((ChannelOption)value) ? (ChannelOption)value : null;
    }
}

/// <summary>
///     A channel setter's <c>option</c>: off, the current channel, or a channel to select. As text it is one word,
///     <c>off</c>, <c>here</c> or a channel (mention, link or id), which <see cref="Named" /> carries; the option's
///     member names are read too, the channel then following as its own argument.
/// </summary>
public readonly record struct ChannelPick(ChannelOption Option, Option<ChannelId> Named)
    : ISpanOption
{
    /// <summary>The option's name, and <c>channel</c>: the named channel's id when text gave one.</summary>
    public Seq<OptionTag> SpanTags =>
        Seq(OptionTag.Of(this.Option.ToString()))
        + this.Named.Map(id => new OptionTag("channel", CommandOptions.Id(id.Value))).ToSeq();

    /// <summary>A text word as a pick; None when it is no option, no channel shape and not <c>off</c> or <c>here</c>.</summary>
    [Pure]
    public static Option<ChannelPick> Read(string word, GuildId guild) =>
        word.ToLowerInvariant() switch
        {
            "off" => new ChannelPick(ChannelOption.Off, None),
            "here" => new ChannelPick(ChannelOption.CurrentChannel, None),
            _ when Enum.TryParse<ChannelOption>(word, true, out var option)
                    && Enum.IsDefined(option)
                    && !int.TryParse(
                        word,
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out _
                    ) => new ChannelPick(option, None),
            _ => ChannelShape
                .Parse(word, guild)
                .Map(id => new ChannelPick(ChannelOption.SelectChannel, Some(id))),
        };
}

/// <summary>Where a log goes: off, the current channel, or a channel picked with it.</summary>
public enum ChannelOption
{
    [ChoiceDisplayName("Off")]
    Off,

    [ChoiceDisplayName("Current Channel")]
    CurrentChannel,

    [ChoiceDisplayName("Select Channel")]
    SelectChannel,
}

/// <summary>Slash's three choices for <see cref="ChannelPick" />: <see cref="ChannelOption" />'s names and values.</summary>
public sealed class ChannelPickChoices : IChoiceProvider
{
    public ValueTask<IEnumerable<DiscordApplicationCommandOptionChoice>> ProvideAsync(
        CommandParameter parameter
    ) =>
        ValueTask.FromResult<IEnumerable<DiscordApplicationCommandOptionChoice>>([
            new DiscordApplicationCommandOptionChoice("Off", (int)ChannelOption.Off),
            new DiscordApplicationCommandOptionChoice(
                "Current Channel",
                (int)ChannelOption.CurrentChannel
            ),
            new DiscordApplicationCommandOptionChoice(
                "Select Channel",
                (int)ChannelOption.SelectChannel
            ),
        ]);
}
