// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Collections;
using System.Globalization;
using System.Text;
using LanguageExt;

namespace Grimoire.Functional.Telemetry;

/// <summary>
///     A command's arguments as log text and span tags. The tags follow one rule by type: enums, booleans, numbers,
///     lengths of time, sin, channel, role and message ids are tagged; a user only as <c>given</c>; a collection by
///     its count; a string or a type the rule doesn't know never, unless the type is an <see cref="ISpanOption" />.
/// </summary>
public static class CommandOptions
{
    /// <summary>Each argument with its log text and tags. Pure.</summary>
    [Pure]
    public static Seq<CommandOption> Of(IEnumerable<(string Name, object? Value)> arguments) =>
        toSeq(
            arguments
                .Select(argument => new CommandOption(
                    argument.Name,
                    $"{argument.Name} '{argument.Value}' ",
                    TagsOf(argument.Value)
                ))
                .ToArray()
        );

    /// <summary>The tags of one argument by its runtime type; the first matching case wins.</summary>
    [Pure]
    public static Seq<OptionTag> TagsOf(object? value) =>
        value switch
        {
            null => [],
            ISpanOption option => option.SpanTags,
            string => [],
            Enum choice => [OptionTag.Of(choice.ToString())],
            bool flag => [OptionTag.Of(flag)],
            sbyte or byte or short or ushort or int or uint or long =>
            [
                OptionTag.Of(Convert.ToInt64(value, CultureInfo.InvariantCulture)),
            ],
            ulong number => [OptionTag.Of(number.ToString(CultureInfo.InvariantCulture))],
            float or double or decimal =>
            [
                OptionTag.Of(Convert.ToDouble(value, CultureInfo.InvariantCulture)),
            ],
            TimeSpan length => [new OptionTag("seconds", length.TotalSeconds)],
            SinId sin => [OptionTag.Of(sin.Value)],
            ChannelId channel => [OptionTag.Of(Id(channel.Value))],
            RoleId role => [OptionTag.Of(Id(role.Value))],
            MessageId message => [OptionTag.Of(Id(message.Value))],
            UserId => [OptionTag.Of(Given)],
            DiscordChannel channel => [OptionTag.Of(Id(channel.Id))],
            DiscordRole role => [OptionTag.Of(Id(role.Id))],
            DiscordMessage message => [OptionTag.Of(Id(message.Id))],
            DiscordUser => [OptionTag.Of(Given)],
            ICollection collection => [new OptionTag("count", (long)collection.Count)],
            _ => [],
        };

    /// <summary>Ids are tagged as text, as the guild id is.</summary>
    [Pure]
    public static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    public const string Given = "given";

    /// <summary>The span tags of every option, under <c>grimoire.command.option.</c>. Pure.</summary>
    [Pure]
    public static Tags Tags(Seq<CommandOption> options) =>
        new(
            options.Bind(option =>
                option.Tags.Map(tag => (TagName(option.Name, tag.Suffix), tag.Value))
            )
        );

    [Pure]
    public static string TagName(string name, string suffix) =>
        suffix.Length == 0
            ? $"{TelemetryNames.CommandOption}.{name}"
            : $"{TelemetryNames.CommandOption}.{name}.{suffix}";

    /// <summary>The options as the "finished" line shows them: a space, then <c>name 'value' </c> for each.</summary>
    [Pure]
    public static string LogText(Seq<CommandOption> options) =>
        options.IsEmpty
            ? string.Empty
            : options
                .Fold(new StringBuilder(" "), (builder, option) => builder.Append(option.LogText))
                .ToString();
}

/// <summary>One argument of a command: its parameter name, its text for the log line, and its span tags.</summary>
public sealed record CommandOption(string Name, string LogText, Seq<OptionTag> Tags);

/// <summary>
///     A tag a command option puts on its root span, named <c>grimoire.command.option.{name}</c>, followed by
///     <c>.{Suffix}</c> when the suffix isn't empty.
/// </summary>
public sealed record OptionTag(string Suffix, object Value)
{
    /// <summary>A tag for the option itself.</summary>
    public static OptionTag Of(object value) => new(string.Empty, value);
}

/// <summary>An argument type that names which of its parts identify nothing, as span tags.</summary>
public interface ISpanOption
{
    Seq<OptionTag> SpanTags { get; }
}
