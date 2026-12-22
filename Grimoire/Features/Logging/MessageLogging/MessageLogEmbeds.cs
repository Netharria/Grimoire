// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text;
using Grimoire.Features.Shared;
using LanguageExt;

namespace Grimoire.Features.Logging.MessageLogging;

/// <summary>The member behind a PluralKit proxy, from its stored link.</summary>
public sealed record ProxyAuthor(UserId OriginalUserId, PluralKitSystemId SystemId, PluralKitMemberId MemberId);

/// <summary>A member who reacted, with their newest stored username.</summary>
public sealed record ReactingMember(UserId Id, Option<Username> Username);

/// <summary>One emoji still on a message, and who reacted with it, in the order they did.</summary>
public sealed record PresentReaction(ReactionEmoji Emoji, Seq<ReactingMember> Members);

/// <summary>A reaction taken off a message, and how long it was up.</summary>
public sealed record RemovedReactionLine(ReactionEmoji Emoji, ReactingMember Member, TimeSpan Up);

/// <summary>A message's reactions as the delete logs show them.</summary>
public sealed record ReactionLines(Seq<PresentReaction> Present, Seq<RemovedReactionLine> Removed)
{
    public static ReactionLines Empty { get; } = new([], []);

    public bool IsEmpty => Present.IsEmpty && Removed.IsEmpty;

    /// <summary>
    ///     The present reactions by emoji, in the order each emoji was first added, members in the order they
    ///     reacted; then the removed ones, oldest removal first. Pure.
    /// </summary>
    [Pure]
    public static ReactionLines Of(Seq<StoredReaction> reactions)
    {
        var present = toSeq(reactions.Filter(reaction => reaction.State is ReactionState.Present)
            .OrderBy(reaction => reaction.ReactedAt).ThenBy(reaction => reaction.User.Value));
        var byEmoji = toSeq(present.Map(reaction => reaction.Emoji).Distinct())
            .Map(emoji => new PresentReaction(emoji,
                present.Filter(reaction => reaction.Emoji == emoji)
                    .Map(reaction => new ReactingMember(reaction.User, reaction.Username))));
        var removed = toSeq(reactions
            .Choose(reaction => reaction.State is ReactionState.Removed(var at)
                ? Some((Reaction: reaction, At: at))
                : None)
            .OrderBy(pair => pair.At).ThenBy(pair => pair.Reaction.User.Value)
            .Select(pair => new RemovedReactionLine(pair.Reaction.Emoji,
                new ReactingMember(pair.Reaction.User, pair.Reaction.Username),
                pair.At - pair.Reaction.ReactedAt < TimeSpan.Zero
                    ? TimeSpan.Zero
                    : pair.At - pair.Reaction.ReactedAt)));
        return new ReactionLines(byEmoji, removed);
    }
}

/// <summary>The edit, delete and bulk delete logs. Pure.</summary>
public static class MessageLogEmbeds
{
    /// <summary>Above this many characters of before and after together, the edit log is two embeds.</summary>
    public const int EditSplitLength = 5000;

    /// <summary>What an edit to no text shows as its "After".</summary>
    public const string NoText = "*(no text)*";

    /// <summary>Discord's limit on the text of all the embeds in one message.</summary>
    public const int EmbedTextLimit = 6000;

    /// <summary>Discord's limit on one field's value.</summary>
    public const int FieldLimit = 1024;

    /// <summary>How much of the message the reaction removal log shows.</summary>
    public const int PreviewLength = 200;

    /// <summary>The edit log: one embed, or two when the texts together reach <see cref="EditSplitLength" />.</summary>
    [Pure]
    public static Seq<DiscordEmbedBuilder> Edited(StoredMessage stored, EditedMessage edit,
        Option<MessageContent> before,
        MessageContent after)
    {
        var lead = Lead(stored, $"Message edited in #{edit.ChannelName}", edit.Channel, edit.Message, edit.At)
            .WithDescription($"**[Jump Url]({JumpLink(edit.Guild, edit.Channel, edit.Message)})**")
            .WithColor(GrimoireColor.Yellow);
        var beforeText = before.Map(content => content.Content).IfNone(string.Empty);
        var afterText = after.Content;
        return beforeText.Length + afterText.Length >= EditSplitLength
            ? [Before(new DiscordEmbedBuilder(lead), beforeText), After(lead, afterText)]
            : [After(Before(lead, beforeText), afterText)];
    }

    /// <summary>
    ///     The delete log's embed, before its attachments are added. The reactions field, when there are any, takes
    ///     only the room left after <paramref name="reserved" /> characters for the attachments' lists.
    /// </summary>
    [Pure]
    public static DiscordEmbedBuilder Deleted(StoredMessage stored, DeletedMessage deleted, Deleter deleter, UserId bot,
        DateTimeOffset at, ReactionLines? reactions = null, int reserved = 0)
    {
        var embed = Lead(stored, $"Message deleted in #{deleted.ChannelName}", deleted.Channel, deleted.Message, at)
            .WithColor(GrimoireColor.Red);
        DeletedBy(deleter, bot).IfSome(text => embed.AddField("Deleted By", text, true));
        stored.ReplyTo.IfSome(reply => embed.WithDescription(
            $"**[Reply To]({JumpLink(deleted.Guild, deleted.Channel, reply)})**"));
        var content = stored.State is MessageState.Live(var text) ? text.Map(found => found.Content) : None;
        embed.AddMessageTextToFields("**Content**", content.IfNone(string.Empty), false);
        const string name = "Reactions";
        var room = Math.Min(FieldLimit, EmbedTextLimit - TextLength(embed) - reserved - name.Length);
        Reactions(reactions ?? ReactionLines.Empty, room).IfSome(text => embed.AddField(name, text));
        return embed;
    }

    /// <summary>
    ///     The reactions field: a line per emoji present (its count, then who reacted), and a line of the removed ones
    ///     with how long each was up. A line too long for <paramref name="room" /> ends "+N more"; counts are never
    ///     cut. None without reactions, or without room for even the counts.
    /// </summary>
    [Pure]
    public static Option<string> Reactions(ReactionLines reactions, int room)
    {
        if (reactions.IsEmpty)
            return None;
        var lines = reactions.Present.Map(line => new FitLine(
                        $"{line.Emoji.Display} {line.Members.Count}:",
                        line.Members.Map(member => UserExtensions.Mention(member.Id)),
                        " "))
                    + (reactions.Removed.IsEmpty
                        ? Seq<FitLine>()
                        :
                        [
                            new FitLine("Removed:", reactions.Removed.Map(removed =>
                                    $"{removed.Emoji.Display} {UserExtensions.Mention(removed.Member.Id)} (up {UpTime(removed.Up)})"),
                                ", ")
                        ]);
        return Fit(lines, room);
    }

    /// <summary>How long something lasted, in its largest whole unit: 2 s, 4 min, 3 h, 2 d.</summary>
    [Pure]
    public static string UpTime(TimeSpan up) => up switch
    {
        { TotalDays: >= 1 } => $"{(int)up.TotalDays} d",
        { TotalHours: >= 1 } => $"{(int)up.TotalHours} h",
        { TotalMinutes: >= 1 } => $"{(int)up.TotalMinutes} min",
        _ => $"{Math.Max(0, (int)up.TotalSeconds)} s"
    };

    /// <summary>The reaction removal log's embed.</summary>
    [Pure]
    public static DiscordEmbedBuilder QuickRemoval(RemovedReaction removed, TimeSpan up, Option<StoredMessage> stored,
        StoredReactor reactor, DateTimeOffset at)
    {
        var key = removed.Key;
        var title = $"Reaction removed in #{removed.ChannelName}";
        var on = stored.Match(message => $"a message by {UserExtensions.Mention(message.ShownAuthor)}",
            () => "a message no longer in the log");
        var author = reactor.Username.Match(name => $"{name.Value} — {title}", () => title);
        var embed = reactor.Avatar.Match(
                avatar => new DiscordEmbedBuilder().WithAuthor(author, null, avatar.Value),
                () => new DiscordEmbedBuilder().WithAuthor(author))
            .WithDescription(
                $"Reaction by {UserExtensions.Mention(key.User)}: {key.Emoji.Display} on {on}, "
                + $"removed {UpTime(up)} after it was added.\n"
                + $"**[Jump to message]({JumpLink(key.Guild, key.Channel, key.Message)})**")
            .WithFooter($"User ID: {key.User}")
            .WithTimestamp(at)
            .WithColor(GrimoireColor.Orange);
        stored.IfSome(message => embed.AddField("Message", message.State is MessageState.Live(var text)
                                                           && text.Map(found => found.Content).Filter(found =>
                                                                   !string.IsNullOrWhiteSpace(found)) is
                                                               { IsSome: true } shown
            ? MarkdownText.Fence(Preview(shown.IfNone(string.Empty))).TrimEnd('\n')
            : NoText));
        return embed;
    }

    /// <summary>The first <see cref="PreviewLength" /> characters, cut at a word when one ends late enough, with "…".</summary>
    [Pure]
    public static string Preview(string text)
    {
        if (text.Length <= PreviewLength)
            return text;
        var cut = text.LastIndexOf(' ', PreviewLength - 1);
        return text[..(cut >= PreviewLength / 2 ? cut : PreviewLength)].TrimEnd() + "…";
    }

    /// <summary>The characters Discord counts against <see cref="EmbedTextLimit" />.</summary>
    [Pure]
    public static int TextLength(DiscordEmbedBuilder embed) =>
        (embed.Title?.Length ?? 0) + (embed.Description?.Length ?? 0) + (embed.Author?.Name?.Length ?? 0)
        + (embed.Footer?.Text?.Length ?? 0) +
        embed.Fields.Sum(field => (field.Name?.Length ?? 0) + (field.Value?.Length ?? 0));

    /// <summary>
    ///     The lines within <paramref name="room" />: each takes as many items as fit after keeping room for the
    ///     shortest form of the lines after it ("head +N more").
    /// </summary>
    private static Option<string> Fit(Seq<FitLine> lines, int room)
    {
        var minimal = lines.Map(line => Line(line, 0).Length);
        if (Enumerable.Sum(minimal) + lines.Count - 1 > room)
            return None;
        var used = 0;
        var text = new StringBuilder();
        foreach (var (line, index) in lines.Select((line, index) => (line, index)))
        {
            var reserve = Enumerable.Sum(minimal.Skip(index + 1)) + (lines.Count - index - 1);
            var budget = room - used - reserve - (index > 0 ? 1 : 0);
            var taken = Enumerable.Range(0, line.Items.Count + 1).Reverse()
                .First(count => count == 0 || Line(line, count).Length <= budget);
            var rendered = Line(line, taken);
            if (index > 0)
                text.Append('\n');
            text.Append(rendered);
            used += rendered.Length + (index > 0 ? 1 : 0);
        }

        return text.ToString();
    }

    private static string Line(FitLine line, int taken)
    {
        var shown = string.Join(line.Separator, line.Items.Take(taken));
        var more = line.Items.Count - taken;
        return line.Head + (shown.Length > 0 ? " " + shown : string.Empty) +
               (more > 0 ? $" +{more} more" : string.Empty);
    }

    /// <summary>The bulk delete log's embed. The dump goes with it as a file.</summary>
    [Pure]
    public static DiscordEmbedBuilder BulkDeleted(BulkDeletedMessages bulk, int saved, Deleter deleter, UserId bot,
        DateTimeOffset at)
    {
        var text = new StringBuilder()
            .Append("**Messages deleted:** ").Append(bulk.Messages.Count)
            .Append(" · **Saved in the log:** ").Append(saved).Append('\n')
            .Append("**Channel:** ").Append(ChannelExtensions.Mention(bulk.Channel.Value)).Append('\n');
        DeletedBy(deleter, bot).IfSome(by => text.Append("**Deleted by:** ").Append(by).Append(deleter switch
        {
            Deleter.Moderator { Reason: { IsSome: true } reason } => $" — {reason.IfNone(string.Empty)}",
            Deleter.Moderator or Deleter.Bot or Deleter.Unknown => string.Empty
        }).Append('\n'));
        text.Append("The saved messages are in the attached file.");
        return new DiscordEmbedBuilder()
            .WithTitle("Bulk message delete")
            .WithDescription(text.ToString())
            .WithTimestamp(at)
            .WithColor(GrimoireColor.Red);
    }

    /// <summary>The dump's file name: UTC, without commas or colons.</summary>
    [Pure]
    public static string BulkFileName(DateTimeOffset at) => $"bulk-delete-{at.UtcDateTime:yyyyMMdd-HHmmss}.md";

    /// <summary>
    ///     The bot, with why it deleted; or the moderator the audit log named. None when nobody is named. A bot that
    ///     deleted through an audit-logged command is shown as the bot.
    /// </summary>
    [Pure]
    public static Option<string> DeletedBy(Deleter deleter, UserId bot) => deleter switch
    {
        Deleter.Bot(var reason) => $"{UserExtensions.Mention(bot)} ({BotDeletionWording(reason)})",
        Deleter.Moderator(var id, _) => UserExtensions.Mention(id),
        Deleter.Unknown => None
    };

    private static string BotDeletionWording(BotDeletion reason) => reason switch
    {
        BotDeletion.ThreadLocked => "thread locked",
        BotDeletion.Spam => "spam",
        BotDeletion.Purged(var by) => $"purged by {UserExtensions.Mention(by)}"
    };

    private static DiscordEmbedBuilder Lead(StoredMessage stored, string title, ChannelId channel, MessageId message,
        DateTimeOffset at)
    {
        var embed = new DiscordEmbedBuilder()
            .WithAuthor(title)
            .AddField("Channel", ChannelExtensions.Mention(channel.Value), true)
            .AddField("Message Id", message.ToString(), true)
            .WithTimestamp(at);
        stored.Avatar.IfSome(avatar => embed.WithThumbnail(avatar));
        return stored.Proxy.Match(
            proxy => embed.AddField("Original Author", UserExtensions.Mention(proxy.OriginalUserId), true)
                .AddField("System Id", proxy.SystemId.Value, true)
                .AddField("Member Id", proxy.MemberId.Value, true),
            () => embed.AddField("Author", UserExtensions.Mention(stored.Author), true));
    }

    private static DiscordEmbedBuilder Before(DiscordEmbedBuilder embed, string text) =>
        embed.AddMessageTextToFields("Before", text);

    private static DiscordEmbedBuilder After(DiscordEmbedBuilder embed, string text) =>
        string.IsNullOrWhiteSpace(text)
            ? embed.AddField("After", NoText)
            : embed.AddMessageTextToFields("After", text);

    private static string JumpLink(GuildId guild, ChannelId channel, MessageId message) =>
        $"https://discord.com/channels/{guild}/{channel}/{message}";

    private sealed record FitLine(string Head, Seq<string> Items, string Separator);
}

/// <summary>The bulk delete's Markdown dump. Pure.</summary>
public static class BulkDump
{
    /// <summary>Discord's upload limit for a server without boosts.</summary>
    public const int MaxBytes = 10 * 1024 * 1024;

    /// <summary>
    ///     The messages in order, each named by its shown author, its last text in a code block, its attachments, and,
    ///     when it was edited, its earlier versions in a collapsed section. Over <see cref="MaxBytes" />, earlier
    ///     versions are left out, longest histories first, and the heading says so.
    /// </summary>
    [Pure]
    public static string Markdown(Seq<StoredMessage> messages, int maxBytes = MaxBytes,
        Seq<StoredReaction> reactions = default)
    {
        var withHistory = toHashSet(messages.Map(message => message.Id));
        var text = Render(messages, withHistory, reactions);
        var longestFirst = toSeq(messages
            .Filter(message => Earlier(message).Count > 0)
            .OrderByDescending(message => Earlier(message).Sum(version => version.Content.Content.Length)));
        foreach (var message in longestFirst)
        {
            if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
                break;
            withHistory = withHistory.Remove(message.Id);
            text = Render(messages, withHistory, reactions);
        }

        return text;
    }

    private static string Render(Seq<StoredMessage> messages, LanguageExt.HashSet<MessageId> withHistory,
        Seq<StoredReaction> reactions)
    {
        var trimmed = messages.Exists(message => Earlier(message).Count > 0 && !withHistory.Contains(message.Id));
        var text = new StringBuilder("# Bulk message delete\n\n")
            .Append(messages.Count).Append(messages.Count == 1 ? " message\n\n" : " messages\n\n");
        if (trimmed)
            text.Append("Some earlier versions of edited messages are left out to keep the file under 10 MiB.\n\n");
        foreach (var message in messages)
        {
            text.Append(Heading(message)).Append("\n\n").Append(MarkdownText.Fence(Last(message)));
            if (!message.Attachments.IsEmpty)
                text.Append("\nAttachments:\n\n")
                    .AppendJoin(string.Empty, message.Attachments.Map(url => $"- <{url}>\n"));
            if (ReactionLines.Of(reactions.Filter(reaction => reaction.Message == message.Id)) is
                { IsEmpty: false } lines)
                text.Append('\n').Append(Reactions(lines));
            if (withHistory.Contains(message.Id) && Earlier(message) is { Count: > 0 } earlier)
                text.Append('\n').Append(History(earlier));
            text.Append('\n');
        }

        return text.ToString();
    }

    /// <summary>The reactions in the delete log's form, with names instead of mentions.</summary>
    private static string Reactions(ReactionLines lines)
    {
        var text = new StringBuilder();
        if (!lines.Present.IsEmpty)
            text.Append("Reactions: ").AppendJoin(" · ", lines.Present.Map(line =>
                    $"{Emoji(line.Emoji)} {line.Members.Count} ({string.Join(", ", line.Members.Map(Name))})"))
                .Append('\n');
        if (!lines.Removed.IsEmpty)
            text.Append("Removed: ").AppendJoin(", ", lines.Removed.Map(removed =>
                    $"{Emoji(removed.Emoji)} {Name(removed.Member)} (up {MessageLogEmbeds.UpTime(removed.Up)})"))
                .Append('\n');
        return text.ToString();
    }

    private static string Name(ReactingMember member) =>
        member.Username.Map(name => MarkdownText.Escape(name.Value)).IfNone(member.Id.ToString());

    /// <summary>A custom emoji's markup doesn't render in a file, so it's shown by name.</summary>
    private static string Emoji(ReactionEmoji emoji) => emoji switch
    {
        ReactionEmoji.Custom { Name.IsSome: true } custom => $":{custom.Name.IfNone(default(EmojiName))}:",
        ReactionEmoji.Custom or ReactionEmoji.Standard => emoji.Display
    };

    private static string Heading(StoredMessage message)
    {
        var name = MarkdownText.Escape(message.Username.Map(username => username.Value).IfNone("Unknown User"));
        var via = message.Proxy.Map(proxy =>
                $" via PluralKit (system `{proxy.SystemId.Value}`, member `{proxy.MemberId.Value}`)")
            .IfNone(string.Empty);
        return $"**{name}** (`{message.ShownAuthor}`){via} · message `{message.Id}`";
    }

    private static string Last(StoredMessage message) =>
        MessageState.Versions(message.History).Last.Map(version => version.Content.Content).IfNone(string.Empty);

    /// <summary>Every version before the last, oldest first.</summary>
    private static Seq<(DateTimeOffset At, MessageContent Content)> Earlier(StoredMessage message) =>
        MessageState.Versions(message.History) is var versions && versions.Count > 1
            ? versions.Take(versions.Count - 1)
            : [];

    private static string History(Seq<(DateTimeOffset At, MessageContent Content)> earlier)
    {
        var text = new StringBuilder("<details>\n<summary>Edited ")
            .Append(earlier.Count).Append(earlier.Count == 1 ? " time" : " times")
            .Append(": earlier versions</summary>\n\n");
        foreach (var (version, index) in earlier.Select((version, index) => (version, index)))
            text.Append(version.At.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss")).Append(" UTC")
                .Append(index == 0 ? " (original)" : string.Empty).Append("\n\n")
                .Append(MarkdownText.Fence(version.Content.Content)).Append('\n');
        return text.Append("</details>\n").ToString();
    }
}
