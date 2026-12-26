// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Functional.Boundary;

/// <summary>
///     What a command shows on success. Later pages go out as follow-ups with the reply's visibility.
///     <see cref="Log" />, if set, is posted after the reply.
/// </summary>
public sealed record Reply(
    DiscordEmbed Embed,
    Seq<DiscordEmbed> FollowUps,
    Option<GuildLogMessage> Log
)
{
    /// <summary>A text file sent with the reply, never with its follow-ups.</summary>
    public Option<ReplyFile> File { get; init; }

    /// <summary>
    ///     A message sent as it is instead of <see cref="Embed" />: its own text or embed and allowed mentions. A reply
    ///     with a body has no follow-ups, file or log.
    /// </summary>
    public Option<ReplyMessage> Body { get; init; }

    /// <summary>The reply is <paramref name="body" />, sent as it is.</summary>
    [Pure]
    public static Reply Message(ReplyMessage body) =>
        new(body.Embed.IfNone(() => new DiscordEmbedBuilder().Build()), [], None) { Body = body };

    [Pure]
    public Reply WithFile(string name, string text) =>
        this with
        {
            File = new ReplyFile(name, text),
        };

    /// <summary>The first page is the reply; each later page is a follow-up.</summary>
    [Pure]
    public static Reply Pages(DiscordColor colour, string title, Seq<string> pages) =>
        pages.Head.Match(
            first => new Reply(
                Replies.Embed(colour, first, title),
                pages.Tail.Map(page => Replies.Embed(colour, page, title)),
                None
            ),
            () => Of(colour, string.Empty, title)
        );

    [Pure]
    public static Reply Of(DiscordEmbed embed) => new(embed, [], None);

    [Pure]
    public static Reply Of(DiscordColor colour, string message, string title = "") =>
        Of(Replies.Embed(colour, message, title));

    /// <summary>
    ///     Posts the same embed to the guild's log of <paramref name="type" />, timestamped <paramref name="at" />, the
    ///     time the command ran.
    /// </summary>
    [Pure]
    public Reply Logged(GuildId guild, GuildLogType type, DateTimeOffset at) =>
        this with
        {
            Log = GuildLogMessage.Embed(guild, type, at, this.Embed),
        };

    /// <summary>Posts a log that differs from the reply.</summary>
    [Pure]
    public Reply Logged(GuildLogMessage log) => this with { Log = Optional(log) };
}

/// <summary>A text file sent with a command's reply, as its name and its text.</summary>
public sealed record ReplyFile(string Name, string Text);

/// <summary>A reply's own message: text, or one embed, and the only mentions that may ping.</summary>
public sealed record ReplyMessage(
    string Content,
    Option<DiscordEmbed> Embed,
    Seq<IMention> Mentions
)
{
    /// <summary>Buttons under the message, in one row; none when empty.</summary>
    public Seq<DiscordButtonComponent> Buttons { get; init; }

    /// <summary>The message, ready to send or to edit a response with.</summary>
    [Pure]
    public DiscordMessageBuilder ToBuilder()
    {
        var builder = this
            .Embed.Match(
                embed => new DiscordMessageBuilder().WithContent(this.Content).AddEmbed(embed),
                () => new DiscordMessageBuilder().WithContent(this.Content)
            )
            .AddMentions(this.Mentions);
        return this.Buttons.IsEmpty
            ? builder
            : builder.AddActionRowComponent(new DiscordActionRowComponent(this.Buttons));
    }
}
