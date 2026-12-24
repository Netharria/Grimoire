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
    private static readonly RemovedReaction _theRemoval = new(Key(), "general");

    private bool Ran(string statement) => this.Entries.Exists(entry => entry == "db " + statement);

    private void ReactedSecondsAgo(int seconds) =>
        this
            .Env.Database.Returns(MessageLogSql.RemoveReactionName, Some(At.AddSeconds(-seconds)))
            .Returns(MessageLogSql.ForEditName, Row(Stored("honestly fine")))
            .Returns(MessageLogSql.ReactorName, new StoredReactor(None, None));

    [Fact]
    public async Task AnAdd_IsOneStatement_AndTaggedRecorded()
    {
        this.Env.Database.Affects(MessageLogSql.AddReactionName, 1);

        await this.Traced(RecordReaction<GrimoireRuntime>.Run(new AddedReaction(Key())));

        this.Env.Database.Calls.ShouldHaveSingleItem().Name.ShouldBe(MessageLogSql.AddReactionName);
        this.Tag(MessageLogTelemetry.ReactionOutcomeTag).ShouldBe(Some((object)"recorded"));
    }

    [Fact]
    public async Task AnAddThatWritesNothing_IsTaggedSkipped()
    {
        this.Env.Database.Affects(MessageLogSql.AddReactionName, 0);

        await this.Traced(RecordReaction<GrimoireRuntime>.Run(new AddedReaction(Key())));

        this.Tag(MessageLogTelemetry.ReactionOutcomeTag).ShouldBe(Some((object)"skipped"));
    }

    [Fact]
    public async Task WithTheMessageLogOff_NothingIsWritten()
    {
        this.MessageLogOff();

        await this.Run(RecordReaction<GrimoireRuntime>.Run(new AddedReaction(Key())));
        await this.Run(RemoveReaction<GrimoireRuntime>.Run(_theRemoval));
        await this.Run(
            ClearReactions<GrimoireRuntime>.Run(new ClearedReactions(Guild, TheMessage, None))
        );

        this.Env.Database.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task AQuickRemoval_IsRecordedThenPostedOnce()
    {
        this.ReactedSecondsAgo(2);

        await this.Traced(RemoveReaction<GrimoireRuntime>.Run(_theRemoval));

        var post = this.Env.GuildLog.Sent.ShouldHaveSingleItem();
        post.Type.ShouldBe(GuildLogType.ReactionRemoved);
        post.Message.Embeds[0].Description!.ShouldContain("removed 2 s after it was added");
        var entries = this.Entries.ToList();
        entries
            .IndexOf("db " + MessageLogSql.RemoveReactionName)
            .ShouldBeLessThan(entries.IndexOf("guild log"));
        this.Tag(MessageLogTelemetry.ReactionOutcomeTag).ShouldBe(Some((object)"quick"));
        this.Env.Telemetry.Counts.ShouldContain(counter =>
            counter.Counter == Counter.QuickRemovals
        );
    }

    [Fact]
    public async Task ASlowRemoval_IsRecorded_ButNotPosted()
    {
        this.ReactedSecondsAgo(31);

        await this.Traced(RemoveReaction<GrimoireRuntime>.Run(_theRemoval));

        this.Env.GuildLog.Sent.ShouldBeEmpty();
        this.Ran(MessageLogSql.RemoveReactionName).ShouldBeTrue();
        this.Tag(MessageLogTelemetry.ReactionOutcomeTag).ShouldBe(Some((object)"kept"));
    }

    [Fact]
    public async Task TheGuildsWindow_DecidesWhatIsQuick()
    {
        this.Env.Settings.Has(
            Guild,
            new MessageLogConfig { QuickRemoval = QuickRemovalWindow.Create(60).ShouldSucceed() }
        );
        this.ReactedSecondsAgo(45);

        await this.Run(RemoveReaction<GrimoireRuntime>.Run(_theRemoval));

        this.Env.GuildLog.Sent.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task WithTheReactionLogOff_TheRemovalIsRecorded_AndNothingIsRead()
    {
        this.ReactedSecondsAgo(2);
        this.Env.GuildLog.Logged = false;

        await this.Run(RemoveReaction<GrimoireRuntime>.Run(_theRemoval));

        this.Ran(MessageLogSql.RemoveReactionName).ShouldBeTrue();
        this.Ran(MessageLogSql.ForEditName).ShouldBeFalse();
        this.Ran(MessageLogSql.ReactorName).ShouldBeFalse();
    }

    [Fact]
    public async Task ARemovalTheBotAnnounced_IsRecorded_ButNotPosted()
    {
        this.ReactedSecondsAgo(1);
        await this.Run(BotDeletions<GrimoireRuntime>.ExpectReaction(_theRemoval.Key));

        await this.Traced(RemoveReaction<GrimoireRuntime>.Run(_theRemoval));

        this.Ran(MessageLogSql.RemoveReactionName).ShouldBeTrue();
        this.Env.GuildLog.Sent.ShouldBeEmpty();
        this.Tag(MessageLogTelemetry.ReactionOutcomeTag).ShouldBe(Some((object)"bot_removed"));
    }

    [Fact]
    public async Task ARemovalWithNoPresentReaction_PostsNothing()
    {
        this.Env.Database.Returns(MessageLogSql.RemoveReactionName, Option<DateTimeOffset>.None);

        await this.Traced(RemoveReaction<GrimoireRuntime>.Run(_theRemoval));

        this.Env.GuildLog.Sent.ShouldBeEmpty();
        this.Tag(MessageLogTelemetry.ReactionOutcomeTag).ShouldBe(Some((object)"not_found"));
    }

    [Fact]
    public async Task AClear_MarksTheReactionsRemoved_AndNeverPosts()
    {
        this.Env.Database.Affects(MessageLogSql.ClearReactionsName, 3);

        await this.Traced(
            ClearReactions<GrimoireRuntime>.Run(
                new ClearedReactions(Guild, TheMessage, Some(Skull))
            )
        );

        this.Ran(MessageLogSql.ClearReactionsName).ShouldBeTrue();
        this.Env.GuildLog.Sent.ShouldBeEmpty();
        this.Tag(MessageLogTelemetry.ReactionsCleared).ShouldBe(Some((object)3));
    }

    [Fact]
    public async Task TheDeleteLog_ListsTheMessagesReactions()
    {
        this.Env.Database.Returns(MessageLogSql.ForDeleteName, Row(Stored()))
            .Affects(MessageLogSql.RecordDeleteName, 1)
            .Returns(MessageLogSql.ReactionsOfName, Row(Reacted(5, Skull, 1)));

        await this.Traced(
            LogDelete<GrimoireRuntime>.Run(
                new DeletedMessage(Guild, Channel, "general", TheMessage, Created, None, BotId)
            )
        );

        this.Env.GuildLog.Sent.ShouldHaveSingleItem()
            .Message.Embeds[0]
            .Fields!.ShouldContain(field =>
                field.Name == "Reactions" && field.Value == "💀 1: <@5>"
            );
        this.Tag(MessageLogTelemetry.MessageReactions).ShouldBe(Some((object)1));
    }

    [Fact]
    public async Task WithTheDeleteLogOff_NoReactionsAreRead()
    {
        this.Env.Database.Returns(MessageLogSql.ForDeleteName, Row(Stored()))
            .Affects(MessageLogSql.RecordDeleteName, 1);
        this.Env.GuildLog.Logged = false;

        await this.Run(
            LogDelete<GrimoireRuntime>.Run(
                new DeletedMessage(Guild, Channel, "general", TheMessage, Created, None, BotId)
            )
        );

        this.Ran(MessageLogSql.ReactionsOfName).ShouldBeFalse();
    }

    [Fact]
    public async Task TheBulkDump_ListsTheReactions()
    {
        this.Env.Database.Returns(MessageLogSql.ForBulkName, Row(Stored("a")))
            .Affects(MessageLogSql.RecordDeletesName, 1)
            .Returns(MessageLogSql.ReactionsOfName, Row(Reacted(5, Skull, 1, username: "ana")));

        await this.Run(
            LogBulkDelete<GrimoireRuntime>.Run(
                new BulkDeletedMessages(Guild, Channel, [TheMessage], BotId)
            )
        );

        var file = this
            .Env.GuildLog.Sent.ShouldHaveSingleItem()
            .Message.Files.ShouldHaveSingleItem();
        file.Stream.Position = 0;
        new StreamReader(file.Stream).ReadToEnd().ShouldContain("Reactions: 💀 1 (ana)");
    }
}
