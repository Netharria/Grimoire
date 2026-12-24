// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text.RegularExpressions;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using LanguageExt;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation;

/// <summary>The slash command's autocomplete for a <c>duration</c> option: <see cref="DurationSuggestions" />.</summary>
[UsedImplicitly]
internal sealed class DurationAutoCompleteProvider : IAutoCompleteProvider
{
    public ValueTask<IEnumerable<DiscordAutoCompleteChoice>> AutoCompleteAsync(
        AutoCompleteContext context
    ) =>
        ValueTask.FromResult<IEnumerable<DiscordAutoCompleteChoice>>(
            DurationSuggestions
                .For(context.UserInput)
                .Map(choice => new DiscordAutoCompleteChoice(choice.Name, choice.Value))
        );
}

/// <summary>
///     What the slash command's <c>duration</c> box suggests as the moderator types. Pure. Each suggestion's value is a
///     length <see cref="ModerationDuration.Parse" /> accepts; the moderator can still type anything else.
/// </summary>
public static partial class DurationSuggestions
{
    /// <summary>What an empty box offers.</summary>
    public static readonly Seq<(DurationType Unit, int Amount)> Common =
    [
        (DurationType.Minutes, 10),
        (DurationType.Minutes, 30),
        (DurationType.Hours, 1),
        (DurationType.Hours, 6),
        (DurationType.Days, 1),
        (DurationType.Days, 7),
    ];

    private static readonly Seq<(DurationType Unit, string Letter, string Word)> _units =
    [
        (DurationType.Minutes, "m", "minutes"),
        (DurationType.Hours, "h", "hours"),
        (DurationType.Days, "d", "days"),
    ];

    /// <summary>
    ///     Empty: <see cref="Common" />. A number, with or without the start of a unit ("5", "5 h", "5mi"): that number
    ///     in each unit the text could still become. Anything else, or out of bounds: nothing.
    /// </summary>
    [Pure]
    public static Seq<(string Name, string Value)> For(string? typed)
    {
        if (string.IsNullOrWhiteSpace(typed))
            return Common.Choose(choice => Choice(choice.Unit, choice.Amount));

        var match = Shape().Match(typed);
        if (!match.Success)
            return [];

        var amount = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var start = match.Groups[2].Value.ToLowerInvariant();
        return _units
            .Filter(unit =>
                unit.Word.StartsWith(start, StringComparison.Ordinal)
                || (start is "hr" or "hrs" && unit.Unit is DurationType.Hours)
            )
            .Choose(unit => Choice(unit.Unit, amount));
    }

    private static Option<(string Name, string Value)> Choice(DurationType unit, int amount) =>
        ModerationDuration
            .From(unit, amount)
            .ToOption()
            .Map(duration =>
                (
                    duration.ToString(),
                    $"{amount}{_units.Find(known => known.Unit == unit).Map(known => known.Letter).IfNone("m")}"
                )
            );

    [GeneratedRegex(
        @"^\s*(\d{1,6})\s*([a-z]*)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex Shape();
}
