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

/// <summary>
///     A moderation length as typed, unparsed: "5m", "2 hours". The command's validation parses it with
///     <see cref="ModerationDuration.Parse" />, so a bad length gets Grimoire's own red message, not DSharpPlus's
///     parse error.
/// </summary>
public readonly record struct DurationText(string Value);

/// <summary>
///     Reads a <see cref="DurationText" /> (owner, 2026-11-21). Slash sends it as one string. Text gives a converter one
///     word, so "5 minutes" arrives as "5": when the word is a bare number and the next word is a unit, that word is
///     taken too. The next word is only looked at, never taken otherwise, so <c>!mute @x 5 spamming</c> keeps its
///     reason whole and fails validation for its missing unit.
/// </summary>
public sealed class DurationArgumentConverter
    : ITextArgumentConverter<DurationText>, ISlashArgumentConverter<DurationText>
{
    public DiscordApplicationCommandOptionType ParameterType => DiscordApplicationCommandOptionType.String;
    public string ReadableName => "Duration";
    public ConverterInputType RequiresText => ConverterInputType.Always;

    public Task<Optional<DurationText>> ConvertAsync(ConverterContext context)
    {
        var word = context.Argument?.ToString() ?? string.Empty;
        if (context is TextConverterContext text && word.Length > 0 && word.All(char.IsAsciiDigit)
            && NextWord(text) is { } next && ModerationDuration.UnitOf(next).IsSome && text.NextArgument())
            word = $"{word} {text.Argument}";
        return Task.FromResult(FromValue(new DurationText(word)));
    }

    /// <summary>The word after the current one, without moving to it. Null at the end.</summary>
    private static string? NextWord(TextConverterContext context)
    {
        var raw = context.RawArguments;
        if (context.NextArgumentIndex >= raw.Length)
            return null;
        var rest = raw[context.NextArgumentIndex..].TrimStart();
        var end = rest.IndexOfAny([' ', '\n', '\t']);
        var next = end < 0 ? rest : rest[..end];
        return next.Length == 0 ? null : next;
    }
}
