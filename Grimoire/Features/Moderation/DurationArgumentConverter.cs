// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.Converters;
using DSharpPlus.Commands.Processors.TextCommands;
using static DSharpPlus.Entities.Optional;

namespace Grimoire.Features.Moderation;

public sealed class DurationArgumentConverter
    : ITextArgumentConverter<DurationText>,
        ISlashArgumentConverter<DurationText>
{
    public DiscordApplicationCommandOptionType ParameterType =>
        DiscordApplicationCommandOptionType.String;
    public string ReadableName => "Duration";
    public ConverterInputType RequiresText => ConverterInputType.Always;

    public Task<Optional<DurationText>> ConvertAsync(ConverterContext context)
    {
        var word = context.Argument?.ToString() ?? string.Empty;
        return Task.FromResult(
            FromValue(
                new DurationText(
                    context is TextConverterContext text ? ReadLength(text, word) : word
                )
            )
        );
    }

    /// <summary>
    ///     A length starting at <paramref name="word" />, the current word: a bare number takes the next word too when
    ///     it's a unit. Shared with <c>/Lock</c>'s converter.
    /// </summary>
    internal static string ReadLength(TextConverterContext text, string word) =>
        TextArguments.TakesUnit(
            word,
            TextArguments.NextWord(text.RawArguments, text.NextArgumentIndex)
        ) && text.NextArgument()
            ? $"{word} {text.Argument}"
            : word;
}
