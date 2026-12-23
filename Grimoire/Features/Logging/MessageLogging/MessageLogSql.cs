// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Data.Dapper;
using Grimoire.Functional.Data;
using LanguageExt;

namespace Grimoire.Features.Logging.MessageLogging;

/// <summary>A reactor's newest stored username, and newest stored avatar in the guild.</summary>
public sealed record StoredReactor(Option<Username> Username, Option<AvatarUrl> Avatar);

public static class MessageLogSql
{
    /// <summary>
    ///     Saves the message, its first text and its attachments in one statement.
    ///     A message already saved (a replay) writes nothing. Returns the messages saved, 0 or 1: run it with
    ///     <c>Db.WriteReturning</c>.
    /// </summary>
    public static Sql Save(MessageRecord record) =>
        Sql.Write(SaveName, """
                            WITH saved AS (
                                INSERT INTO "Messages" ("Id", "UserId", "GuildId", "ChannelId", "CreatedTimestamp", "ReferencedMessageId")
                                VALUES (@Id, @Author, @Guild, @Channel, @CreatedAt, @ReplyTo)
                                ON CONFLICT ("Id") DO NOTHING
                                RETURNING "Id"
                            ), created AS (
                                INSERT INTO "MessageHistory" ("MessageId", "TimeStamp", "Discriminator", "Content")
                                SELECT "Id", @CreatedAt, 'Created', @Content FROM saved
                            ), attachments AS (
                                INSERT INTO "Attachments" ("Id", "MessageId", "AttachmentUrl")
                                SELECT files.id, saved."Id", files.url
                                FROM saved CROSS JOIN unnest(@AttachmentIds::bigint[], @AttachmentUrls::text[]) AS files(id, url)
                                ON CONFLICT ("Id") DO NOTHING
                            )
                            SELECT count(*)::int FROM saved
                            """, new
        {
            record.Id,
            record.Author,
            record.Guild,
            record.Channel,
            CreatedAt = StoredTime.Of(record.CreatedAt),
            record.ReplyTo,
            record.Content,
            AttachmentIds = record.Attachments.Map(file => unchecked((long)file.Id.Value)).ToArray(),
            AttachmentUrls = record.Attachments.Map(file => file.Url.Value).ToArray()
        });

    public const string SaveName = "MessageLog.Save";
    public const string ForEditName = "MessageLog.ForEdit";
    public const string ForDeleteName = "MessageLog.ForDelete";
    public const string ForBulkName = "MessageLog.ForBulk";
    public const string RecordEditName = "MessageLog.RecordEdit";
    public const string RecordDeleteName = "MessageLog.RecordDelete";
    public const string RecordDeletesName = "MessageLog.RecordDeletes";
    public const string LinkProxyName = "MessageLog.LinkProxy";
    public const string AddReactionName = "MessageLog.AddReaction";
    public const string RemoveReactionName = "MessageLog.RemoveReaction";
    public const string ClearReactionsName = "MessageLog.ClearReactions";
    public const string ReactionsOfName = "MessageLog.ReactionsOf";
    public const string ReactorName = "MessageLog.Reactor";

    /// <summary>The message in this guild, for an edit. A read, so it's retried.</summary>
    public static Sql ForEdit(GuildId guild, MessageId message) =>
        Sql.Read(ForEditName, $"""
                               {StoredSelect}
                               WHERE m."GuildId" = @Guild AND m."Id" = @Message
                               """, new { Guild = guild, Message = message });

    /// <summary>
    ///     A message with its proxy link, the shown author's avatar and username, its attachments and its whole
    ///     history as four parallel arrays in time order.
    /// </summary>
    private const string StoredSelect = """
                                        SELECT m."Id", m."UserId" AS "Author", m."ChannelId", m."CreatedTimestamp" AS "CreatedAt",
                                               m."ReferencedMessageId" AS "ReplyTo",
                                               original."UserId" AS "ProxyAuthor", link."SystemId", link."MemberId",
                                               avatar."FileName" AS "Avatar", username."Username",
                                               ARRAY(SELECT a."AttachmentUrl" FROM "Attachments" a
                                                     WHERE a."MessageId" = m."Id" ORDER BY a."Id") AS "Attachments",
                                               ARRAY(SELECT h."TimeStamp" FROM "MessageHistory" h
                                                     WHERE h."MessageId" = m."Id" ORDER BY h."TimeStamp") AS "HistoryAt",
                                               ARRAY(SELECT h."Discriminator" FROM "MessageHistory" h
                                                     WHERE h."MessageId" = m."Id" ORDER BY h."TimeStamp") AS "HistoryKind",
                                               ARRAY(SELECT h."Content" FROM "MessageHistory" h
                                                     WHERE h."MessageId" = m."Id" ORDER BY h."TimeStamp") AS "HistoryContent",
                                               ARRAY(SELECT COALESCE(h."ModeratorId", 0) FROM "MessageHistory" h
                                                     WHERE h."MessageId" = m."Id" ORDER BY h."TimeStamp") AS "HistoryModerator"
                                        FROM "Messages" m
                                        LEFT JOIN "ProxiedMessages" link ON link."ProxyMessageId" = m."Id"
                                        LEFT JOIN "Messages" original ON original."Id" = link."OriginalMessageId"
                                        LEFT JOIN LATERAL (SELECT "FileName" FROM "Avatars"
                                                           WHERE "UserId" = COALESCE(original."UserId", m."UserId") AND "GuildId" = m."GuildId"
                                                           ORDER BY "Timestamp" DESC LIMIT 1) avatar ON true
                                        LEFT JOIN LATERAL (SELECT "Username" FROM "UsernameHistory"
                                                           WHERE "UserId" = COALESCE(original."UserId", m."UserId")
                                                           ORDER BY "Timestamp" DESC LIMIT 1) username ON true
                                        """;

    /// <summary>The message in this guild, for a delete. A read, so it's retried.</summary>
    public static Sql ForDelete(GuildId guild, MessageId message) =>
        Sql.Read(ForDeleteName, $"""
                                 {StoredSelect}
                                 WHERE m."GuildId" = @Guild AND m."Id" = @Message
                                 """, new { Guild = guild, Message = message });

    /// <summary>The saved ones among these messages in this guild, in message order. A read, so it's retried.</summary>
    public static Sql ForBulk(GuildId guild, Seq<MessageId> messages) =>
        Sql.Read(ForBulkName, $"""
                               {StoredSelect}
                               WHERE m."GuildId" = @Guild AND m."Id" = ANY(@Messages::bigint[])
                               ORDER BY m."Id"
                               """, new { Guild = guild, Messages = DatabaseColumns.Ids(messages) });

    /// <summary>
    ///     The edit, keyed by Discord's edit time, so a replay writes nothing. 0 rows when the message was purged
    ///     meanwhile, or the edit is already recorded.
    /// </summary>
    public static Sql RecordEdit(MessageId message, MessageContent content, DateTimeOffset at) =>
        Sql.Write(RecordEditName, """
                                  WITH found AS (SELECT "Id" FROM "Messages" WHERE "Id" = @Message FOR KEY SHARE)
                                  INSERT INTO "MessageHistory" ("MessageId", "TimeStamp", "Discriminator", "Content")
                                  SELECT "Id", @At, 'Edited', @Content FROM found
                                  ON CONFLICT DO NOTHING
                                  """,
            new { Message = message, At = StoredTime.Of(at), Content = content });

    /// <summary>The delete, with the moderator or bot when one is named. 0 rows when the message was purged.</summary>
    public static Sql RecordDelete(MessageId message, Option<ModeratorId> by, DateTimeOffset at) =>
        Sql.Write(RecordDeleteName, """
                                    WITH found AS (SELECT "Id" FROM "Messages" WHERE "Id" = @Message FOR KEY SHARE)
                                    INSERT INTO "MessageHistory" ("MessageId", "TimeStamp", "Discriminator", "ModeratorId")
                                    SELECT "Id", @At, @Kind, @By FROM found
                                    ON CONFLICT DO NOTHING
                                    """,
            new
            {
                Message = message,
                At = StoredTime.Of(at),
                Kind = by.IsSome
                    ? nameof(MessageHistoryKind.DeletedByModerator)
                    : nameof(MessageHistoryKind.Deleted),
                By = by
            });

    /// <summary>Each of these messages deleted, unattributed. Those purged meanwhile are skipped.</summary>
    public static Sql RecordDeletes(Seq<MessageId> messages, DateTimeOffset at) =>
        Sql.Write(RecordDeletesName, """
                                     WITH found AS (SELECT "Id" FROM "Messages" WHERE "Id" = ANY(@Messages::bigint[]) FOR KEY SHARE)
                                     INSERT INTO "MessageHistory" ("MessageId", "TimeStamp", "Discriminator")
                                     SELECT "Id", @At, 'Deleted' FROM found
                                     ON CONFLICT DO NOTHING
                                     """,
            new { Messages = DatabaseColumns.Ids(messages), At = StoredTime.Of(at) });

    /// <summary>
    ///     Links a PluralKit proxy to the original it replaced, when both are saved. 0 rows when either was purged or
    ///     isn't saved, or the link exists.
    /// </summary>
    public static Sql LinkProxy(ProxiedMessageLink link) =>
        Sql.Write(LinkProxyName, """
                                 WITH found AS (SELECT "Id" FROM "Messages" WHERE "Id" IN (@Proxy, @Original) FOR KEY SHARE)
                                 INSERT INTO "ProxiedMessages" ("ProxyMessageId", "OriginalMessageId", "SystemId", "MemberId")
                                 SELECT @Proxy, @Original, @System, @Member
                                 WHERE (SELECT count(*) FROM found) = 2
                                 ON CONFLICT DO NOTHING
                                 """,
            new
            {
                Proxy = link.ProxyMessageId,
                Original = link.OriginalMessageId,
                System = link.SystemId,
                Member = link.MemberId
            });

    /// <summary>
    ///     Records a reaction on a saved message in this guild, or revives it after its removal with the new time. A
    ///     reaction already present keeps its time, so a replayed add changes nothing. 0 rows when the message isn't
    ///     saved, or the reaction is already present.
    /// </summary>
    public static Sql AddReaction(ReactionKey key, DateTimeOffset at) =>
        Sql.Write(AddReactionName, """
                                   WITH found AS (SELECT "Id" FROM "Messages"
                                                  WHERE "Id" = @Message AND "GuildId" = @Guild FOR KEY SHARE)
                                   INSERT INTO "Reactions" ("MessageId", "UserId", "GuildId", "Emoji", "ReactedAt")
                                   SELECT "Id", @User, @Guild, @Emoji, @At FROM found
                                   ON CONFLICT ("MessageId", "UserId", "Emoji")
                                   DO UPDATE SET "ReactedAt" = excluded."ReactedAt", "RemovedAt" = NULL
                                   WHERE "Reactions"."RemovedAt" IS NOT NULL
                                   """,
            new
            {
                key.Message,
                key.Guild,
                key.User,
                key.Emoji,
                At = StoredTime.Of(at)
            });

    /// <summary>
    ///     Marks a present reaction removed. One row: the time it was added, or None when there was no present
    ///     reaction. Run it with <c>Db.WriteReturning</c>.
    /// </summary>
    public static Sql RemoveReaction(ReactionKey key, DateTimeOffset at) =>
        Sql.Write(RemoveReactionName, """
                                      WITH removed AS (
                                          UPDATE "Reactions" SET "RemovedAt" = @At
                                          WHERE "MessageId" = @Message AND "UserId" = @User AND "Emoji" = @Emoji
                                            AND "RemovedAt" IS NULL
                                          RETURNING "ReactedAt"
                                      )
                                      SELECT (SELECT "ReactedAt" FROM removed) AS "ReactedAt"
                                      """,
            new { key.Message, key.User, key.Emoji, At = StoredTime.Of(at) });

    /// <summary>Marks every present reaction on the message removed, or only those with this emoji.</summary>
    public static Sql ClearReactions(MessageId message, Option<ReactionEmoji> emoji, DateTimeOffset at) =>
        Sql.Write(ClearReactionsName, """
                                      UPDATE "Reactions" SET "RemovedAt" = @At
                                      WHERE "MessageId" = @Message AND "RemovedAt" IS NULL
                                        AND (@Emoji::varchar IS NULL OR "Emoji" = @Emoji::varchar)
                                      """,
            new { Message = message, Emoji = emoji, At = StoredTime.Of(at) });

    /// <summary>
    ///     Every recorded reaction on these messages, present or removed, with the reactor's newest username: by
    ///     message, then by when each was added. A read, so it's retried.
    /// </summary>
    public static Sql ReactionsOf(Seq<MessageId> messages) =>
        Sql.Read(ReactionsOfName, """
                                  SELECT r."MessageId" AS "Message", r."UserId" AS "User", r."Emoji", r."ReactedAt",
                                         r."RemovedAt", username."Username"
                                  FROM "Reactions" r
                                  LEFT JOIN LATERAL (SELECT "Username" FROM "UsernameHistory"
                                                     WHERE "UserId" = r."UserId"
                                                     ORDER BY "Timestamp" DESC LIMIT 1) username ON true
                                  WHERE r."MessageId" = ANY(@Messages::bigint[])
                                  ORDER BY r."MessageId", r."ReactedAt", r."UserId"
                                  """, new { Messages = DatabaseColumns.Ids(messages) });

    /// <summary>The reactor's newest username, and newest avatar in the guild. One row. A read, so it's retried.</summary>
    public static Sql Reactor(GuildId guild, UserId user) =>
        Sql.Read(ReactorName, """
                              SELECT (SELECT "Username" FROM "UsernameHistory" WHERE "UserId" = @User
                                      ORDER BY "Timestamp" DESC LIMIT 1) AS "Username",
                                     (SELECT "FileName" FROM "Avatars" WHERE "UserId" = @User AND "GuildId" = @Guild
                                      ORDER BY "Timestamp" DESC LIMIT 1) AS "Avatar"
                              """, new { Guild = guild, User = user });

    /// <summary>A row of <see cref="ReactionsOf" />.</summary>
    public sealed record StoredReactionRow(
        MessageId Message,
        UserId User,
        ReactionEmoji Emoji,
        DateTimeOffset ReactedAt,
        Option<DateTimeOffset> RemovedAt,
        Option<Username> Username)
    {
        public StoredReaction ToStored() =>
            new(Message, User, Emoji, ReactedAt,
                ReactionState.Of(RemovedAt.Match(at => (DateTimeOffset?)at, () => null)), Username);
    }

    /// <summary>A row of <see cref="ForEdit" />, <see cref="ForDelete" /> and <see cref="ForBulk" />.</summary>
    public sealed record StoredRow(
        long Id,
        long Author,
        long ChannelId,
        DateTimeOffset CreatedAt,
        Option<MessageId> ReplyTo,
        Option<UserId> ProxyAuthor,
        Option<PluralKitSystemId> SystemId,
        Option<PluralKitMemberId> MemberId,
        Option<AvatarUrl> Avatar,
        Option<Username> Username,
        Array Attachments,
        Array HistoryAt,
        Array HistoryKind,
        Array HistoryContent,
        Array HistoryModerator)
    {
        public StoredMessage ToStored() =>
            new(new MessageId(unchecked((ulong)Id)),
                new UserId(unchecked((ulong)Author)),
                new ChannelId(unchecked((ulong)ChannelId)),
                CreatedAt,
                ReplyTo,
                from author in ProxyAuthor
                from system in SystemId
                from member in MemberId
                select new ProxyAuthor(author, system, member),
                Avatar.Map(avatar => avatar.Value),
                Username,
                toSeq(Attachments.Cast<string>()),
                History());

        /// <summary>
        ///     The four history arrays, zipped back into rows. A text row without text is left out, and a moderator
        ///     delete without a moderator reads as a delete.
        /// </summary>
        private Seq<MessageHistoryRow> History()
        {
            var kinds = HistoryKind.Cast<string>().ToArray();
            var contents = HistoryContent.Cast<string?>().ToArray();
            var moderators = HistoryModerator.Cast<long>().ToArray();
            return toSeq(HistoryAt.Cast<DateTime>().Select((at, index) => Row(
                new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)),
                Enum.Parse<MessageHistoryKind>(kinds[index]),
                Optional(contents[index]).Bind(text => MessageContent.Create(text).ToOption()),
                moderators[index] == 0 ? None : Some(new ModeratorId(unchecked((ulong)moderators[index])))))).Somes();
        }

        private static Option<MessageHistoryRow> Row(DateTimeOffset at, MessageHistoryKind kind,
            Option<MessageContent> content, Option<ModeratorId> moderator) =>
            kind switch
            {
                MessageHistoryKind.Created =>
                    content.Map(MessageHistoryRow (text) => new MessageHistoryRow.Created(at, text)),
                MessageHistoryKind.Edited =>
                    content.Map(MessageHistoryRow (text) => new MessageHistoryRow.Edited(at, text)),
                MessageHistoryKind.Deleted => new MessageHistoryRow.Deleted(at),
                MessageHistoryKind.DeletedByModerator => moderator.Match<MessageHistoryRow>(
                    by => new MessageHistoryRow.DeletedByModerator(at, by),
                    () => new MessageHistoryRow.Deleted(at)),
                _ => throw new InvariantViolationException($"A stored message history row has an unknown kind, {kind}.")
            };
    }
}

/// <summary>The kinds of rows in a message's history, by the name the <c>Discriminator</c> column stores.</summary>
public enum MessageHistoryKind
{
    Created,
    Edited,
    Deleted,
    DeletedByModerator
}

/// <summary>The member behind a PluralKit proxy, from its stored link.</summary>
public sealed record ProxyAuthor(UserId OriginalUserId, PluralKitSystemId SystemId, PluralKitMemberId MemberId);

/// <summary>A recorded reaction as the delete logs read it.</summary>
/// <param name="Username">The reactor's newest stored username.</param>
public sealed record StoredReaction(
    MessageId Message,
    UserId User,
    ReactionEmoji Emoji,
    DateTimeOffset ReactedAt,
    ReactionState State,
    Option<Username> Username);

/// <summary>A saved message as the edit, delete and bulk delete logs read it.</summary>
/// <param name="Author">Who posted it: a webhook's own id for a PluralKit proxy.</param>
/// <param name="Proxy">The member behind a proxy, from its stored link.</param>
/// <param name="Avatar">The shown author's newest stored avatar in the guild.</param>
/// <param name="Username">The shown author's newest stored username.</param>
public sealed record StoredMessage(
    MessageId Id,
    UserId Author,
    ChannelId Channel,
    DateTimeOffset CreatedAt,
    Option<MessageId> ReplyTo,
    Option<ProxyAuthor> Proxy,
    Option<string> Avatar,
    Option<Username> Username,
    Seq<string> Attachments,
    Seq<MessageHistoryRow> History)
{
    public MessageState State => MessageState.Of(History);

    /// <summary>The account the logs name: the member behind a proxy, else the poster.</summary>
    public UserId ShownAuthor => Proxy.Map(proxy => proxy.OriginalUserId).IfNone(Author);
}
