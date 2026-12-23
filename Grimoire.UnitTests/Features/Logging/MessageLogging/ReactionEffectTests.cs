// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Features.Shared;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using LanguageExt;
using static Grimoire.UnitTests.Features.Logging.MessageLogging.MessageLogFixture;
using static Grimoire.UnitTests.Features.Logging.MessageLogging.ReactionFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Logging.MessageLogging;

public sealed class ReactionEffectTests : MessageLogEffectTestBase
{
    private static readonly RemovedReaction TheRemoval = new(Key(), "general");

    private bool Ran(string statement) => Entries.Exists(entry => entry == "db " + statement);

    private void ReactedSecondsAgo(int seconds) =>
        Env
            .Database.Returns(MessageLogSql.RemoveReactionName, Some(At.AddSeconds(-seconds)))
            .Returns(MessageLogSql.ForEditName, Row(Stored("honestly fine")))
            .Returns(MessageLogSql.ReactorName, new StoredReactor(None, None));

    [Fact]
    public async Task AnAdd_IsOneStatement_AndTaggedRecorded()
    {
        Env.Database.Affects(MessageLogSql.AddReactionName, 1);

        await Traced(RecordReaction<GrimoireRuntime>.Run(new AddedReaction(Key())));

        Env.Database.Calls.ShouldHaveSingleItem().Name.ShouldBe(MessageLogSql.AddReactionName);
        Tag(MessageLogTelemetry.ReactionOutcomeTag).ShouldBe(Some((object)"recorded"));
    }

    [Fact]
    public async Task AnAddThatWritesNothing_IsTaggedSkipped()
    {
        Env.Database.Affects(MessageLogSql.AddReactionName, 0);

        await Traced(RecordReaction<GrimoireRuntime>.Run(new AddedReaction(Key())));

        Tag(MessageLogTelemetry.ReactionOutcomeTag).ShouldBe(Some((object)"skipped"));
    }

    [Fact]
    public async Task WithTheMessageLogOff_NothingIsWritten()
    {
        MessageLogOff();

        await Run(RecordReaction<GrimoireRuntime>.Run(new AddedReaction(Key())));
        await Run(RemoveReaction<GrimoireRuntime>.Run(TheRemoval));
        await Run(
            ClearReactions<GrimoireRuntime>.Run(new ClearedReactions(Guild, TheMessage, None))
        );

        Env.Database.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task AQuickRemoval_IsRecordedThenPostedOnce()
    {
        ReactedSecondsAgo(2);

        await Traced(RemoveReaction<GrimoireRuntime>.Run(TheRemoval));

        var post = Env.GuildLog.Sent.ShouldHaveSingleItem();
        post.Type.ShouldBe(GuildLogType.ReactionRemoved);
        post.Message.Embeds[0].Description!.ShouldContain("removed 2 s after it was added");
        var entries = Entries.ToList();
        entries
            .IndexOf("db " + MessageLogSql.RemoveReactionName)
            .ShouldBeLessThan(entries.IndexOf("guild log"));
        Tag(MessageLogTelemetry.ReactionOutcomeTag).ShouldBe(Some((object)"quick"));
        Env.Telemetry.Counts.ShouldContain(counter => counter.Counter == Counter.QuickRemovals);
    }

    [Fact]
    public async Task ASlowRemoval_IsRecorded_ButNotPosted()
    {
        ReactedSecondsAgo(31);

        await Traced(RemoveReaction<GrimoireRuntime>.Run(TheRemoval));

        Env.GuildLog.Sent.ShouldBeEmpty();
        Ran(MessageLogSql.RemoveReactionName).ShouldBeTrue();
        Tag(MessageLogTelemetry.ReactionOutcomeTag).ShouldBe(Some((object)"kept"));
    }

    [Fact]
    public async Task TheGuildsWindow_DecidesWhatIsQuick()
    {
        Env.Settings.Has(
            Guild,
            new MessageLogConfig { QuickRemoval = QuickRemovalWindow.Create(60).ShouldSucceed() }
        );
        ReactedSecondsAgo(45);

        await Run(RemoveReaction<GrimoireRuntime>.Run(TheRemoval));

        Env.GuildLog.Sent.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task WithTheReactionLogOff_TheRemovalIsRecorded_AndNothingIsRead()
    {
        ReactedSecondsAgo(2);
        Env.GuildLog.Logged = false;

        await Run(RemoveReaction<GrimoireRuntime>.Run(TheRemoval));

        Ran(MessageLogSql.RemoveReactionName).ShouldBeTrue();
        Ran(MessageLogSql.ForEditName).ShouldBeFalse();
        Ran(MessageLogSql.ReactorName).ShouldBeFalse();
    }

    [Fact]
    public async Task ARemovalTheBotAnnounced_IsRecorded_ButNotPosted()
    {
        ReactedSecondsAgo(1);
        await Run(BotDeletions<GrimoireRuntime>.ExpectReaction(TheRemoval.Key));

        await Traced(RemoveReaction<GrimoireRuntime>.Run(TheRemoval));

        Ran(MessageLogSql.RemoveReactionName).ShouldBeTrue();
        Env.GuildLog.Sent.ShouldBeEmpty();
        Tag(MessageLogTelemetry.ReactionOutcomeTag).ShouldBe(Some((object)"bot_removed"));
    }

    [Fact]
    public async Task ARemovalWithNoPresentReaction_PostsNothing()
    {
        Env.Database.Returns(MessageLogSql.RemoveReactionName, Option<DateTimeOffset>.None);

        await Traced(RemoveReaction<GrimoireRuntime>.Run(TheRemoval));

        Env.GuildLog.Sent.ShouldBeEmpty();
        Tag(MessageLogTelemetry.ReactionOutcomeTag).ShouldBe(Some((object)"not_found"));
    }

    [Fact]
    public async Task AClear_MarksTheReactionsRemoved_AndNeverPosts()
    {
        Env.Database.Affects(MessageLogSql.ClearReactionsName, 3);

        await Traced(
            ClearReactions<GrimoireRuntime>.Run(
                new ClearedReactions(Guild, TheMessage, Some(Skull))
            )
        );

        Ran(MessageLogSql.ClearReactionsName).ShouldBeTrue();
        Env.GuildLog.Sent.ShouldBeEmpty();
        Tag(MessageLogTelemetry.ReactionsCleared).ShouldBe(Some((object)3));
    }

    [Fact]
    public async Task TheDeleteLog_ListsTheMessagesReactions()
    {
        Env.Database.Returns(MessageLogSql.ForDeleteName, Row(Stored()))
            .Affects(MessageLogSql.RecordDeleteName, 1)
            .Returns(MessageLogSql.ReactionsOfName, Row(Reacted(5, Skull, 1)));

        await Traced(
            LogDelete<GrimoireRuntime>.Run(
                new DeletedMessage(Guild, Channel, "general", TheMessage, Created, None, BotId)
            )
        );

        Env.GuildLog.Sent.ShouldHaveSingleItem()
            .Message.Embeds[0]
            .Fields!.ShouldContain(field =>
                field.Name == "Reactions" && field.Value == "💀 1: <@5>"
            );
        Tag(MessageLogTelemetry.MessageReactions).ShouldBe(Some((object)1));
    }

    [Fact]
    public async Task WithTheDeleteLogOff_NoReactionsAreRead()
    {
        Env.Database.Returns(MessageLogSql.ForDeleteName, Row(Stored()))
            .Affects(MessageLogSql.RecordDeleteName, 1);
        Env.GuildLog.Logged = false;

        await Run(
            LogDelete<GrimoireRuntime>.Run(
                new DeletedMessage(Guild, Channel, "general", TheMessage, Created, None, BotId)
            )
        );

        Ran(MessageLogSql.ReactionsOfName).ShouldBeFalse();
    }

    [Fact]
    public async Task TheBulkDump_ListsTheReactions()
    {
        Env.Database.Returns(MessageLogSql.ForBulkName, Row(Stored("a")))
            .Affects(MessageLogSql.RecordDeletesName, 1)
            .Returns(MessageLogSql.ReactionsOfName, Row(Reacted(5, Skull, 1, username: "ana")));

        await Run(
            LogBulkDelete<GrimoireRuntime>.Run(
                new BulkDeletedMessages(Guild, Channel, [TheMessage], BotId)
            )
        );

        var file = Env.GuildLog.Sent.ShouldHaveSingleItem().Message.Files.ShouldHaveSingleItem();
        file.Stream.Position = 0;
        new StreamReader(file.Stream).ReadToEnd().ShouldContain("Reactions: 💀 1 (ana)");
    }
}
