// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using DSharpPlus.Commands.Converters;
using DSharpPlus.Commands.Processors.TextCommands;
using static DSharpPlus.Entities.Optional;

namespace Grimoire.Features.Shared.Commands;

/// <summary>Reads <see cref="ChannelPick" />: slash's choice, or a text word through <see cref="ChannelPick.Read" />.</summary>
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
                IConvertible number => ChannelPick
                    .OptionOf(Convert.ToInt32(number, CultureInfo.InvariantCulture))
                    .Match(
                        option => FromValue(new ChannelPick(option, None)),
                        FromNoValue<ChannelPick>
                    ),
                _ => FromNoValue<ChannelPick>(),
            }
        );
}
