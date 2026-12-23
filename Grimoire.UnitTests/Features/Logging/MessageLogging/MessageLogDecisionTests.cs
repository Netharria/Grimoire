// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Messages;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using LanguageExt;
using static Grimoire.UnitTests.Features.Logging.MessageLogging.MessageLogFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Logging.MessageLogging;

public sealed class MessageRecordTests
{
    private static MessageContext Context(string content, Option<MessageId> replyTo = default) =>
        new(
            Guild,
            GuildName,
            Channel,
            false,
            new Dictionary<ChannelId, ChannelId?>(),
            TheMessage,
            MessageKind.Regular,
            new Poster.Webhook(),
            new MessageFacts(TheMessage, Created, content.Length, 0, 0, false, 0, 0),
            new MessageCopy(
                Author,
                Created,
                content,
                replyTo,
                [(new AttachmentId(7), AttachmentUrl.FromDiscord("https://cdn.test/a.png"))]
            )
        );

    [Fact]
    public void AMessage_IsCopiedWhole()
    {
        var record = MessageRecord.Of(Context("hi", new MessageId(5))).ShouldSucceed();

        record.ShouldBe(
            new MessageRecord(
                TheMessage,
                Guild,
                Channel,
                Author,
                Created,
                Text("hi"),
                new MessageId(5),
                [(new AttachmentId(7), AttachmentUrl.FromDiscord("https://cdn.test/a.png"))]
            )
        );
    }

    [Fact]
    public void TextOver4000Characters_IsInvalid() =>
        MessageRecord.Of(Context(new string('a', 4001))).ShouldFail().ShouldBeOfType<Invalid>();
}

public sealed class EditDecisionTests
{
    [Fact]
    public void TheSameText_IsIgnored() =>
        EditDecision
            .Of(Stored("hi"), Text("hi"))
            .ShouldBe(new EditDecision.Ignore(MessageLogged.Unchanged));

    [Fact]
    public void ACaseOnlyChange_IsRecorded() =>
        EditDecision
            .Of(Stored("Hi"), Text("hi"))
            .ShouldBe(new EditDecision.Record(Text("Hi"), Text("hi")));

    [Fact]
    public void AnEditToNoText_IsRecorded() =>
        EditDecision
            .Of(Stored("caption"), Text(""))
            .ShouldBe(new EditDecision.Record(Text("caption"), Text("")));

    [Fact]
    public void ALaterEdit_ComparesWithTheLastText() =>
        EditDecision
            .Of(Stored("one", [Edited(1, "two")]), Text("two"))
            .ShouldBe(new EditDecision.Ignore(MessageLogged.Unchanged));

    [Fact]
    public void ADeletedMessage_IsIgnored() =>
        EditDecision
            .Of(Stored("hi", [Deleted(1)]), Text("late"))
            .ShouldBe(new EditDecision.Ignore(MessageLogged.AlreadyDeleted));
}

public sealed class DeleteDecisionTests
{
    [Fact]
    public void ALiveMessage_IsLogged() => DeleteDecision.ShouldLog(Stored(), BotId).ShouldBeTrue();

    [Fact]
    public void AReplay_IsNot() =>
        DeleteDecision.ShouldLog(Stored(more: [Deleted(1)]), BotId).ShouldBeFalse();

    [Fact]
    public void TheBotsOwnMessage_IsNot() =>
        DeleteDecision.ShouldLog(Stored(author: BotId), BotId).ShouldBeFalse();
}

public sealed class ProxyCheckTests
{
    public static TheoryData<string, bool, bool> Cases =>
        new()
        {
            { "uncached", false, true },
            { "person", false, true },
            { "bot", false, false },
            { "webhook", false, false },
            { "uncached", true, false },
            { "person", true, false },
        };

    private static DeletedMessage Deleted(Option<CachedAuthor> cached) =>
        new(Guild, Channel, "general", TheMessage, Created, cached, BotId);

    [Theory]
    [MemberData(nameof(Cases))]
    public void PluralKit_IsAskedOnlyAboutAPossibleOriginal(
        string cached,
        bool storedAsProxy,
        bool asked
    ) =>
        ProxyCheck
            .ShouldAsk(
                Stored(proxy: storedAsProxy ? Some(Proxy) : None),
                Deleted(
                    cached switch
                    {
                        "person" => Some<CachedAuthor>(new CachedAuthor.Person(Author)),
                        "bot" => Some<CachedAuthor>(new CachedAuthor.Bot(Author)),
                        "webhook" => Some<CachedAuthor>(new CachedAuthor.Webhook()),
                        _ => None,
                    }
                )
            )
            .ShouldBe(asked);
}

public sealed class DeleteClaimsTests
{
    private static (DeleteClaimState State, Option<DeleteAuditEntry> Claimed) Claim(
        DeleteClaimState state,
        ClaimRule rule,
        params DeleteAuditEntry[] candidates
    ) => DeleteClaims.Claim(state, toSeq(candidates), rule, At);

    [Fact]
    public void ACountOfTwo_GivesTwoClaims_ThenNone()
    {
        var entry = Entry(1, 2);

        var (first, one) = Claim(DeleteClaimState.Empty, ClaimRule.Newest, entry);
        var (second, two) = Claim(first, ClaimRule.Newest, entry);
        var (_, three) = Claim(second, ClaimRule.Newest, entry);

        one.ShouldBe(Some(entry));
        two.ShouldBe(Some(entry));
        three.IsNone.ShouldBeTrue();
    }

    [Fact]
    public void TheNewestEntryWithAUnitLeft_IsClaimedFirst()
    {
        var older = Entry(1, minutesAgo: 3);
        var newer = Entry(2, minutesAgo: 1);

        var (state, first) = Claim(DeleteClaimState.Empty, ClaimRule.Newest, older, newer);
        var (_, second) = Claim(state, ClaimRule.Newest, older, newer);

        first.ShouldBe(Some(newer));
        second.ShouldBe(Some(older));
    }

    [Fact]
    public void OnlyOneLeft_ClaimsTheOnlyCandidate() =>
        Claim(DeleteClaimState.Empty, ClaimRule.OnlyOneLeft, Entry(1))
            .Claimed.ShouldBe(Some(Entry(1)));

    [Fact]
    public void OnlyOneLeft_ClaimsNothingFromTwo() =>
        Claim(DeleteClaimState.Empty, ClaimRule.OnlyOneLeft, Entry(1), Entry(2))
            .Claimed.IsNone.ShouldBeTrue();

    [Fact]
    public void Whole_TakesEveryUnit_AndNeverTheSameEntryTwice()
    {
        var bulk = Entry(1, 5, kind: DeleteAuditKind.Bulk);

        var (state, first) = Claim(DeleteClaimState.Empty, ClaimRule.Whole, bulk);
        var (_, second) = Claim(state, ClaimRule.Whole, bulk);

        first.ShouldBe(Some(bulk));
        state.ClaimedFrom(bulk.Id).ShouldBe(5);
        second.IsNone.ShouldBeTrue();
    }

    [Fact]
    public void ClaimsOlderThanTheWindow_AreDropped()
    {
        var state = new DeleteClaimState(HashMap((new AuditEntryId(1), (1, At.AddMinutes(-11)))));

        Claim(state, ClaimRule.Newest).State.Entries.IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void TheCandidates_AreThisAuthorsInThisChannelWithinTenMinutes()
    {
        var mine = Entry(1);
        Seq<DeleteAuditEntry> entries =
        [
            mine,
            Entry(2, author: Original),
            Entry(3, channel: new ChannelId(9)),
            Entry(4, minutesAgo: 11),
            Entry(5, kind: DeleteAuditKind.Bulk),
        ];

        DeleteClaims.ForAuthor(entries, Channel, Author, At).ShouldBe([mine]);
    }

    [Fact]
    public void AnEntryExactlyTenMinutesOld_IsACandidate_AndItsClaimIsKept()
    {
        var edge = Entry(1, minutesAgo: 10);

        DeleteClaims.ForAuthor([edge], Channel, Author, At).ShouldBe([edge]);
        var state = new DeleteClaimState(HashMap((edge.Id, (1, At.AddMinutes(-10)))));
        Claim(state, ClaimRule.Newest).State.ClaimedFrom(edge.Id).ShouldBe(1);
    }

    [Fact]
    public void ABulkEntryExactlyAMinuteOld_IsACandidate()
    {
        var edge = Entry(1, 2, 1, kind: DeleteAuditKind.Bulk);

        DeleteClaims.ForBulk([edge], Channel, 2, At).ShouldBe([edge]);
    }

    [Fact]
    public void EntriesAtTheSameTime_AreTakenNewestIdFirst() =>
        Claim(DeleteClaimState.Empty, ClaimRule.Newest, Entry(1), Entry(2))
            .Claimed.ShouldBe(Some(Entry(2)));

    [Fact]
    public void TheBulkCandidates_MatchTheChannelAndCount_WithinAMinute()
    {
        var match = Entry(1, 3, kind: DeleteAuditKind.Bulk);
        Seq<DeleteAuditEntry> entries =
        [
            match,
            Entry(2, 4, kind: DeleteAuditKind.Bulk),
            Entry(3, 3, 2, kind: DeleteAuditKind.Bulk),
            Entry(4, 3),
        ];

        DeleteClaims.ForBulk(entries, Channel, 3, At).ShouldBe([match]);
    }
}

public sealed class MessageLogTagTests
{
    [Theory]
    [InlineData(MessageLogged.NotLogged, "not_logged")]
    [InlineData(MessageLogged.Saved, "saved")]
    [InlineData(MessageLogged.Replayed, "replayed")]
    [InlineData(MessageLogged.Recorded, "recorded")]
    [InlineData(MessageLogged.Unchanged, "unchanged")]
    [InlineData(MessageLogged.Unsaved, "unsaved")]
    [InlineData(MessageLogged.AlreadyDeleted, "already_deleted")]
    [InlineData(MessageLogged.LinkedProxy, "linked_proxy")]
    public void EachOutcome_HasTheTagTheSamplerMatches(MessageLogged logged, string tag) =>
        MessageLogTelemetry<GrimoireRuntime>.TagOf(logged).ShouldBe(tag);

    [Fact]
    public void EachDeleter_HasItsTag()
    {
        new Deleter.Bot(new BotDeletion.Spam()).Tag.ShouldBe("bot");
        new Deleter.Moderator(Moderator, None).Tag.ShouldBe("moderator");
        new Deleter.Unknown().Tag.ShouldBe("unknown");
    }
}
