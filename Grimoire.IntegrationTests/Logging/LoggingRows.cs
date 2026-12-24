// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Features.Logging.UserLogging;
using Grimoire.Functional.Data;
using Grimoire.IntegrationTests.Database.Dapper;
using LanguageExt;

namespace Grimoire.IntegrationTests.Logging;

/// <summary>
///     Test reads and seeds of the logging tables: through the production statements where one reads or writes them,
///     and as stored where none does.
/// </summary>
internal static class LoggingRows
{
    /// <summary>Makes every insert into <c>Messages</c> fail, until <see cref="AcceptMessages" />.</summary>
    public static Sql RefuseMessages =>
        Sql.Write(
            "Test.Messages.Refuse",
            """
            ALTER TABLE "Messages" ADD CONSTRAINT "TestRefusesMessages" CHECK (false) NOT VALID
            """
        );

    /// <summary>Undoes <see cref="RefuseMessages" />.</summary>
    public static Sql AcceptMessages =>
        Sql.Write(
            "Test.Messages.Accept",
            """
            ALTER TABLE "Messages" DROP CONSTRAINT "TestRefusesMessages"
            """
        );

    /// <summary>A saved message with its history, as the delete log reads it.</summary>
    public static async Task<Option<StoredMessage>> MessageAsync(
        this DatabaseTestEnv rows,
        GuildId guild,
        MessageId message
    ) =>
        (await rows.Optional<MessageLogSql.StoredRow>(MessageLogSql.ForDelete(guild, message))).Map(
            row => row.ToStored()
        );

    /// <summary>The saved message's attachment URLs, or none when it isn't saved.</summary>
    public static async Task<Seq<string>> AttachmentsAsync(
        this DatabaseTestEnv rows,
        GuildId guild,
        ulong message
    ) =>
        (await rows.MessageAsync(guild, new MessageId(message))).Match(
            saved => saved.Attachments,
            () => Seq<string>.Empty
        );

    /// <summary>Whether the message is saved, in any guild.</summary>
    public static Task<bool> IsSavedAsync(this DatabaseTestEnv rows, ulong message) =>
        rows.Single<bool>(
            Sql.Read(
                "Test.Messages.IsSaved",
                """
                SELECT EXISTS (SELECT 1 FROM "Messages" WHERE "Id" = @Message)
                """,
                new { Message = new MessageId(message) }
            )
        );

    /// <summary>The ids of the saved messages in the guild, in id order.</summary>
    public static async Task<Seq<MessageId>> MessageIdsAsync(
        this DatabaseTestEnv rows,
        GuildId guild
    ) =>
        await rows.Query<MessageId>(
            Sql.Read(
                "Test.Messages.Ids",
                """
                SELECT "Id" FROM "Messages" WHERE "GuildId" = @Guild ORDER BY "Id"
                """,
                new { Guild = guild }
            )
        );

    /// <summary>The message's history rows of one kind, in time order.</summary>
    public static Task<Seq<StoredHistory>> HistoryAsync(
        this DatabaseTestEnv rows,
        ulong message,
        MessageHistoryKind kind
    ) =>
        rows.Query<StoredHistory>(
            Sql.Read(
                "Test.MessageHistory.OfKind",
                """
                SELECT "TimeStamp" AS "At", "Content", "ModeratorId"
                FROM "MessageHistory"
                WHERE "MessageId" = @Message AND "Discriminator" = @Kind
                ORDER BY "TimeStamp"
                """,
                new { Message = new MessageId(message), Kind = kind.ToString() }
            )
        );

    /// <summary>Whether the message has any history row.</summary>
    public static Task<bool> HasHistoryAsync(this DatabaseTestEnv rows, ulong message) =>
        rows.Single<bool>(
            Sql.Read(
                "Test.MessageHistory.Any",
                """
                SELECT EXISTS (SELECT 1 FROM "MessageHistory" WHERE "MessageId" = @Message)
                """,
                new { Message = new MessageId(message) }
            )
        );

    /// <summary>
    ///     Saves a message with the production statement, with its text as its first history row and its attachments.
    /// </summary>
    public static async Task SaveMessageAsync(
        this DatabaseTestEnv rows,
        ulong id,
        GuildId guild,
        ChannelId channel,
        UserId author,
        DateTimeOffset createdAt,
        string content = "saved earlier",
        params (ulong Id, string Url)[] attachments
    ) =>
        (
            await rows.WriteReturning<int>(
                MessageLogSql.Save(
                    new MessageRecord(
                        new MessageId(id),
                        guild,
                        channel,
                        author,
                        createdAt,
                        MessageContent.Create(content).ShouldSucceed(),
                        Option<MessageId>.None,
                        Prelude
                            .toSeq(attachments)
                            .Map(file =>
                                (new AttachmentId(file.Id), AttachmentUrl.FromDiscord(file.Url))
                            )
                    )
                )
            )
        ).ShouldBe(1);

    /// <summary>A message's recorded reactions, present or removed, as the delete logs read them.</summary>
    public static async Task<Seq<StoredReaction>> ReactionsAsync(
        this DatabaseTestEnv rows,
        ulong message
    ) =>
        (
            await rows.Query<MessageLogSql.StoredReactionRow>(
                MessageLogSql.ReactionsOf([new MessageId(message)])
            )
        ).Map(row => row.ToStored());

    /// <summary>The ids of the messages that have recorded reactions, one per reaction, in id order.</summary>
    public static Task<Seq<MessageId>> ReactedMessagesAsync(this DatabaseTestEnv rows) =>
        rows.Query<MessageId>(
            Sql.Read(
                "Test.Reactions.Messages",
                """
                SELECT "MessageId" FROM "Reactions" ORDER BY "MessageId"
                """
            )
        );

    /// <summary>Every proxy link: the proxy, its original, and PluralKit's system and member.</summary>
    public static Task<Seq<StoredLink>> LinksAsync(this DatabaseTestEnv rows) =>
        rows.Query<StoredLink>(
            Sql.Read(
                "Test.ProxiedMessages.All",
                """
                SELECT "ProxyMessageId" AS "Proxy", "OriginalMessageId" AS "Original",
                       "SystemId" AS "System", "MemberId" AS "Member"
                FROM "ProxiedMessages" ORDER BY "ProxyMessageId"
                """
            )
        );

    /// <summary>
    ///     Records the member's username, display name and avatar with the production statement, each only if it
    ///     differs from the newest.
    /// </summary>
    public static Task RecordProfileAsync(
        this DatabaseTestEnv rows,
        GuildId guild,
        UserId user,
        string username,
        string displayName,
        string avatar,
        DateTimeOffset at
    ) =>
        rows.Execute(
            UserLogSql.Record(
                Profile(guild, user, username, displayName, avatar),
                [ProfileField.Username, ProfileField.DisplayName, ProfileField.Avatar],
                at
            )
        );

    /// <summary>Records the user's username with the production statement, if it differs from the newest.</summary>
    public static Task RecordUsernameAsync(
        this DatabaseTestEnv rows,
        UserId user,
        string username,
        DateTimeOffset at
    ) => rows.Execute(UserLogSql.RecordUsername(user, Username.FromDiscord(username), at));

    /// <summary>A display name row with no name, as stored.</summary>
    public static Sql AddEmptyDisplayName(GuildId guild, UserId user, DateTimeOffset at) =>
        Sql.Write(
            "Test.DisplayNames.AddEmpty",
            """
            INSERT INTO "ServerDisplayNameHistory" ("UserId", "GuildId", "DisplayName", "Timestamp")
            VALUES (@User, @Guild, NULL, @At)
            """,
            new
            {
                User = user,
                Guild = guild,
                At = at,
            }
        );

    /// <summary>Records the member's display name with the production statement, if it differs from the newest.</summary>
    public static Task RecordDisplayNameAsync(
        this DatabaseTestEnv rows,
        GuildId guild,
        UserId user,
        string displayName,
        DateTimeOffset at
    ) =>
        rows.Execute(
            UserLogSql.Record(
                Profile(guild, user, "unused", displayName, "unused"),
                [ProfileField.DisplayName],
                at
            )
        );

    /// <summary>Records the member's avatar with the production statement, if it differs from the newest.</summary>
    public static Task RecordAvatarAsync(
        this DatabaseTestEnv rows,
        GuildId guild,
        UserId user,
        string avatar,
        DateTimeOffset at
    ) =>
        rows.Execute(
            UserLogSql.Record(
                Profile(guild, user, "unused", "unused", avatar),
                [ProfileField.Avatar],
                at
            )
        );

    private static MemberProfile Profile(
        GuildId guild,
        UserId user,
        string username,
        string displayName,
        string avatar
    ) =>
        new(
            guild,
            user,
            Username.FromDiscord(username),
            DisplayName.FromDiscord(displayName),
            true,
            AvatarUrl.FromDiscord(avatar),
            avatar
        );

    /// <summary>The user's usernames, oldest first.</summary>
    public static Task<Seq<string>> UsernamesAsync(this DatabaseTestEnv rows, UserId user) =>
        rows.Query<string>(
            Sql.Read(
                "Test.UsernameHistory.Of",
                """
                SELECT "Username" FROM "UsernameHistory" WHERE "UserId" = @User ORDER BY "Timestamp"
                """,
                new { User = user }
            )
        );

    /// <summary>Every user's usernames, oldest first.</summary>
    public static Task<Seq<StoredUsername>> AllUsernamesAsync(this DatabaseTestEnv rows) =>
        rows.Query<StoredUsername>(
            Sql.Read(
                "Test.UsernameHistory.All",
                """
                SELECT "UserId", "Username" FROM "UsernameHistory" ORDER BY "Timestamp"
                """
            )
        );

    /// <summary>Every user's avatars in every guild, oldest first.</summary>
    public static Task<Seq<StoredAvatar>> AllAvatarsAsync(this DatabaseTestEnv rows) =>
        rows.Query<StoredAvatar>(
            Sql.Read(
                "Test.Avatars.All",
                """
                SELECT "UserId", "GuildId", "FileName" FROM "Avatars" ORDER BY "Timestamp"
                """
            )
        );

    /// <summary>Whether any message has a history row of this kind.</summary>
    public static Task<bool> AnyHistoryAsync(this DatabaseTestEnv rows, MessageHistoryKind kind) =>
        rows.Single<bool>(
            Sql.Read(
                "Test.MessageHistory.AnyOfKind",
                """
                SELECT EXISTS (SELECT 1 FROM "MessageHistory" WHERE "Discriminator" = @Kind)
                """,
                new { Kind = kind.ToString() }
            )
        );

    /// <summary>The user's avatar file names in every guild, oldest first.</summary>
    public static Task<Seq<string>> AvatarsAsync(this DatabaseTestEnv rows, UserId user) =>
        rows.Query<string>(
            Sql.Read(
                "Test.Avatars.Of",
                """
                SELECT "FileName" FROM "Avatars" WHERE "UserId" = @User ORDER BY "Timestamp"
                """,
                new { User = user }
            )
        );

    /// <summary>The user's display names, oldest first, in every guild or only <paramref name="guild" />.</summary>
    public static Task<Seq<StoredDisplayName>> DisplayNamesAsync(
        this DatabaseTestEnv rows,
        UserId? user = null,
        GuildId? guild = null
    ) =>
        rows.Query<StoredDisplayName>(
            Sql.Read(
                "Test.ServerDisplayNameHistory.Of",
                """
                SELECT "GuildId", "DisplayName", "Timestamp", "UserId" FROM "ServerDisplayNameHistory"
                WHERE (@User::bigint IS NULL OR "UserId" = @User)
                  AND (@Guild::bigint IS NULL OR "GuildId" = @Guild)
                ORDER BY "Timestamp"
                """,
                new
                {
                    User = user is { } u ? unchecked((long)u.Value) : (long?)null,
                    Guild = guild is { } g ? unchecked((long)g.Value) : (long?)null,
                }
            )
        );

    /// <summary>Deletes the user's usernames and avatars.</summary>
    public static Sql ForgetHistory(UserId user) =>
        Sql.Write(
            "Test.UserHistory.Forget",
            """
            DELETE FROM "UsernameHistory" WHERE "UserId" = @User;
            DELETE FROM "Avatars" WHERE "UserId" = @User;
            """,
            new { User = user }
        );

    /// <summary>Deletes the user's usernames.</summary>
    public static Sql ForgetUsernames(UserId user) =>
        Sql.Write(
            "Test.Usernames.Forget",
            """
            DELETE FROM "UsernameHistory" WHERE "UserId" = @User
            """,
            new { User = user }
        );

    /// <summary>Deletes the user's display names in every guild.</summary>
    public static Sql ForgetDisplayNames(UserId user) =>
        Sql.Write(
            "Test.DisplayNames.Forget",
            """
            DELETE FROM "ServerDisplayNameHistory" WHERE "UserId" = @User
            """,
            new { User = user }
        );

    /// <summary>Deletes the guild's display names and avatars.</summary>
    public static Sql ForgetGuildProfiles(GuildId guild) =>
        Sql.Write(
            "Test.GuildProfiles.Forget",
            """
            DELETE FROM "ServerDisplayNameHistory" WHERE "GuildId" = @Guild;
            DELETE FROM "Avatars" WHERE "GuildId" = @Guild;
            """,
            new { Guild = guild }
        );

    /// <summary>One history row of a message, as stored.</summary>
    public sealed record StoredHistory(DateTimeOffset At, string? Content, long? ModeratorId)
    {
        public ModeratorId? Moderator =>
            this.ModeratorId is { } id ? new ModeratorId(unchecked((ulong)id)) : null;
    }

    /// <summary>A proxy link, as stored.</summary>
    public sealed record StoredLink(long Proxy, long Original, string System, string Member);

    /// <summary>A display name row, as stored.</summary>
    public sealed record StoredDisplayName(
        long GuildId,
        string? DisplayName,
        DateTimeOffset Timestamp,
        long UserId
    );

    /// <summary>A username row, as stored.</summary>
    public sealed record StoredUsername(long UserId, string Username);

    /// <summary>An avatar row, as stored.</summary>
    public sealed record StoredAvatar(long UserId, long GuildId, string FileName);
}
