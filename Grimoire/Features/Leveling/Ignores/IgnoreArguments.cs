// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text.RegularExpressions;
using DSharpPlus.Commands.Converters;
using DSharpPlus.Commands.Processors.TextCommands;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using static DSharpPlus.Entities.Optional;

namespace Grimoire.Features.Leveling.Ignores;

/// <summary>
///     A word of <c>/Ignore</c>'s input: a target known by its shape or by the option it came from, a bare id not looked
///     up yet, or a word that's neither.
/// </summary>
public abstract record IgnoreWord
{
    private IgnoreWord()
    {
    }

    public sealed record Known(XpTarget Target) : IgnoreWord;

    public sealed record ById(ulong Id) : IgnoreWord;

    public sealed record Unreadable(string Word) : IgnoreWord;
}

/// <summary>
///     <c>/Ignore Add</c> and <c>Remove</c>'s first parameter. Slash: the picked channel. Text: every word after the
///     subcommand, each a channel, role or member.
/// </summary>
public readonly record struct IgnoreLead(Seq<IgnoreWord> Words) : ISpanOption
{
    /// <summary>The picked channel's id; for text, how many words, never the words.</summary>
    public Seq<OptionTag> SpanTags =>
        Words switch
        {
            [IgnoreWord.Known { Target: XpTarget.Channel channel }] =>
                [OptionTag.Of(CommandOptions.Id(channel.Id.Value))],
            _ => [new OptionTag("count", (long)Words.Count)]
        };
}

/// <summary>Reads text's words. Pure.</summary>
public static partial class IgnoreText
{
    /// <summary>
    ///     A channel, role or member mention, a link to a channel of this server, or a bare id; anything else is
    ///     unreadable.
    /// </summary>
    [Pure]
    public static IgnoreWord Read(string word, GuildId guild)
    {
        if (ChannelMention().Match(word) is { Success: true } channel)
            return Known(channel, digits => new XpTarget.Channel(new ChannelId(digits)), word);
        if (RoleMention().Match(word) is { Success: true } role)
            return Known(role, digits => new XpTarget.Role(new RoleId(digits)), word);
        if (UserMention().Match(word) is { Success: true } user)
            return Known(user, digits => new XpTarget.Member(new UserId(digits)), word);
        if (ChannelLink().Match(word) is { Success: true } link
            && link.Groups[1].Value == guild.Value.ToString(CultureInfo.InvariantCulture))
            return Known(link.Groups[2].Value, digits => new XpTarget.Channel(new ChannelId(digits)), word);
        return Bare().IsMatch(word) && Parse(word) is { } id
            ? new IgnoreWord.ById(id)
            : new IgnoreWord.Unreadable(word);
    }

    private static IgnoreWord Known(Match match, Func<ulong, XpTarget> target, string word) =>
        Known(match.Groups[1].Value, target, word);

    private static IgnoreWord Known(string digits, Func<ulong, XpTarget> target, string word) =>
        Parse(digits) is { } id ? new IgnoreWord.Known(target(id)) : new IgnoreWord.Unreadable(word);

    private static ulong? Parse(string digits) =>
        ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;

    [GeneratedRegex(@"^<#(\d{17,20})>$", RegexOptions.CultureInvariant)]
    private static partial Regex ChannelMention();

    [GeneratedRegex(@"^<@&(\d{17,20})>$", RegexOptions.CultureInvariant)]
    private static partial Regex RoleMention();

    [GeneratedRegex(@"^<@!?(\d{17,20})>$", RegexOptions.CultureInvariant)]
    private static partial Regex UserMention();

    [GeneratedRegex(@"^https?://(?:(?:ptb|canary)\.)?discord(?:app)?\.com/channels/(\d+)/(\d{17,20})/?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ChannelLink();

    [GeneratedRegex(@"^\d{17,20}$", RegexOptions.CultureInvariant)]
    private static partial Regex Bare();
}

/// <summary>
///     Reads <see cref="IgnoreLead" />: slash's picked channel; in text, this word and every one after it, leaving
///     none for the <c>items</c> parameter. Never fails.
/// </summary>
public sealed class IgnoreLeadConverter : ITextArgumentConverter<IgnoreLead>, ISlashArgumentConverter<IgnoreLead>
{
    public DiscordApplicationCommandOptionType ParameterType => DiscordApplicationCommandOptionType.Channel;
    public string ReadableName => "Discord Channel";
    public ConverterInputType RequiresText => ConverterInputType.Always;

    public Task<Optional<IgnoreLead>> ConvertAsync(ConverterContext context) =>
        Task.FromResult(FromValue(context switch
        {
            InteractionConverterContext slash => new IgnoreLead(LockArguments.Picked(slash)
                .Map(IgnoreWord (channel) => new IgnoreWord.Known(new XpTarget.Channel(channel.Id))).ToSeq()),
            TextConverterContext text when text.Guild is { } guild => new IgnoreLead(
                Words(text).Map(word => IgnoreText.Read(word, new GuildId(guild.Id)))),
            _ => new IgnoreLead([])
        }));

    /// <summary>The current word and every later one; the context is left at the end.</summary>
    private static Seq<string> Words(TextConverterContext text)
    {
        var words = new List<string> { text.Argument };
        while (text.NextArgument())
            words.Add(text.Argument);
        return toSeq(words.Where(word => word.Length > 0).ToArray());
    }
}
