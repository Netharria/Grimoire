// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using LanguageExt;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Database.Dapper;

[Collection(TestCollections.Database)]
public sealed class MessageLogSqlTests(GrimoireCoreFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guild = new(1UL);
    private static readonly ChannelId _channel = new(5UL);
    private static readonly UserId _author = new(40UL);
    private static readonly UserId _original = new(41UL);
    private static readonly DateTimeOffset _at = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    private static readonly ReactionEmoji _thumbsUp = ReactionEmoji
        .Standard.Create("👍")
        .ShouldSucceed();

    private static readonly ReactionEmoji _party = ReactionEmoji
        .Custom.Create(new EmojiId(301), EmojiName.Create("party").ShouldSucceed(), true)
        .ShouldSucceed();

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

    private static MessageContent Text(string text) => MessageContent.Create(text).ShouldSucceed();

    private static MessageRecord Record(
        ulong id,
        string text = "hi",
        UserId? author = null,
        GuildId? guild = null,
        Option<MessageId> replyTo = default,
        params (ulong Id, string Url)[] attachments
    ) =>
        new(
            new MessageId(id),
            guild ?? _guild,
            _channel,
            author ?? _author,
            _at.AddTicks(7),
            Text(text),
            replyTo,
            toSeq(
                attachments.Select(file =>
                    (new AttachmentId(file.Id), AttachmentUrl.FromDiscord(file.Url))
                )
            )
        );

    private async Task<int> Save(MessageRecord record) =>
        (
            await this._env.Run(
                Db<DatabaseRuntime>.WriteReturning<int>(MessageLogSql.Save(record)),
                Token
            )
        ).ShouldSucceed();

    private async Task<int> Execute(Sql sql) =>
        (await this._env.Run(Db<DatabaseRuntime>.Execute(sql), Token)).ShouldSucceed();

    private async Task<Option<StoredMessage>> Find(ulong id, GuildId? guild = null) =>
        (
            await this._env.Run(
                Db<DatabaseRuntime>.QueryOptional<MessageLogSql.StoredRow>(
                    MessageLogSql.ForDelete(guild ?? _guild, new MessageId(id))
                ),
                Token
            )
        )
            .ShouldSucceed()
            .Map(row => row.ToStored());

    private async Task<StoredMessage> Stored(ulong id) => (await Find(id)).ShouldBeSome();

    private Task<int> Raw(string sql, object parameters) =>
        this
            ._env.Run(Db<DatabaseRuntime>.Execute(Sql.Write("Test.Raw", sql, parameters)), Token)
            .ShouldSucceed();

    [Fact]
    public async Task Save_WritesTheMessageItsTextAndItsAttachments_InOneStatement()
    {
        (
            await Save(
                Record(
                    1,
                    "hello",
                    replyTo: new MessageId(9),
                    attachments: [(11, "https://cdn.test/a.png"), (12, "https://cdn.test/b.txt")]
                )
            )
        ).ShouldBe(1);

        var stored = await Stored(1);
        stored.Author.ShouldBe(_author);
        stored.Channel.ShouldBe(_channel);
        stored.CreatedAt.ShouldBe(_at);
        stored.ReplyTo.ShouldBe(Some(new MessageId(9)));
        stored.Attachments.ShouldBe(["https://cdn.test/a.png", "https://cdn.test/b.txt"]);
        stored.History.ShouldBe([new MessageHistoryRow.Created(_at, Text("hello"))]);
        stored.State.ShouldBe(new MessageState.Live(Text("hello")));
    }

    [Fact]
    public async Task Save_AReplay_WritesNothing()
    {
        await Save(Record(1, "first"));

        (await Save(Record(1, "second"))).ShouldBe(0);

        (await Stored(1))
            .History.ShouldHaveSingleItem()
            .ShouldBeOfType<MessageHistoryRow.Created>()
            .Content.ShouldBe(Text("first"));
    }

    [Fact]
    public async Task Find_AnotherGuildsMessage_IsNotFound()
    {
        await Save(Record(1));

        (await Find(1, new GuildId(2))).IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task Find_AProxy_NamesTheOriginalAuthor_WithTheirNewestAvatarAndUsername()
    {
        await Save(Record(1, "original", _original));
        await Save(Record(2, "proxy", new UserId(77)));
        await Execute(MessageLogSql.LinkProxy(Link(2, 1)));
        await Raw(
            """
            INSERT INTO "Avatars" ("UserId", "GuildId", "Timestamp", "FileName") VALUES
                (41, 1, @Old, 'old.png'), (41, 1, @New, 'new.png'), (41, 2, @Newest, 'other-guild.png');
            INSERT INTO "UsernameHistory" ("UserId", "Timestamp", "Username") VALUES (41, @Old, 'old'), (41, @New, 'Ann');
            """,
            new
            {
                Old = _at.AddDays(-2),
                New = _at.AddDays(-1),
                Newest = _at,
            }
        );

        var stored = await Stored(2);

        stored.Proxy.ShouldBe(
            Some(
                new ProxyAuthor(
                    _original,
                    PluralKitSystemId.Create("abcde").ShouldSucceed(),
                    PluralKitMemberId.Create("fghij").ShouldSucceed()
                )
            )
        );
        stored.ShownAuthor.ShouldBe(_original);
        stored.Avatar.ShouldBe(Some("new.png"));
        stored.Username.ShouldBe(Some(Username.FromDiscord("Ann")));
    }

    [Fact]
    public async Task Find_WithoutAnAvatarOrUsername_HasNone()
    {
        await Save(Record(1));

        var stored = await Stored(1);

        stored.Avatar.IsNone.ShouldBeTrue();
        stored.Username.IsNone.ShouldBeTrue();
        stored.Proxy.IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task RecordEdit_AddsARow_AndAReplayAddsNone()
    {
        await Save(Record(1, "before"));

        (
            await Execute(
                MessageLogSql.RecordEdit(new MessageId(1), Text("after"), _at.AddMinutes(1))
            )
        ).ShouldBe(1);
        (
            await Execute(
                MessageLogSql.RecordEdit(
                    new MessageId(1),
                    Text("after"),
                    _at.AddMinutes(1).AddTicks(3)
                )
            )
        ).ShouldBe(0);

        (await Stored(1)).State.ShouldBe(new MessageState.Live(Text("after")));
    }

    [Fact]
    public async Task RecordEdit_OfAPurgedMessage_WritesNothing() =>
        (await Execute(MessageLogSql.RecordEdit(new MessageId(1), Text("after"), _at))).ShouldBe(0);

    [Fact]
    public async Task RecordDelete_KeepsTheModerator_OrNone()
    {
        await Save(Record(1));
        await Save(Record(2));

        (
            await Execute(
                MessageLogSql.RecordDelete(new MessageId(1), new ModeratorId(30), _at.AddMinutes(1))
            )
        ).ShouldBe(1);
        (
            await Execute(MessageLogSql.RecordDelete(new MessageId(2), None, _at.AddMinutes(1)))
        ).ShouldBe(1);

        (await Stored(1)).State.ShouldBe(
            new MessageState.Deleted(_at.AddMinutes(1), new ModeratorId(30))
        );
        (await Stored(2)).State.ShouldBe(new MessageState.Deleted(_at.AddMinutes(1), None));
    }

    [Fact]
    public async Task RecordDelete_OfAPurgedMessage_WritesNothing() =>
        (await Execute(MessageLogSql.RecordDelete(new MessageId(1), None, _at))).ShouldBe(0);

    [Fact]
    public async Task RecordDeletes_SkipsWhatIsntSaved()
    {
        await Save(Record(1));
        await Save(Record(2));

        (
            await Execute(
                MessageLogSql.RecordDeletes(
                    [new MessageId(1), new MessageId(2), new MessageId(3)],
                    _at.AddMinutes(1)
                )
            )
        ).ShouldBe(2);
    }

    [Fact]
    public async Task ForBulk_ReadsTheSavedOnes_InMessageOrder_WithTheirHistory()
    {
        await Save(Record(2, "two"));
        await Save(Record(1, "one"));
        await Execute(
            MessageLogSql.RecordEdit(new MessageId(2), Text("two, edited"), _at.AddMinutes(1))
        );

        var stored = (
            await this._env.Run(
                Db<DatabaseRuntime>.Query<MessageLogSql.StoredRow>(
                    MessageLogSql.ForBulk(
                        _guild,
                        [new MessageId(2), new MessageId(1), new MessageId(3)]
                    )
                ),
                Token
            )
        )
            .ShouldSucceed()
            .Map(row => row.ToStored());

        stored.Map(message => message.Id).ShouldBe([new MessageId(1), new MessageId(2)]);
        MessageState
            .Versions(stored[1].History)
            .Map(version => version.Content)
            .ShouldBe([Text("two"), Text("two, edited")]);
    }

    [Fact]
    public async Task LinkProxy_LinksOnce_AndNotWhenEitherIsMissing()
    {
        await Save(Record(1));
        await Save(Record(2));

        (await Execute(MessageLogSql.LinkProxy(Link(2, 1)))).ShouldBe(1);
        (await Execute(MessageLogSql.LinkProxy(Link(2, 1)))).ShouldBe(0);
        (await Execute(MessageLogSql.LinkProxy(Link(3, 1)))).ShouldBe(0);
    }

    private static ProxiedMessageLink Link(ulong proxy, ulong original) =>
        new()
        {
            ProxyMessageId = new MessageId(proxy),
            OriginalMessageId = new MessageId(original),
            SystemId = PluralKitSystemId.Create("abcde").ShouldSucceed(),
            MemberId = PluralKitMemberId.Create("fghij").ShouldSucceed(),
        };

    private static ReactionKey Reaction(
        ulong message,
        ulong user = 50,
        ReactionEmoji? emoji = null,
        GuildId? guild = null
    ) =>
        new(
            guild ?? _guild,
            _channel,
            new MessageId(message),
            new UserId(user),
            emoji ?? _thumbsUp
        );

    private async Task<Option<DateTimeOffset>> Remove(ReactionKey key, DateTimeOffset at) =>
        (
            await this._env.Run(
                Db<DatabaseRuntime>.WriteReturning<Option<DateTimeOffset>>(
                    MessageLogSql.RemoveReaction(key, at)
                ),
                Token
            )
        ).ShouldSucceed();

    private async Task<Seq<StoredReaction>> Reactions(params ulong[] messages) =>
        (
            await this._env.Run(
                Db<DatabaseRuntime>.Query<MessageLogSql.StoredReactionRow>(
                    MessageLogSql.ReactionsOf(toSeq(messages.Select(id => new MessageId(id))))
                ),
                Token
            )
        )
            .ShouldSucceed()
            .Map(row => row.ToStored());

    [Fact]
    public async Task AddReaction_RecordsIt_OnASavedMessage()
    {
        await Save(Record(1));

        (await Execute(MessageLogSql.AddReaction(Reaction(1), _at))).ShouldBe(1);

        var reaction = (await Reactions(1)).ShouldHaveSingleItem();
        reaction.User.ShouldBe(new UserId(50));
        reaction.Emoji.ShouldBe(_thumbsUp);
        reaction.ReactedAt.ShouldBe(_at);
        reaction.State.ShouldBeOfType<ReactionState.Present>();
    }

    [Fact]
    public async Task AddReaction_OnAnUnsavedMessage_OrAnotherGuilds_WritesNothing()
    {
        await Save(Record(1));

        (await Execute(MessageLogSql.AddReaction(Reaction(2), _at))).ShouldBe(0);
        (
            await Execute(MessageLogSql.AddReaction(Reaction(1, guild: new GuildId(9)), _at))
        ).ShouldBe(0);

        (await Reactions(1, 2)).ShouldBeEmpty();
    }

    [Fact]
    public async Task AddReaction_Replayed_KeepsTheFirstTime()
    {
        await Save(Record(1));
        await Execute(MessageLogSql.AddReaction(Reaction(1), _at));

        (await Execute(MessageLogSql.AddReaction(Reaction(1), _at.AddMinutes(5)))).ShouldBe(0);

        (await Reactions(1)).ShouldHaveSingleItem().ReactedAt.ShouldBe(_at);
    }

    [Fact]
    public async Task AddReaction_AfterItsRemoval_RevivesItWithTheNewTime()
    {
        await Save(Record(1));
        await Execute(MessageLogSql.AddReaction(Reaction(1), _at));
        await Remove(Reaction(1), _at.AddSeconds(2));

        (await Execute(MessageLogSql.AddReaction(Reaction(1), _at.AddMinutes(1)))).ShouldBe(1);

        var reaction = (await Reactions(1)).ShouldHaveSingleItem();
        reaction.ReactedAt.ShouldBe(_at.AddMinutes(1));
        reaction.State.ShouldBeOfType<ReactionState.Present>();
    }

    [Fact]
    public async Task AddReaction_ACustomAndAStandardEmoji_AreTwoRows()
    {
        await Save(Record(1));

        await Execute(MessageLogSql.AddReaction(Reaction(1, emoji: _party), _at));
        await Execute(MessageLogSql.AddReaction(Reaction(1), _at.AddSeconds(1)));

        (await Reactions(1)).Map(reaction => reaction.Emoji).ShouldBe([_party, _thumbsUp]);
    }

    [Fact]
    public async Task RemoveReaction_ReturnsWhenItWasAdded_Once()
    {
        await Save(Record(1));
        await Execute(MessageLogSql.AddReaction(Reaction(1), _at));
        await Execute(MessageLogSql.AddReaction(Reaction(1, 51), _at));

        (await Remove(Reaction(1), _at.AddSeconds(2))).ShouldBe(Some(_at));
        (await Remove(Reaction(1), _at.AddSeconds(3))).ShouldBe(None);
        (await Remove(Reaction(1, 99), _at.AddSeconds(3))).ShouldBe(None);

        var reactions = await Reactions(1);
        reactions
            .Single(reaction => reaction.User == new UserId(50))
            .State.ShouldBe(new ReactionState.Removed(_at.AddSeconds(2)));
        reactions
            .Single(reaction => reaction.User == new UserId(51))
            .State.ShouldBeOfType<ReactionState.Present>();
    }

    [Fact]
    public async Task ClearReactions_OneEmoji_OrAll_KeepingEarlierRemovals()
    {
        await Save(Record(1));
        await Execute(MessageLogSql.AddReaction(Reaction(1), _at));
        await Execute(MessageLogSql.AddReaction(Reaction(1, emoji: _party), _at));
        await Execute(MessageLogSql.AddReaction(Reaction(1, 51, _party), _at));
        await Remove(Reaction(1, 51, _party), _at.AddSeconds(1));

        (
            await Execute(
                MessageLogSql.ClearReactions(new MessageId(1), Some(_party), _at.AddSeconds(5))
            )
        ).ShouldBe(1);
        (await Reactions(1))
            .Single(reaction => reaction.Emoji == _thumbsUp)
            .State.ShouldBeOfType<ReactionState.Present>();

        (
            await Execute(MessageLogSql.ClearReactions(new MessageId(1), None, _at.AddSeconds(9)))
        ).ShouldBe(1);
        (await Reactions(1))
            .Map(reaction => (reaction.User.Value, reaction.Emoji, reaction.State))
            .ShouldBe(
                [
                    (50UL, _party, new ReactionState.Removed(_at.AddSeconds(5))),
                    (51UL, _party, new ReactionState.Removed(_at.AddSeconds(1))),
                    (50UL, _thumbsUp, new ReactionState.Removed(_at.AddSeconds(9))),
                ],
                true
            );
    }

    [Fact]
    public async Task ReactionsOf_AreByMessageThenTime_WithTheNewestUsername()
    {
        await Save(Record(1));
        await Save(Record(2));
        await Execute(MessageLogSql.AddReaction(Reaction(2), _at));
        await Execute(MessageLogSql.AddReaction(Reaction(1, 51), _at.AddSeconds(2)));
        await Execute(MessageLogSql.AddReaction(Reaction(1), _at.AddSeconds(1)));
        await Raw(
            """
            INSERT INTO "UsernameHistory" ("UserId", "Timestamp", "Username") VALUES (50, @Old, 'old'), (50, @New, 'ana');
            """,
            new { Old = _at.AddDays(-2), New = _at.AddDays(-1) }
        );

        var reactions = await Reactions(1, 2);

        reactions
            .Map(reaction => (reaction.Message.Value, reaction.User.Value))
            .ShouldBe([(1UL, 50UL), (1UL, 51UL), (2UL, 50UL)]);
        reactions[0].Username.ShouldBe(Some(Username.FromDiscord("ana")));
        reactions[1].Username.ShouldBe(None);
    }

    [Fact]
    public async Task Reactor_IsTheNewestUsernameAndTheNewestAvatarInTheGuild()
    {
        await Raw(
            """
            INSERT INTO "Avatars" ("UserId", "GuildId", "Timestamp", "FileName") VALUES
                (50, 1, @Old, 'old.png'), (50, 1, @New, 'new.png'), (50, 2, @Newest, 'other-guild.png');
            INSERT INTO "UsernameHistory" ("UserId", "Timestamp", "Username") VALUES (50, @New, 'eve');
            """,
            new
            {
                Old = _at.AddDays(-2),
                New = _at.AddDays(-1),
                Newest = _at,
            }
        );

        var reactor = (
            await this._env.Run(
                Db<DatabaseRuntime>.QuerySingle<StoredReactor>(
                    MessageLogSql.Reactor(_guild, new UserId(50))
                ),
                Token
            )
        ).ShouldSucceed();
        var nobody = (
            await this._env.Run(
                Db<DatabaseRuntime>.QuerySingle<StoredReactor>(
                    MessageLogSql.Reactor(_guild, new UserId(99))
                ),
                Token
            )
        ).ShouldSucceed();

        reactor.Username.ShouldBe(Some(Username.FromDiscord("eve")));
        reactor.Avatar.ShouldBe(Some(AvatarUrl.FromDiscord("new.png")));
        nobody.ShouldBe(new StoredReactor(None, None));
    }

    [Fact]
    public async Task PurgingAMessage_DeletesItsReactions()
    {
        await Save(Record(1));
        await Execute(MessageLogSql.AddReaction(Reaction(1), _at));

        await Raw("""DELETE FROM "Messages" WHERE "Id" = 1""", new { });

        (await Reactions(1)).ShouldBeEmpty();
    }
}
