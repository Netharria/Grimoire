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

namespace Grimoire.Features.Leveling.Awards;

/// <summary>The slash choices, registered as the enum's were.</summary>
public sealed class ReclaimChoices : IChoiceProvider
{
    public ValueTask<IEnumerable<DiscordApplicationCommandOptionChoice>> ProvideAsync(
        CommandParameter parameter
    ) =>
        ValueTask.FromResult<IEnumerable<DiscordApplicationCommandOptionChoice>>([
            new DiscordApplicationCommandOptionChoice("Take all their xp.", (int)XpOption.All),
            new DiscordApplicationCommandOptionChoice(
                "Take a specific amount.",
                (int)XpOption.Amount
            ),
        ]);
}

/// <summary><c>/Reclaim</c>'s choice: everything, or an amount.</summary>
public enum XpOption
{
    All,
    Amount,
}

/// <summary>Reads <see cref="ReclaimLead" />: slash's choice, or text's word. Never fails.</summary>
public sealed class ReclaimLeadConverter
    : ITextArgumentConverter<ReclaimLead>,
        ISlashArgumentConverter<ReclaimLead>
{
    public DiscordApplicationCommandOptionType ParameterType =>
        DiscordApplicationCommandOptionType.Integer;
    public string ReadableName => "Multiple Choice";
    public ConverterInputType RequiresText => ConverterInputType.Always;

    public Task<Optional<ReclaimLead>> ConvertAsync(ConverterContext context) =>
        Task.FromResult(FromValue(ReclaimLead.FromArgument(context.Argument)));
}

/// <summary>
///     <c>/Reclaim</c>'s second parameter. Slash: the choice, with the amount in its own option. Text: <c>all</c> or
///     the amount (<c>!reclaim @user all</c>, <c>!reclaim @user 100</c>). Text that is neither is
///     <see cref="Unreadable" />, which validation refuses.
/// </summary>
public readonly record struct ReclaimLead(XpOption Option, Option<long> Amount, bool Unreadable)
    : ISpanOption
{
    /// <summary>The choice; never the amount, which the number option tags on slash.</summary>
    public Seq<OptionTag> SpanTags =>
        [OptionTag.Of(this.Unreadable ? "unreadable" : this.Option.ToString())];

    /// <summary>
    ///     The argument as DSharpPlus hands it over: text's word, or slash's choice as a number. A number that isn't a
    ///     choice, or anything else, is unreadable. Pure.
    /// </summary>
    [Pure]
    public static ReclaimLead FromArgument(object? argument) =>
        argument switch
        {
            string word => Read(word),
            _ when ChoiceArgument.Of<XpOption>(argument) is { } option => new ReclaimLead(
                option,
                None,
                false
            ),
            _ => new ReclaimLead(XpOption.Amount, None, true),
        };

    /// <summary>Reads text's word. Pure.</summary>
    [Pure]
    public static ReclaimLead Read(string word) =>
        word.Trim() switch
        {
            var all when all.Equals("all", StringComparison.OrdinalIgnoreCase) => new ReclaimLead(
                XpOption.All,
                None,
                false
            ),
            var number
                when long.TryParse(
                    number,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var amount
                ) => new ReclaimLead(XpOption.Amount, amount, false),
            _ => new ReclaimLead(XpOption.Amount, None, true),
        };
}
