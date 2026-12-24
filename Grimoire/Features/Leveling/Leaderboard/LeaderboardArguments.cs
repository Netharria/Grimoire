// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text.RegularExpressions;
using DSharpPlus.Commands.Converters;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using DSharpPlus.Commands.Processors.TextCommands;
using DSharpPlus.Commands.Trees;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using static DSharpPlus.Entities.Optional;

namespace Grimoire.Features.Leveling.Leaderboard;

/// <summary>The slash choices, registered as the enum's were: Top 0, Me 1, User 2.</summary>
public sealed class LeaderboardChoices : IChoiceProvider
{
    public ValueTask<IEnumerable<DiscordApplicationCommandOptionChoice>> ProvideAsync(
        CommandParameter parameter
    ) =>
        ValueTask.FromResult<IEnumerable<DiscordApplicationCommandOptionChoice>>(
            Enum.GetValues<LeaderboardOption>()
                .Select(option => new DiscordApplicationCommandOptionChoice(
                    option.ToString(),
                    (int)option
                ))
        );
}

/// <summary>Which part of the leaderboard to show: the slash command's choices.</summary>
public enum LeaderboardOption
{
    Top,
    Me,
    User,
}

/// <summary>Reads <see cref="LeaderboardLead" />: slash's choice, or text's word. Never fails.</summary>
public sealed class LeaderboardLeadConverter
    : ITextArgumentConverter<LeaderboardLead>,
        ISlashArgumentConverter<LeaderboardLead>
{
    public DiscordApplicationCommandOptionType ParameterType =>
        DiscordApplicationCommandOptionType.Integer;
    public string ReadableName => "Multiple Choice";
    public ConverterInputType RequiresText => ConverterInputType.Always;

    public Task<Optional<LeaderboardLead>> ConvertAsync(ConverterContext context) =>
        Task.FromResult(FromValue(LeaderboardText.FromArgument(context.Argument)));
}

/// <summary>Reads text's word. Pure.</summary>
public static partial class LeaderboardText
{
    /// <summary>
    ///     The argument as DSharpPlus hands it over: text's word, or slash's choice as a number. A number that isn't a
    ///     choice, or anything else, is unreadable.
    /// </summary>
    [Pure]
    public static LeaderboardLead FromArgument(object? argument) =>
        argument switch
        {
            string word => Read(word),
            _ when ChoiceArgument.Of<LeaderboardOption>(argument) is { } option =>
                new LeaderboardLead(option, None, false),
            _ => new LeaderboardLead(LeaderboardOption.Top, None, true),
        };

    [Pure]
    public static LeaderboardLead Read(string word) =>
        word.Trim() switch
        {
            "" => LeaderboardLead.Top,
            var me when me.Equals("me", StringComparison.OrdinalIgnoreCase) => new LeaderboardLead(
                LeaderboardOption.Me,
                None,
                false
            ),
            var user => UserShape(user)
                .Match(
                    id => new LeaderboardLead(LeaderboardOption.User, id, false),
                    () => new LeaderboardLead(LeaderboardOption.Top, None, true)
                ),
        };

    /// <summary>The user's id when <paramref name="word" /> is a user mention or a bare id.</summary>
    [Pure]
    public static Option<UserId> UserShape(string word) =>
        (
            MentionPattern().Match(word) is { Success: true } mention ? mention.Groups[1].Value
            : BarePattern().IsMatch(word) ? word
            : null
        )
            is { } digits
        && ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? new UserId(id)
            : None;

    [GeneratedRegex(@"^<@!?(\d{17,20})>$", RegexOptions.CultureInvariant)]
    private static partial Regex MentionPattern();

    [GeneratedRegex(@"^\d{17,20}$", RegexOptions.CultureInvariant)]
    private static partial Regex BarePattern();
}

/// <summary>
///     <c>/Leaderboard</c>'s first parameter. Slash: the choice. Text: nothing (the top), <c>me</c>, or a user as a
///     mention or an id. Text that is none of these is <see cref="Unreadable" />, which validation refuses.
/// </summary>
public readonly record struct LeaderboardLead(
    LeaderboardOption Option,
    Option<UserId> User,
    bool Unreadable
) : ISpanOption
{
    public static LeaderboardLead Top => new(LeaderboardOption.Top, None, false);

    /// <summary>The choice, and <c>given</c> when text named a user; never the user.</summary>
    public Seq<OptionTag> SpanTags =>
        this.Unreadable
            ? [OptionTag.Of("unreadable")]
            :
            [
                OptionTag.Of(this.Option.ToString()),
                .. this.User.Map(_ => OptionTag.Of(CommandOptions.Given)).ToSeq(),
            ];
}
