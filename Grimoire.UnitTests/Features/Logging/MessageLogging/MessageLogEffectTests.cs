// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging;
using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.Messages;
using Grimoire.Functional.Data;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.PluralKit;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Logging.MessageLogging.MessageLogFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;
using Unit = LanguageExt.Unit;

namespace Grimoire.UnitTests.Features.Logging.MessageLogging;

/// <summary>A runtime with the message log on, its clock at <see cref="CallFixture.At" />.</summary>
public abstract class MessageLogEffectTestBase
{
    protected const string ReadAudit = "discord Discord.RecentDeletes";

    protected MessageLogEffectTestBase()
    {
        Env.Clock.Advance(At - TestEnv.Start);
        Env.Settings.Has(Guild, new ModuleStates { MessageLog = true });
        Env.Database.Returns<MessageLogSql.StoredReactionRow>(MessageLogSql.ReactionsOfName);
    }

    protected TestEnv Env { get; } = new();

    protected Seq<string> Entries => Env.Journal.Entries;

    protected Task Traced(Eff<GrimoireRuntime, Unit> effect) =>
        Run(Telemetry<GrimoireRuntime>.Span(Operation.Event("Probe", Guild), effect));

    protected async Task Run(Eff<GrimoireRuntime, Unit> effect)
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        (await effect.RunAsync(Env.Runtime, linked.Env)).ShouldSucceed();
    }

    protected void MessageLogOff() =>
        Env.Settings.Has(Guild, new ModuleStates { MessageLog = false });

    protected Option<object> Tag(string name) =>
        Env.Telemetry.Spans.Choose(span => span.Tagged.Find(name)).Head;
}

public sealed class SaveMessageTests : MessageLogEffectTestBase
{
    private static MessageContext Context(string content = "hi") =>
        new(
            Guild,
            GuildName,
            Channel,
            false,
            new Dictionary<ChannelId, ChannelId?> { [Channel] = null },
            TheMessage,
            MessageKind.Regular,
            new Poster.Webhook(),
            new MessageFacts(TheMessage, Created, content.Length, 0, 0, false, 0, 0),
            new MessageCopy(Author, Created, content, None, [])
        );

    [Fact]
    public async Task AMessage_IsSavedInOneStatement()
    {
        Env.Database.Returns(MessageLogSql.SaveName, 1);

        await Run(
            Telemetry<GrimoireRuntime>.Span(
                Operation.Event("Probe", Guild),
                SaveMessage<GrimoireRuntime>.Run(Context())
            )
        );

        Entries.Count(entry => entry.StartsWith("db ", StringComparison.Ordinal)).ShouldBe(1);
        Tag(MessageLogTelemetry.MessageLoggedTag).ShouldBe(Some((object)"saved"));
    }

    [Fact]
    public async Task AReplay_SavesNothing_AndSaysSo()
    {
        Env.Database.Returns(MessageLogSql.SaveName, 0);

        await Run(
            Telemetry<GrimoireRuntime>.Span(
                Operation.Event("Probe", Guild),
                SaveMessage<GrimoireRuntime>.Run(Context())
            )
        );

        Tag(MessageLogTelemetry.MessageLoggedTag).ShouldBe(Some((object)"replayed"));
    }

    [Fact]
    public async Task AChannelAnOverrideExcludes_IsNotSaved()
    {
        Env.Settings.Has(
            Guild,
            new MessageLogOverrides { Channels = Map((Channel, ChannelRule.Never)) }
        );

        await Run(SaveMessage<GrimoireRuntime>.Run(Context()));

        Entries.ShouldNotContain("db " + MessageLogSql.SaveName);
    }

    [Fact]
    public async Task TextTooLong_FailsTheStep_AsInvalid()
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);

        (
            await SaveMessage<GrimoireRuntime>
                .Run(Context(new string('a', 4001)))
                .RunAsync(Env.Runtime, linked.Env)
        )
            .ShouldFail()
            .ShouldBeOfType<Invalid>();
        Entries.ShouldNotContain("db " + MessageLogSql.SaveName);
    }
}

public sealed class LogEditTests : MessageLogEffectTestBase
{
    private static readonly EditedMessage _edit = new(
        Guild,
        Channel,
        "general",
        TheMessage,
        "after",
        At
    );

    private void Stores(StoredMessage stored) =>
        Env.Database.Returns(MessageLogSql.ForEditName, Row(stored));

    [Fact]
    public async Task AnEdit_IsRecorded_ThenPosted()
    {
        Stores(Stored("before"));
        Env.Database.Affects(MessageLogSql.RecordEditName, 1);

        await Run(LogEdit<GrimoireRuntime>.Run(_edit));

        Env.GuildLog.Sent.ShouldHaveSingleItem().Type.ShouldBe(GuildLogType.MessageEdited);
        Env.GuildLog.Sent[0].At.ShouldBe(At);
    }

    [Fact]
    public async Task AReplayedEdit_PostsNothing()
    {
        Stores(Stored("before"));
        Env.Database.Affects(MessageLogSql.RecordEditName, 0);

        await Traced(LogEdit<GrimoireRuntime>.Run(_edit));

        Env.GuildLog.Sent.ShouldBeEmpty();
        Tag(MessageLogTelemetry.MessageLoggedTag).ShouldBe(Some((object)"already_deleted"));
    }

    [Fact]
    public async Task ARecordedEdit_IsTagged()
    {
        Stores(Stored("before"));
        Env.Database.Affects(MessageLogSql.RecordEditName, 1);

        await Traced(LogEdit<GrimoireRuntime>.Run(_edit));

        Tag(MessageLogTelemetry.MessageLoggedTag).ShouldBe(Some((object)"recorded"));
    }

    [Fact]
    public async Task AnUnsavedMessage_RecordsNothing()
    {
        Env.Database.Returns<MessageLogSql.StoredRow>(MessageLogSql.ForEditName);

        await Run(LogEdit<GrimoireRuntime>.Run(_edit));

        Entries.ShouldNotContain("db " + MessageLogSql.RecordEditName);
    }

    [Fact]
    public async Task TheSameText_RecordsNothing()
    {
        Stores(Stored("after"));

        await Run(LogEdit<GrimoireRuntime>.Run(_edit));

        Entries.ShouldNotContain("db " + MessageLogSql.RecordEditName);
    }

    [Fact]
    public async Task WithTheModuleOff_NothingIsRead()
    {
        MessageLogOff();

        await Run(LogEdit<GrimoireRuntime>.Run(_edit));

        Entries.ShouldNotContain("db " + MessageLogSql.ForEditName);
    }

    [Fact]
    public async Task WithTheEditLogOff_TheEditIsStillRecorded()
    {
        Stores(Stored("before"));
        Env.Database.Affects(MessageLogSql.RecordEditName, 1);
        Env.GuildLog.Logged = false;

        await Run(LogEdit<GrimoireRuntime>.Run(_edit));

        Entries.ShouldContain("db " + MessageLogSql.RecordEditName);
        Env.GuildLog.Sent.ShouldBeEmpty();
    }
}

public sealed class LogDeleteTests : MessageLogEffectTestBase
{
    private Sql Recorded =>
        Env
            .Database.Calls.Find(sql => sql.Name == MessageLogSql.RecordDeleteName)
            .IfNone(() => throw new InvalidOperationException("No delete recorded."));

    private static DeletedMessage Deleted(
        Option<CachedAuthor> cached = default,
        DateTimeOffset? createdAt = null
    ) => new(Guild, Channel, "general", TheMessage, createdAt ?? Created, cached, BotId);

    private void Stores(StoredMessage stored) =>
        Env
            .Database.Returns(MessageLogSql.ForDeleteName, Row(stored))
            .Affects(MessageLogSql.RecordDeleteName, 1);

    [Fact]
    public async Task ADelete_IsAttributedFromTheAuditLog_RecordedThenPosted()
    {
        Stores(Stored());
        Env.Discord.HasDeleteEntry(Guild, Entry(1));

        await Run(LogDelete<GrimoireRuntime>.Run(Deleted()));

        var entries = Entries.ToList();
        entries.IndexOf("db " + MessageLogSql.RecordDeleteName).ShouldBeGreaterThanOrEqualTo(0);
        entries
            .IndexOf("db " + MessageLogSql.RecordDeleteName)
            .ShouldBeLessThan(entries.IndexOf("guild log"));
        Env.GuildLog.Sent.ShouldHaveSingleItem()
            .Message.Embeds[0]
            .Fields!.ShouldContain(field => field.Name == "Deleted By" && field.Value == "<@30>");
    }

    [Fact]
    public async Task ADeleteAndItsAttribution_AreTagged()
    {
        Stores(Stored());
        Env.Discord.HasDeleteEntry(Guild, Entry(1));

        await Traced(LogDelete<GrimoireRuntime>.Run(Deleted()));

        Tag(MessageLogTelemetry.MessageLoggedTag).ShouldBe(Some((object)"recorded"));
        Tag(MessageLogTelemetry.MessageDeleter).ShouldBe(Some((object)"moderator"));
        Tag(MessageLogTelemetry.MessageAttribution).ShouldBe(Some((object)"claimed"));
    }

    [Fact]
    public async Task AnUnattributedDelete_IsTaggedNone()
    {
        Stores(Stored());

        await Traced(LogDelete<GrimoireRuntime>.Run(Deleted()));

        Tag(MessageLogTelemetry.MessageAttribution).ShouldBe(Some((object)"none"));
        Tag(MessageLogTelemetry.MessageDeleter).ShouldBe(Some((object)"unknown"));
    }

    [Fact]
    public async Task ADeletePurgedBeforeItsRecord_PostsNothing()
    {
        Env.Database.Returns(MessageLogSql.ForDeleteName, Row(Stored()))
            .Affects(MessageLogSql.RecordDeleteName, 0);

        await Traced(LogDelete<GrimoireRuntime>.Run(Deleted()));

        Env.GuildLog.Sent.ShouldBeEmpty();
        Tag(MessageLogTelemetry.MessageLoggedTag).ShouldBe(Some((object)"already_deleted"));
    }

    [Fact]
    public async Task WithTheModuleOff_ADeleteReadsNothing()
    {
        MessageLogOff();

        await Run(LogDelete<GrimoireRuntime>.Run(Deleted()));

        Entries.ShouldNotContain("db " + MessageLogSql.ForDeleteName);
    }

    [Fact]
    public async Task WithoutAttachments_NothingIsDownloaded()
    {
        Stores(Stored());

        await Run(LogDelete<GrimoireRuntime>.Run(Deleted()));

        Entries.ShouldNotContain(entry =>
            entry.StartsWith("attachments ", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task TheBotsOwnDelete_SkipsPluralKitAndTheAuditLog()
    {
        Stores(Stored());
        await Run(BotDeletions<GrimoireRuntime>.Expect(TheMessage, new BotDeletion.Spam()));

        await Run(LogDelete<GrimoireRuntime>.Run(Deleted(createdAt: At.AddSeconds(-5))));

        Entries.ShouldNotContain(ReadAudit);
        Env.PluralKit.Calls.ShouldBe(0);
        Env.GuildLog.Sent.ShouldHaveSingleItem()
            .Message.Embeds[0]
            .Fields!.ShouldContain(field =>
                field.Name == "Deleted By" && field.Value == "<@2> (spam)"
            );
    }

    [Fact]
    public async Task AnOriginalReplacedByAProxy_IsLinked_AndNotPosted()
    {
        Stores(Stored());
        Env.Database.Affects(MessageLogSql.LinkProxyName, 1);
        Env.PluralKit.Knows(
            new PluralKitMessage(
                "901",
                TheMessage.Value.ToString(),
                new PluralKitMessage.Entity("abcde"),
                new PluralKitMessage.Entity("fghij")
            )
        );

        await Run(LogDelete<GrimoireRuntime>.Run(Deleted(createdAt: At.AddSeconds(-5))));

        Entries.ShouldContain("db " + MessageLogSql.LinkProxyName);
        Entries.ShouldNotContain("db " + MessageLogSql.RecordDeleteName);
        Env.GuildLog.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task AKnownProxy_AsksPluralKitNothing()
    {
        Stores(Stored(proxy: Proxy));

        await Run(LogDelete<GrimoireRuntime>.Run(Deleted(createdAt: At.AddSeconds(-5))));

        Env.PluralKit.Calls.ShouldBe(0);
        Env.GuildLog.Sent.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ARefusedAuditRead_ReportsTheIssue_AndStillPosts()
    {
        Stores(Stored());
        Env.Discord.Fails(
            "Discord.RecentDeletes",
            FakeDiscord.MissingPermission(Guild, "View Audit Log")
        );

        await Traced(LogDelete<GrimoireRuntime>.Run(Deleted()));

        Tag(MessageLogTelemetry.MessageAttribution).ShouldBe(Some((object)"forbidden"));
        Env.GuildIssues.Reported.ShouldHaveSingleItem()
            .ShouldBe(GuildIssueCatalog.CannotReadAuditLog(Guild));
        Env.GuildLog.Sent.ShouldHaveSingleItem();
        Recorded.ShouldNotBeNull();
    }

    [Fact]
    public async Task AnAuditOutage_StillPosts_WithoutAnAlert_AndIsCounted()
    {
        Stores(Stored());
        Env.Discord.Fails("Discord.RecentDeletes", FakeDiscord.Outage());

        await Traced(LogDelete<GrimoireRuntime>.Run(Deleted()));

        Tag(MessageLogTelemetry.MessageAttribution).ShouldBe(Some((object)"failed"));
        Env.Telemetry.Counts.Find(count => count.Counter == Counter.AttributionFailures)
            .ShouldBeSome()
            .Tags.Items.ShouldContain((TelemetryNames.Outcome, (object)"Unavailable"));
        Env.GuildLog.Sent.ShouldHaveSingleItem();
        Env.Alerts.Sent.ShouldBeEmpty();
        Env.Telemetry.Counts.Map(count => count.Counter).ShouldContain(Counter.AttributionFailures);
    }

    [Fact]
    public async Task AnUnsavedDelete_UsesUpItsUnit_SoTheNextDeleteIsTheAuthorsOwn()
    {
        Env.Discord.HasDeleteEntry(Guild, Entry(1));
        Env.Database.Returns<MessageLogSql.StoredRow>(MessageLogSql.ForDeleteName);
        await Run(LogDelete<GrimoireRuntime>.Run(Deleted()));
        Stores(Stored());

        await Run(LogDelete<GrimoireRuntime>.Run(Deleted()));

        Env.GuildLog.Sent.ShouldHaveSingleItem()
            .Message.Embeds[0]
            .Fields!.ShouldNotContain(field => field.Name == "Deleted By");
    }

    [Fact]
    public async Task ACachedBotsDelete_ReadsNothing()
    {
        Env.Database.Returns<MessageLogSql.StoredRow>(MessageLogSql.ForDeleteName);

        await Run(
            LogDelete<GrimoireRuntime>.Run(
                Deleted(Some<CachedAuthor>(new CachedAuthor.Bot(Author)))
            )
        );

        Entries.ShouldNotContain(ReadAudit);
    }

    [Fact]
    public async Task AReplayedDelete_PostsNothing()
    {
        Stores(Stored(more: [MessageLogFixture.Deleted(1)]));

        await Run(LogDelete<GrimoireRuntime>.Run(Deleted()));

        Entries.ShouldNotContain("db " + MessageLogSql.RecordDeleteName);
        Env.GuildLog.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task AFailedRecord_PostsNothing()
    {
        Stores(Stored());
        Env.Database.Fails(MessageLogSql.RecordDeleteName, new Unavailable("down"));
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);

        (
            await LogDelete<GrimoireRuntime>.Run(Deleted()).RunAsync(Env.Runtime, linked.Env)
        ).ShouldFail();

        Env.GuildLog.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task WithTheDeleteLogOff_NothingIsDownloaded()
    {
        Stores(Stored(attachments: ["https://cdn.test/a.png"]));
        Env.GuildLog.Logged = false;

        await Run(LogDelete<GrimoireRuntime>.Run(Deleted()));

        Entries.ShouldContain("db " + MessageLogSql.RecordDeleteName);
        Entries.ShouldNotContain(entry =>
            entry.StartsWith("attachments ", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task AnImage_IsDownloaded_AndAttached()
    {
        Stores(Stored(attachments: ["https://cdn.test/a.png"]));
        Env.Attachments.Answers(
            "https://cdn.test/a.png",
            new AttachmentDownload.Downloaded("a.png", new byte[] { 1 })
        );

        await Run(LogDelete<GrimoireRuntime>.Run(Deleted()));

        Env.GuildLog.Sent.ShouldHaveSingleItem()
            .Message.Files.ShouldHaveSingleItem()
            .FileName.ShouldBe("attachment0.png");
    }
}

public sealed class LogBulkDeleteTests : MessageLogEffectTestBase
{
    private static readonly BulkDeletedMessages _bulk = new(
        Guild,
        Channel,
        [new MessageId(1), new MessageId(2), new MessageId(3)],
        BotId
    );

    [Fact]
    public async Task TheLiveOnes_AreRecorded_AndPostedWithTheCountAndTheDeleter()
    {
        Env.Database.Returns(
                MessageLogSql.ForBulkName,
                Row(Stored("a", id: new MessageId(1))),
                Row(Stored("b", [Deleted(1)], id: new MessageId(2)))
            )
            .Affects(MessageLogSql.RecordDeletesName, 1);
        Env.Discord.HasDeleteEntry(
            Guild,
            Entry(1, 3, kind: DeleteAuditKind.Bulk, reason: "ModName purged these messages.")
        );

        await Run(LogBulkDelete<GrimoireRuntime>.Run(_bulk));

        var post = Env.GuildLog.Sent.ShouldHaveSingleItem();
        post.Message.Embeds[0]
            .Description.ShouldBe(
                "**Messages deleted:** 3 · **Saved in the log:** 1\n**Channel:** <#501>\n"
                    + "**Deleted by:** <@30> — ModName purged these messages.\n"
                    + "The saved messages are in the attached file."
            );
        post.Message.Files.ShouldHaveSingleItem()
            .FileName.ShouldBe("bulk-delete-20261120-120000.md");
    }

    /// <summary>A bulk the bot announced (a purge) names the bot and who purged, without reading the audit log.</summary>
    [Fact]
    public async Task AnAnnouncedBulk_NamesTheBot_WithoutTheAuditLog()
    {
        Env.Database.Returns(MessageLogSql.ForBulkName, Row(Stored("a", id: new MessageId(1))))
            .Affects(MessageLogSql.RecordDeletesName, 1);
        Env.BotDeletions.Expect(
                [new MessageId(2), new MessageId(3)],
                new BotDeletion.Purged(new UserId(30))
            )
            .Run();

        await Run(LogBulkDelete<GrimoireRuntime>.Run(_bulk));

        Entries.ShouldNotContain(ReadAudit);
        Env.GuildLog.Sent.ShouldHaveSingleItem()
            .Message.Embeds[0]
            .Description.ShouldNotBeNull()
            .ShouldContain($"**Deleted by:** <@{BotId.Value}> (purged by <@30>)\n");
        Env.BotDeletions.Take(new MessageId(3)).Run().ShouldBe(Option<BotDeletion>.None);
    }

    [Fact]
    public async Task NoneSaved_PostsNothing()
    {
        Env.Database.Returns<MessageLogSql.StoredRow>(MessageLogSql.ForBulkName);

        await Run(LogBulkDelete<GrimoireRuntime>.Run(_bulk));

        Entries.ShouldNotContain("db " + MessageLogSql.RecordDeletesName);
        Env.GuildLog.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task WithTheModuleOff_NothingIsRead()
    {
        MessageLogOff();

        await Run(LogBulkDelete<GrimoireRuntime>.Run(_bulk));

        Entries.ShouldNotContain("db " + MessageLogSql.ForBulkName);
    }
}
