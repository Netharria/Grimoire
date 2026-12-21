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

/// <summary>The edit, delete and bulk delete logs. Pure.</summary>
public static class MessageLogEmbeds
{
    /// <summary>Above this many characters of before and after together, the edit log is two embeds.</summary>
    public const int EditSplitLength = 5000;

    /// <summary>What an edit to no text shows as its "After".</summary>
    public const string NoText = "*(no text)*";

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

    /// <summary>The delete log's embed, before its attachments are added.</summary>
    [Pure]
    public static DiscordEmbedBuilder Deleted(StoredMessage stored, DeletedMessage deleted, Deleter deleter, UserId bot,
        DateTimeOffset at)
    {
        var embed = Lead(stored, $"Message deleted in #{deleted.ChannelName}", deleted.Channel, deleted.Message, at)
            .WithColor(GrimoireColor.Red);
        DeletedBy(deleter, bot).IfSome(text => embed.AddField("Deleted By", text, true));
        stored.ReplyTo.IfSome(reply => embed.WithDescription(
            $"**[Reply To]({JumpLink(deleted.Guild, deleted.Channel, reply)})**"));
        var content = stored.State is MessageState.Live(var text) ? text.Map(found => found.Content) : None;
        return embed.AddMessageTextToFields("**Content**", content.IfNone(string.Empty), false);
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
            _ => string.Empty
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
        _ => None
    };

    private static string BotDeletionWording(BotDeletion reason) => reason switch
    {
        BotDeletion.ThreadLocked => "thread locked",
        BotDeletion.Spam => "spam",
        BotDeletion.Purged(var by) => $"purged by {UserExtensions.Mention(by)}",
        _ => "deleted by the bot"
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
    public static string Markdown(Seq<StoredMessage> messages, int maxBytes = MaxBytes)
    {
        var withHistory = toHashSet(messages.Map(message => message.Id));
        var text = Render(messages, withHistory);
        var longestFirst = toSeq(messages
            .Filter(message => Earlier(message).Count > 0)
            .OrderByDescending(message => Earlier(message).Sum(version => version.Content.Content.Length)));
        foreach (var message in longestFirst)
        {
            if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
                break;
            withHistory = withHistory.Remove(message.Id);
            text = Render(messages, withHistory);
        }

        return text;
    }

    private static string Render(Seq<StoredMessage> messages, LanguageExt.HashSet<MessageId> withHistory)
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
            if (withHistory.Contains(message.Id) && Earlier(message) is { Count: > 0 } earlier)
                text.Append('\n').Append(History(earlier));
            text.Append('\n');
        }

        return text.ToString();
    }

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
