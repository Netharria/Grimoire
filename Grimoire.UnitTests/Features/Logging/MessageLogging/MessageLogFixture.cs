// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Functional.Discord;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Logging.MessageLogging;

/// <summary>Messages as the log reads them, built from history rows.</summary>
internal static class MessageLogFixture
{
    public static readonly ChannelId Channel = new(501);
    public static readonly MessageId TheMessage = new(900);
    public static readonly UserId Author = new(40);
    public static readonly UserId Original = new(41);
    public static readonly DateTimeOffset Created = At.AddMinutes(-5);

    public static readonly ProxyAuthor Proxy = new(
        Original,
        PluralKitSystemId.Create("abcde").ShouldSucceed(),
        PluralKitMemberId.Create("fghij").ShouldSucceed()
    );

    public static MessageContent Text(string text) => MessageContent.Create(text).ShouldSucceed();

    public static MessageHistoryRow CreatedRow(string text) =>
        new MessageHistoryRow.Created(Created, Text(text));

    public static MessageHistoryRow Edited(int minutes, string text) =>
        new MessageHistoryRow.Edited(Created.AddMinutes(minutes), Text(text));

    public static MessageHistoryRow Deleted(int minutes) =>
        new MessageHistoryRow.Deleted(Created.AddMinutes(minutes));

    public static StoredMessage Stored(
        string text = "hello",
        Seq<MessageHistoryRow> more = default,
        Option<ProxyAuthor> proxy = default,
        UserId? author = null,
        MessageId? id = null,
        Seq<string> attachments = default,
        string? username = "user1",
        Option<MessageId> replyTo = default
    ) =>
        new(
            id ?? TheMessage,
            author ?? Author,
            Channel,
            Created,
            replyTo,
            proxy,
            None,
            Optional(username).Map(name => Username.FromDiscord(name)),
            attachments,
            [CreatedRow(text), .. more]
        );

    /// <summary>The row a query returns for <paramref name="stored" />, as Postgres sends it.</summary>
    public static MessageLogSql.StoredRow Row(StoredMessage stored) =>
        new(
            (long)stored.Id.Value,
            (long)stored.Author.Value,
            (long)stored.Channel.Value,
            stored.CreatedAt,
            stored.ReplyTo,
            stored.Proxy.Map(proxy => proxy.OriginalUserId),
            stored.Proxy.Map(proxy => proxy.SystemId),
            stored.Proxy.Map(proxy => proxy.MemberId),
            stored.Avatar.Map(avatar => AvatarUrl.FromDiscord(avatar)),
            stored.Username,
            stored.Attachments.ToArray(),
            stored.History.Map(row => row.At.UtcDateTime).ToArray(),
            stored.History.Map(row => Columns(row).Kind.ToString()).ToArray(),
            stored.History.Map(row => Columns(row).Content).ToArray(),
            stored.History.Map(row => Columns(row).Moderator).ToArray()
        );

    private static (MessageHistoryKind Kind, string? Content, long Moderator) Columns(
        MessageHistoryRow row
    ) =>
        row switch
        {
            MessageHistoryRow.Created created => (
                MessageHistoryKind.Created,
                created.Content.Value,
                0
            ),
            MessageHistoryRow.Edited edited => (MessageHistoryKind.Edited, edited.Content.Value, 0),
            MessageHistoryRow.Deleted => (MessageHistoryKind.Deleted, null, 0),
            MessageHistoryRow.DeletedByModerator deleted => (
                MessageHistoryKind.DeletedByModerator,
                null,
                (long)deleted.By.Value
            ),
        };

    public static DeleteAuditEntry Entry(
        long id,
        int count = 1,
        int minutesAgo = 0,
        UserId? author = null,
        ChannelId? channel = null,
        DeleteAuditKind kind = DeleteAuditKind.Message,
        string? reason = null
    ) =>
        new(
            new AuditEntryId((ulong)id),
            kind,
            channel ?? Channel,
            kind is DeleteAuditKind.Bulk ? None : Some(author ?? Author),
            Some(Moderator),
            count,
            At.AddMinutes(-minutesAgo),
            Optional(reason)
        );
}
