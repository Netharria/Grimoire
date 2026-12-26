// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Features.Logging.Retention;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using LanguageExt;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Database.Dapper;

/// <summary><c>RetentionSql</c>: the saved-message purge and the profile history trim.</summary>
[Collection(TestCollections.Database)]
public sealed class RetentionSqlTests(GrimoireCoreFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guild = new(1UL);
    private static readonly ChannelId _channel = new(5UL);
    private static readonly UserId _author = new(40UL);
    private static readonly DateTimeOffset _cutoff = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    private DatabaseTestEnv _env = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await factory.ResetDatabase();
        this._env = new DatabaseTestEnv(factory.ConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        await this._env.DisposeAsync();
        await factory.ResetDatabase();
    }

    private Task<int> Save(
        ulong id,
        DateTimeOffset createdAt,
        params (ulong Id, string Url)[] attachments
    ) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.WriteReturning<int>(
                    MessageLogSql.Save(
                        new MessageRecord(
                            new MessageId(id),
                            _guild,
                            _channel,
                            _author,
                            createdAt,
                            MessageContent.Create("hi").ShouldSucceed(),
                            None,
                            toSeq(
                                attachments.Select(file =>
                                    (new AttachmentId(file.Id), AttachmentUrl.FromDiscord(file.Url))
                                )
                            )
                        )
                    )
                ),
                Token
            )
            .ShouldSucceed();

    private Task<int> Purge(int batch = 10) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.Execute(RetentionSql.PurgeMessages(_cutoff, batch)),
                Token
            )
            .ShouldSucceed();

    private Task<RetentionSql.TrimmedCounts> Trim(int keep = 3) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.WriteReturning<RetentionSql.TrimmedCounts>(
                    RetentionSql.TrimHistory(keep)
                ),
                Token
            )
            .ShouldSucceed();

    private Task<int> Raw(string sql, object? parameters = null) =>
        this
            ._env.Run(Db<DatabaseRuntime>.Execute(Sql.Write("Test.Raw", sql, parameters)), Token)
            .ShouldSucceed();

    private Task<Seq<long>> Ids(string sql, object? parameters = null) =>
        this
            ._env.Run(Db<DatabaseRuntime>.Query<long>(Sql.Read("Test.Ids", sql, parameters)), Token)
            .ShouldSucceed();

    private Task<long> Count(string table) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.QuerySingle<long>(
                    Sql.Read("Test.Count", $"""SELECT count(*) FROM "{table}" """)
                ),
                Token
            )
            .ShouldSucceed();

    [Fact]
    public async Task PurgeMessages_DeletesMessagesAtOrBeforeTheCutoff_AndKeepsNewerOnes()
    {
        await this.Save(1, _cutoff.AddDays(-1));
        await this.Save(2, _cutoff);
        await this.Save(3, _cutoff.AddMicroseconds(1));

        (await this.Purge()).ShouldBe(2);

        (await this.Ids("""SELECT "Id" FROM "Messages" ORDER BY "Id" """)).ShouldBe([3L]);
    }

    [Fact]
    public async Task PurgeMessages_DeletesAtMostTheBatch_OldestFirst()
    {
        await this.Save(1, _cutoff.AddDays(-1));
        await this.Save(2, _cutoff.AddDays(-3));
        await this.Save(3, _cutoff.AddDays(-2));

        (await this.Purge(2)).ShouldBe(2);

        (await this.Ids("""SELECT "Id" FROM "Messages" ORDER BY "Id" """)).ShouldBe([1L]);
    }

    [Fact]
    public async Task PurgeMessages_TakesTheMessagesHistoryAttachmentsReactionsAndProxyLinks()
    {
        await this.Save(1, _cutoff.AddDays(-1), (11, "https://cdn.test/a.png"));
        await this.Save(2, _cutoff.AddDays(-1));
        await this.Raw(
            """
            INSERT INTO "Reactions" ("MessageId", "UserId", "GuildId", "Emoji", "ReactedAt")
            VALUES (1, 40, 1, 'x', @At);
            INSERT INTO "ProxiedMessages" ("ProxyMessageId", "OriginalMessageId", "SystemId", "MemberId")
            VALUES (2, 1, 'abcde', 'fghij');
            """,
            new { At = _cutoff }
        );

        (await this.Purge()).ShouldBe(2);

        (await this.Count("MessageHistory")).ShouldBe(0);
        (await this.Count("Attachments")).ShouldBe(0);
        (await this.Count("Reactions")).ShouldBe(0);
        (await this.Count("ProxiedMessages")).ShouldBe(0);
    }

    [Fact]
    public async Task TrimHistory_KeepsTheNewestThreePerMemberAndPerUser_AndCountsWhatItDeleted()
    {
        for (var day = 1; day <= 5; day++)
            await this.Raw(
                """
                INSERT INTO "Avatars" ("UserId", "GuildId", "Timestamp", "FileName")
                VALUES (40, 1, @At, 'a' || @Day), (40, 2, @At, 'b' || @Day);
                INSERT INTO "ServerDisplayNameHistory" ("UserId", "GuildId", "Timestamp", "DisplayName")
                VALUES (40, 1, @At, 'n' || @Day);
                INSERT INTO "UsernameHistory" ("UserId", "Timestamp", "Username") VALUES (40, @At, 'u' || @Day);
                """,
                new { At = _cutoff.AddDays(day), Day = day.ToString() }
            );
        await this.Raw(
            """
            INSERT INTO "Avatars" ("UserId", "GuildId", "Timestamp", "FileName") VALUES (41, 1, @At, 'other');
            INSERT INTO "UsernameHistory" ("UserId", "Timestamp", "Username") VALUES (41, @At, 'other');
            """,
            new { At = _cutoff }
        );

        var trimmed = await this.Trim();

        trimmed.ShouldBe(new RetentionSql.TrimmedCounts(4, 2, 2));
        (
            await this.Ids(
                """
                SELECT extract(day FROM "Timestamp" - @Cutoff)::bigint
                FROM "Avatars"
                WHERE "UserId" = 40 AND "GuildId" = 1
                ORDER BY 1
                """,
                new { Cutoff = _cutoff }
            )
        ).ShouldBe([3L, 4L, 5L]);
        (await this.Count("Avatars")).ShouldBe(7);
        (await this.Count("ServerDisplayNameHistory")).ShouldBe(3);
        (await this.Count("UsernameHistory")).ShouldBe(4);
    }

    [Fact]
    public async Task TrimHistory_WithNothingToTrim_DeletesNothing()
    {
        await this.Raw(
            """INSERT INTO "UsernameHistory" ("UserId", "Timestamp", "Username") VALUES (40, @At, 'u')""",
            new { At = _cutoff }
        );

        (await this.Trim()).ShouldBe(new RetentionSql.TrimmedCounts(0, 0, 0));
    }
}
