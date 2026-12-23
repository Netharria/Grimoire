// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using LanguageExt;

namespace Grimoire.Features.CustomCommands;

public static class CommandMessage
{
    public const int MaxMessageLength = 2000;
    public const int MaxEmbedDescriptionLength = 4096;
    private const string MentionPlaceholder = "%Mention";
    private const string MessagePlaceholder = "%Message";

    /// <summary>
    ///     The command's text with <c>%Mention</c> and <c>%Message</c> filled in (ignoring case), cut to Discord's
    ///     limit for its format. Only <c>%Mention</c>'s user or role may ping, and never the <c>@everyone</c> role,
    ///     which is written "@ everyone". Pure.
    /// </summary>
    [Pure]
    public static BuiltMessage Build(
        LearnedCommand command,
        CommandArguments args,
        GuildId guild
    ) => Build(command.Content.Value, command.Format, args, guild);

    /// <summary>
    ///     The arguments a preview fills the placeholders with: the moderator for <c>%Mention</c>, and "your message
    ///     here", in italics, for <c>%Message</c>.
    /// </summary>
    [Pure]
    public static CommandArguments Sample(UserId moderator) =>
        new(Some<MentionTarget>(new MentionTarget.User(moderator)), SampleMessage);

    /// <summary>As <see cref="Build(LearnedCommand, CommandArguments, GuildId)" />, for text not yet validated. Pure.</summary>
    [Pure]
    public static BuiltMessage Build(
        string text,
        CommandFormat format,
        CommandArguments args,
        GuildId guild
    )
    {
        var ping = text.Contains(MentionPlaceholder, StringComparison.OrdinalIgnoreCase)
            ? args.Mention.Filter(target => !IsEveryone(target, guild))
            : None;
        var filled = text.Replace(
                MentionPlaceholder,
                args.Mention.Match(target => Written(target, guild), () => string.Empty),
                StringComparison.OrdinalIgnoreCase
            )
            .Replace(MessagePlaceholder, args.Message, StringComparison.OrdinalIgnoreCase);

        return format switch
        {
            CommandFormat.Embed(var colour) => Truncate(filled, MaxEmbedDescriptionLength)
                is var description
            && !string.IsNullOrWhiteSpace(description)
                ? new BuiltMessage.Embed(description, colour, ping)
                : new BuiltMessage.Empty(),
            CommandFormat.Plain => Truncate(filled, MaxMessageLength) is var content
            && !string.IsNullOrWhiteSpace(content)
                ? new BuiltMessage.Text(content, ping)
                : new BuiltMessage.Empty(),
        };
    }

    public const string SampleMessage = "*your message here*";

    /// <summary>The message as a command's reply. An empty message is an empty reply.</summary>
    [Pure]
    public static ReplyMessage ToReply(BuiltMessage message) =>
        message switch
        {
            BuiltMessage.Text(var content, var ping) => new ReplyMessage(
                content,
                None,
                toSeq(Mentions(ping))
            ),
            BuiltMessage.Embed(var description, var colour, var ping) => new ReplyMessage(
                string.Empty,
                Some(EmbedOf(description, colour)),
                toSeq(Mentions(ping))
            ),
            BuiltMessage.Empty => new ReplyMessage(string.Empty, None, []),
        };

    /// <summary>The message builder for a channel post or a command's reply.</summary>
    [Pure]
    public static DiscordMessageBuilder ToMessage(BuiltMessage message) =>
        Fill(new DiscordMessageBuilder(), message);

    /// <summary>Fills <paramref name="builder" /> with the message's text or embed and its one allowed ping.</summary>
    public static TBuilder Fill<TBuilder>(TBuilder builder, BuiltMessage message)
        where TBuilder : BaseDiscordMessageBuilder<TBuilder> =>
        message switch
        {
            BuiltMessage.Text(var content, var ping) => builder
                .WithContent(content)
                .AddMentions(Mentions(ping)),
            BuiltMessage.Embed(var description, var colour, var ping) => builder
                .AddEmbed(EmbedOf(description, colour))
                .AddMentions(Mentions(ping)),
            BuiltMessage.Empty => builder.AddMentions([]),
        };

    /// <summary>A text cut to <paramref name="maxLength" /> with "…", never between a surrogate pair. Pure.</summary>
    [Pure]
    public static string Truncate(string input, int maxLength)
    {
        if (input.Length <= maxLength)
            return input;

        const string ellipsis = "…";
        var truncated = input[..(maxLength - ellipsis.Length)];
        if (truncated.Length > 0 && char.IsHighSurrogate(truncated[^1]))
            truncated = truncated[..^1];
        return string.Concat(truncated, ellipsis);
    }

    private static IEnumerable<IMention> Mentions(Option<MentionTarget> ping) =>
        ping.Match<IEnumerable<IMention>>(
            target =>
                target switch
                {
                    MentionTarget.User(var user) => [new UserMention(user.Value)],
                    MentionTarget.Role(var role) => [new RoleMention(role.Value)],
                },
            () => []
        );

    private static DiscordEmbed EmbedOf(
        string description,
        Option<CustomCommandEmbedColor> colour
    ) =>
        colour
            .Match(
                value => new DiscordEmbedBuilder().WithColor(CustomCommandEmbeds.Colour(value)),
                () => new DiscordEmbedBuilder()
            )
            .WithDescription(description)
            .Build();

    private static string Written(MentionTarget target, GuildId guild) =>
        target switch
        {
            MentionTarget.User(var user) => $"<@{user.Value}>",
            MentionTarget.Role(var role) when role.Value == guild.Value => "@ everyone",
            MentionTarget.Role(var role) => $"<@&{role.Value}>",
        };

    private static bool IsEveryone(MentionTarget target, GuildId guild) =>
        target is MentionTarget.Role(var role) && role.Value == guild.Value;
}

/// <summary>Who <c>%Mention</c> names.</summary>
public closed record MentionTarget
{
    public sealed record User(UserId Id) : MentionTarget;

    /// <summary>A role; the server's own id is its <c>@everyone</c> role.</summary>
    public sealed record Role(RoleId Id) : MentionTarget;

    /// <summary>This case as a <see cref="MentionTarget" />.</summary>
    public MentionTarget As() => this;
}

/// <summary>A command's message, ready to send.</summary>
public closed record BuiltMessage
{
    /// <param name="Ping">The one mention the message may ping: <c>%Mention</c>'s user or role.</param>
    public sealed record Text(string Content, Option<MentionTarget> Ping) : BuiltMessage;

    /// <param name="Ping">The one mention the message may ping: <c>%Mention</c>'s user or role.</param>
    public sealed record Embed(
        string Description,
        Option<CustomCommandEmbedColor> Colour,
        Option<MentionTarget> Ping
    ) : BuiltMessage;

    /// <summary>Nothing to send: the command was only placeholders, and the use gave none.</summary>
    public sealed record Empty : BuiltMessage;

    /// <summary>This case as a <see cref="BuiltMessage" />.</summary>
    public BuiltMessage As() => this;
}

/// <summary>What a use fills a command's placeholders with.</summary>
/// <param name="Message">The text for <c>%Message</c>, as typed.</param>
public sealed record CommandArguments(Option<MentionTarget> Mention, string Message)
{
    public static CommandArguments None { get; } = new(Option<MentionTarget>.None, string.Empty);
}
