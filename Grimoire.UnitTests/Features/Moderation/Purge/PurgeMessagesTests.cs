// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Purge;
using Grimoire.Features.Shared;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Structs;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Purge;

/// <summary>The whole <c>/Purge</c> effect.</summary>
public sealed class PurgeMessagesTests
{
    private const string Read = "discord Discord.GetMessages";
    private const string Bulk = "discord Discord.BulkDelete";
    private const string Single = "discord Discord.DeleteMessage";
    private const string Expect = "deletions Expect";

    private static readonly ChannelId _channel = new(20);
    private static readonly UserId _author1 = new(100);
    private static readonly UserId _author2 = new(200);

    private readonly TestEnv _env = new();

    public PurgeMessagesTests()
    {
        this._env.Discord.Has(
            new ChannelSnapshot(_channel, Guild, "general", DiscordChannelType.Text, None)
        );
    }

    /// <summary><paramref name="count" /> recent messages, ids 1 (oldest) to count (newest).</summary>
    private ulong[] Seed(int count, Func<int, UserId>? author = null)
    {
        var ids = Enumerable.Range(1, count).Select(i => (ulong)i).ToArray();
        foreach (var id in ids)
            this._env.Discord.Has(
                new MessageSnapshot(
                    new MessageId(id),
                    _channel,
                    Guild,
                    author?.Invoke((int)id) ?? _author1,
                    "text",
                    At.AddMinutes(-1000 + (int)id),
                    None,
                    []
                )
            );
        return ids;
    }

    private Task<Fin<Reply>> Purge(
        int count,
        PurgeTarget? target = null,
        Option<MessageId> commandMessage = default
    ) =>
        this._env.Run(
            PurgeMessages<CommandRuntime>.Run(
                PurgeRequest
                    .Validate(
                        Slash("Purge All"),
                        new PurgeInput(
                            Call(),
                            _channel,
                            target ?? new PurgeTarget.Everyone(),
                            count,
                            commandMessage
                        )
                    )
                    .ShouldSucceed()
            )
        );

    private Seq<ulong> Remaining() =>
        this
            ._env.Discord.GetMessages(_channel, None, 100)
            .Run()
            .Map(message => message.Id.Value)
            .Rev();

    [Fact]
    public async Task ThePagesAreRead_BeforeAnyDelete_AndEachBatchIsAnnouncedFirst()
    {
        this.Seed(250);

        var reply = await this.Purge(250).ShouldSucceed();

        var entries = this._env.Journal.Entries.Filter(entry => entry is Read or Bulk or Expect);
        entries.ShouldBe([Read, Read, Read, Expect, Bulk, Expect, Bulk, Expect, Bulk]);
        reply.Embed.Description.ShouldBe("Purged 250 messages.");
        reply.Embed.Color.ShouldBe(GrimoireColor.Green);
        this.Remaining().ShouldBeEmpty();
    }

    [Fact]
    public async Task TheNewestGo_InOneBulk_WithTheReason_AndAreAnnouncedForTheModerator()
    {
        this.Seed(10);

        var reply = await this.Purge(5).ShouldSucceed();

        var bulk = this._env.Discord.BulkDeletes.ShouldHaveSingleItem();
        bulk.Messages.Map(id => id.Value).ShouldBe([10UL, 9, 8, 7, 6]);
        bulk.Reason.ShouldBe("/Purge by mod");
        this.Remaining().ShouldBe([1UL, 2, 3, 4, 5]);
        this._env.BotDeletions.Take(new MessageId(10))
            .Run()
            .ShouldBe(Some<BotDeletion>(new BotDeletion.Purged(Moderator)));
        var log = reply.Log.ShouldBeSome();
        (log.Guild, log.Type, log.At).ShouldBe((Guild, GuildLogType.Moderation, At));
        log.Message.Embeds[0].Description.ShouldBe("<@30> purged 5 messages in <#20>");
    }

    [Fact]
    public async Task One_UsesTheSingleDelete()
    {
        this.Seed(3);

        (await this.Purge(1).ShouldSucceed()).Embed.Description.ShouldBe("Purged 1 message.");

        this._env.Journal.Entries.ShouldContain(Single);
        this._env.Discord.BulkDeletes.ShouldBeEmpty();
        this._env.Discord.Deleted.ShouldBe([(_channel, new MessageId(3))]);
    }

    [Fact]
    public async Task AHundredAndOne_IsABulk_ThenASingle()
    {
        this.Seed(101);

        await this.Purge(101).ShouldSucceed();

        this._env.Discord.BulkDeletes.ShouldHaveSingleItem().Messages.Count.ShouldBe(100);
        this._env.Discord.Deleted.ShouldBe([(_channel, new MessageId(1))]);
    }

    [Fact]
    public async Task Nothing_IsYellow_NotLogged_AndDeletesNothing()
    {
        var reply = await this.Purge(10).ShouldSucceed();

        reply.Embed.Description.ShouldBe(PurgeMessages.NothingToPurge);
        reply.Embed.Color.ShouldBe(GrimoireColor.Yellow);
        reply.Log.ShouldBe(None);
        this._env.Journal.Entries.ShouldNotContain(Bulk);
        this._env.Journal.Entries.ShouldNotContain(Single);
    }

    [Fact]
    public async Task OlderMessages_Stay_AndTheReplySaysSo()
    {
        this._env.Discord.Has(
            new MessageSnapshot(
                new MessageId(1),
                _channel,
                Guild,
                _author1,
                "old",
                At.AddDays(-20),
                None,
                []
            )
        );
        this._env.Discord.Has(
            new MessageSnapshot(
                new MessageId(2),
                _channel,
                Guild,
                _author1,
                "new",
                At.AddMinutes(-1),
                None,
                []
            )
        );
        this._env.Discord.Has(
            new MessageSnapshot(
                new MessageId(3),
                _channel,
                Guild,
                _author1,
                "new",
                At.AddMinutes(-1),
                None,
                []
            )
        );

        var reply = await this.Purge(10).ShouldSucceed();

        reply.Embed.Description.ShouldBe($"Purged 2 messages.\n{PurgeMessages.OlderMessagesStay}");
        this.Remaining().ShouldBe([1UL]);
    }

    [Fact]
    public async Task AUser_LosesOnlyTheirNewest_AndTheLogNamesThem()
    {
        this.Seed(10, id => id % 2 == 0 ? _author1 : _author2);

        var reply = await this.Purge(3, new PurgeTarget.Author(User(_author1))).ShouldSucceed();

        this._env.Discord.BulkDeletes.ShouldHaveSingleItem()
            .Messages.Map(id => id.Value)
            .ShouldBe([10UL, 8, 6]);
        this._env.Discord.BulkDeletes[0].Reason.ShouldBe("/Purge of someone's messages by mod");
        reply
            .Log.ShouldBeSome()
            .Message.Embeds[0]
            .Description.ShouldBe("<@30> purged 3 messages from <@100> in <#20>");
    }

    [Fact]
    public async Task AnOutageWhileReading_DeletesNothing()
    {
        this.Seed(150);
        this._env.Discord.FailsAfter(
            "Discord.GetMessages",
            1,
            FakeDiscord.Outage("Discord.GetMessages")
        );

        (await this.Purge(150)).ShouldFail().ShouldBeOfType<Unavailable>();

        this._env.Journal.Entries.ShouldNotContain(Bulk);
        this._env.Discord.BulkDeletes.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheFirstBatchRefused_FailsTheCommand()
    {
        this.Seed(5);
        this._env.Discord.Fails(
            "Discord.BulkDelete",
            FakeDiscord.MissingPermission(Guild, "Manage Messages")
        );

        (await this.Purge(5)).ShouldFail().ShouldBeOfType<Forbidden>();

        this._env.Journal.Entries.Count(entry => entry == Bulk).ShouldBe(1);
    }

    [Fact]
    public async Task ALaterBatchFailing_StopsThere_ReplyingAndLoggingWhatWent()
    {
        this.Seed(250);
        this._env.Discord.FailsAfter(
            "Discord.BulkDelete",
            1,
            FakeDiscord.Outage("Discord.BulkDelete")
        );

        var reply = await this.Purge(250).ShouldSucceed();

        reply.Embed.Color.ShouldBe(GrimoireColor.Yellow);
        reply.Embed.Description.ShouldBe(
            "Purged 100 of 250 messages. Then Discord refused: Discord could not be reached."
        );
        reply
            .Log.ShouldBeSome()
            .Message.Embeds[0]
            .Description.ShouldBe("<@30> purged 100 messages in <#20>");
        this._env.Journal.Entries.Count(entry => entry == Bulk).ShouldBe(2);
        this._env.Log.Entries.ShouldContain(entry =>
            entry.Category == "Grimoire.Purge" && entry.Template.StartsWith("A purge stopped after")
        );
        this._env.Telemetry.Spans.Exists(span =>
                span.Name == "discord Discord.BulkDelete" && span.Outcome != "success"
            )
            .ShouldBeTrue();
    }

    [Fact]
    public async Task ABulkDelete_IsNeverRetried()
    {
        this.Seed(5);
        this._env.Discord.Fails("Discord.BulkDelete", FakeDiscord.Outage("Discord.BulkDelete"));

        await this.Purge(5);

        this._env.Journal.Entries.Count(entry => entry == Bulk).ShouldBe(1);
    }

    [Fact]
    public async Task Text_StartsBeforeTheCommandsMessage_AndDeletesIt_Uncounted()
    {
        this.Seed(10);

        var reply = await this.Purge(3, commandMessage: new MessageId(10)).ShouldSucceed();

        this._env.Discord.BulkDeletes.ShouldHaveSingleItem()
            .Messages.Map(id => id.Value)
            .ShouldBe([10UL, 9, 8, 7]);
        reply.Embed.Description.ShouldBe("Purged 3 messages.");
    }

    [Fact]
    public async Task Text_WithNothingFound_StillDeletesTheCommandsMessage()
    {
        this.Seed(1);

        var reply = await this.Purge(3, new PurgeTarget.Author(User(_author2)), new MessageId(1))
            .ShouldSucceed();

        this._env.Discord.Deleted.ShouldBe([(_channel, new MessageId(1))]);
        reply.Embed.Description.ShouldBe(PurgeMessages.NothingToPurge);
    }

    [Fact]
    public async Task Progress_ShowsOnlyWithTwoOrMoreBatches()
    {
        this.Seed(5);
        await this.Purge(5).ShouldSucceed();
        this._env.Command.ProgressEdits.ShouldBeEmpty();

        var many = new TestEnv();
        many.Discord.Has(
            new ChannelSnapshot(_channel, Guild, "general", DiscordChannelType.Text, None)
        );
        for (var id = 1UL; id <= 150; id++)
            many.Discord.Has(
                new MessageSnapshot(
                    new MessageId(id),
                    _channel,
                    Guild,
                    _author1,
                    "text",
                    At.AddMinutes(-1),
                    None,
                    []
                )
            );
        await many.Run(
                PurgeMessages<CommandRuntime>.Run(
                    PurgeRequest
                        .Validate(
                            Slash("Purge All"),
                            new PurgeInput(Call(), _channel, new PurgeTarget.Everyone(), 150, None)
                        )
                        .ShouldSucceed()
                )
            )
            .ShouldSucceed();

        many.Command.ProgressEdits.ShouldHaveSingleItem()
            .Description.ShouldBe("Deleted 100 of 150 messages…");
    }

    [Fact]
    public async Task TheRootSpan_IsTagged()
    {
        this.Seed(3);

        await this
            ._env.Run(
                Telemetry<CommandRuntime>.Span(
                    Operation.Event("Probe", Guild),
                    PurgeMessages<CommandRuntime>.Run(
                        PurgeRequest
                            .Validate(
                                Slash("Purge All"),
                                new PurgeInput(
                                    Call(),
                                    _channel,
                                    new PurgeTarget.Everyone(),
                                    10,
                                    None
                                )
                            )
                            .ShouldSucceed()
                    )
                )
            )
            .ShouldSucceed();

        (
            this.Tag(ModerationTelemetry.PurgeScanned),
            this.Tag(ModerationTelemetry.PurgeDeleted),
            this.Tag(ModerationTelemetry.PurgeStopTag)
        ).ShouldBe((Some<object>(3), Some<object>(3), Some<object>("end")));
    }

    private Option<object> Tag(string name) =>
        this._env.Telemetry.Spans.Choose(span => span.Tagged.Find(name)).Head;

    [Fact]
    public void ACountOutOfRange_IsRefused_BeforeAnythingIsRead() =>
        PurgeRequest
            .Validate(
                Slash("Purge All"),
                new PurgeInput(Call(), _channel, new PurgeTarget.Everyone(), 0, None)
            )
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe(PurgeCount.OutOfRange);
}
