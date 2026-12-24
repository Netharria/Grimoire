// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.PublishSins;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Features.Moderation.Sins.SinFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Sins;

/// <summary>/Publish against the fake runtime.</summary>
public sealed class PublishSinTests
{
    private static readonly ChannelId _banLog = new(600);
    private static readonly MessageId _stored = new(700);

    private readonly TestEnv _env = new();

    public PublishSinTests()
    {
        this._env.Settings.Has(
            Guild,
            new ModerationConfig { PublicModerationLogChannel = _banLog }
        );
        this._env.Discord.Has(
            new ChannelSnapshot(_banLog, Some(Guild), "ban-log", DiscordChannelType.Text, None)
        );
        this._env.Database.Returns<MessageId>("PublishedMessages.Stored")
            .Returns("PublishedMessages.Remember", true);
    }

    private Task<Fin<Reply>> Publish(PublishType what) =>
        this._env.Run(
            PublishSin<CommandRuntime>.Run(
                PublishRequest
                    .Validate(Slash("Publish"), new PublishInput(Call(), SinNumber, what))
                    .ShouldSucceed()
            )
        );

    private static DiscordEmbed PostedEmbed(DiscordMessageBuilder message) =>
        message.Embeds.ShouldHaveSingleItem();

    [Theory]
    [InlineData(PublishType.Ban, SinType.Ban)]
    [InlineData(PublishType.Unban, SinType.Ban)]
    [InlineData(PublishType.Kick, SinType.Kick)]
    public void TheSinType_FollowsFromWhatIsPublished(PublishType what, SinType type)
    {
        PublishRequest
            .Validate(Slash("Publish"), new PublishInput(Call(), SinNumber, what))
            .ShouldSucceed()
            .SinType.ShouldBe(type);
    }

    [Fact]
    public async Task AFirstPublish_Posts_Remembers_RepliesAndLogs()
    {
        this._env.Database.Returns("Sins.Find", Found(SinType.Ban, reason: "spamming"));

        var reply = await this.Publish(PublishType.Ban).ShouldSucceed();

        var (channel, message) = this._env.Discord.Sent.ShouldHaveSingleItem();
        channel.ShouldBe(_banLog);
        var embed = PostedEmbed(message);
        embed.Title.ShouldBe("Ban");
        embed.Description.ShouldNotBeNull().ShouldContain("**User:** target (40)");
        embed.Description.ShouldContain("**Reason:** spamming");
        this._env.Journal.Entries.ShouldContain("db PublishedMessages.Remember");
        reply.Embed.Description.ShouldBe("Successfully published ban : 7");
        reply
            .Log.ShouldBeSome()
            .Message.Embeds.ShouldHaveSingleItem()
            .Description.ShouldBe("<@30> published ban reason of sin 7");
    }

    [Fact]
    public async Task APublishedSin_IsEditedInPlace_AndNothingIsWritten()
    {
        this._env.Database.Returns("Sins.Find", Found(SinType.Ban))
            .Returns("PublishedMessages.Stored", _stored);
        this._env.Discord.Has(
            new MessageSnapshot(_stored, _banLog, Some(Guild), BotId, "", At, None, [])
        );

        await this.Publish(PublishType.Ban).ShouldSucceed();

        this._env.Discord.Edited.ShouldHaveSingleItem().Message.ShouldBe(_stored);
        this._env.Discord.Sent.ShouldBeEmpty();
        this._env.Journal.Entries.ShouldNotContain("db PublishedMessages.Remember");
    }

    /// <summary>The deleted post is replaced once, and the new one is remembered.</summary>
    [Fact]
    public async Task ADeletedPost_IsReposted_AndTheNewIdRemembered()
    {
        this._env.Database.Returns("Sins.Find", Found(SinType.Ban))
            .Returns("PublishedMessages.Stored", _stored);

        await this.Publish(PublishType.Ban).ShouldSucceed();

        this._env.Discord.Sent.ShouldHaveSingleItem();
        var remembered = this._env.Database.Calls.Single(call =>
            call.Name == "PublishedMessages.Remember"
        );
        Value(remembered.Parameters!, "Message").ShouldNotBe(_stored);
    }

    [Fact]
    public async Task NoBanLog_SaysNoneIsSet()
    {
        this._env.Settings.Has(Guild, new ModerationConfig());

        (await this.Publish(PublishType.Ban))
            .ShouldFail()
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe(
                "No public ban log is set. Use `/ModSettings PublicBanLog` to set one."
            );
    }

    [Fact]
    public async Task ASinOfAnotherType_IsNotFound()
    {
        this._env.Database.Returns("Sins.Find", Found());

        (await this.Publish(PublishType.Ban))
            .ShouldFail()
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe("Could not find a ban with that Sin Id.");
    }

    [Fact]
    public async Task AnUnpardonedBan_CantHaveItsUnbanPublished()
    {
        this._env.Database.Returns("Sins.Find", Found(SinType.Ban));

        (await this.Publish(PublishType.Unban))
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("The ban must be pardoned first before the unban can be published.");
        this._env.Discord.Sent.ShouldBeEmpty();
    }

    /// <summary>The pardon's own date with its newest reason, and the wording for a legacy pardon with none.</summary>
    [Theory]
    [InlineData("they appealed", "they appealed")]
    [InlineData(null, "No reason given")]
    public async Task AnUnban_ShowsThePardonsDateAndReason(string? pardonReason, string shown)
    {
        var pardonedAt = At.AddDays(-2);
        this._env.Database.Returns(
            "Sins.Find",
            Found(SinType.Ban, At.AddDays(-9), pardonedAt: pardonedAt, pardonReason: pardonReason)
        );

        await this.Publish(PublishType.Unban).ShouldSucceed();

        var embed = PostedEmbed(this._env.Discord.Sent.Single().Message);
        embed.Title.ShouldBe("Unban");
        embed.Description.ShouldNotBeNull().ShouldContain($"**Reason:** {shown}");
        embed.Description.ShouldContain($"<t:{pardonedAt.ToUnixTimeSeconds()}:f>");
    }

    /// <summary>A deleted channel gets its own message, before anything is posted.</summary>
    [Fact]
    public async Task ADeletedBanLogChannel_SaysSo()
    {
        this._env.Settings.Has(
            Guild,
            new ModerationConfig { PublicModerationLogChannel = new ChannelId(601) }
        );
        this._env.Database.Returns("Sins.Find", Found(SinType.Ban));

        (await this.Publish(PublishType.Ban))
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe(
                "The public ban log channel no longer exists. Use `/ModSettings PublicBanLog` to set another."
            );
    }

    [Fact]
    public async Task ARefusedPost_FailsWithTheRefusal_AndRemembersNothing()
    {
        this._env.Database.Returns("Sins.Find", Found(SinType.Ban));
        this._env.Discord.Fails(
            "Discord.SendMessage",
            FakeDiscord.MissingPermission(Guild, "Send Messages")
        );

        (await this.Publish(PublishType.Ban))
            .ShouldFail()
            .ShouldBeOfType<Forbidden>()
            .Refusal.IsSome.ShouldBeTrue();
        this._env.Journal.Entries.ShouldNotContain("db PublishedMessages.Remember");
    }

    /// <summary>The post went out; the next publish posts again, since nothing was remembered.</summary>
    [Fact]
    public async Task AFailedRemember_AfterThePost_IsUnavailable()
    {
        this._env.Database.Returns("Sins.Find", Found(SinType.Ban))
            .Fails("PublishedMessages.Remember", new Unavailable("down"));

        (await this.Publish(PublishType.Ban)).ShouldFail().ShouldBeOfType<Unavailable>();
        this._env.Discord.Sent.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ASinForgottenBeforeTheRemember_StillReplies_AndLogsAtDebug()
    {
        this._env.Database.Returns("Sins.Find", Found(SinType.Kick))
            .Returns("PublishedMessages.Remember", false);

        (await this.Publish(PublishType.Kick).ShouldSucceed()).Embed.Description.ShouldBe(
            "Successfully published kick : 7"
        );
        this._env.Log.Entries.ShouldContain(entry =>
            entry.Template.Contains("forgotten before its post")
        );
    }

    [Fact]
    public async Task APost_IsNeverRetried()
    {
        this._env.Database.Returns("Sins.Find", Found(SinType.Ban));
        this._env.Discord.Fails("Discord.SendMessage", FakeDiscord.Outage("Discord.SendMessage"));

        await this.Publish(PublishType.Ban);

        this._env.Journal.Entries.Count(entry => entry == "discord Discord.SendMessage")
            .ShouldBe(1);
    }

    /// <summary>A ban shows the sin's own date and reason, even once it's pardoned; only an unban shows the pardon's.</summary>
    [Fact]
    public async Task APardonedBan_StillPublishesTheBansDateAndReason()
    {
        var bannedAt = At.AddDays(-9);
        this._env.Database.Returns(
            "Sins.Find",
            Found(SinType.Ban, bannedAt, "spamming", At.AddDays(-2), "appealed")
        );

        await this.Publish(PublishType.Ban).ShouldSucceed();

        var description = PostedEmbed(this._env.Discord.Sent.Single().Message)
            .Description.ShouldNotBeNull();
        description.ShouldContain("**Reason:** spamming");
        description.ShouldContain($"<t:{bannedAt.ToUnixTimeSeconds()}:f>");
    }

    [Fact]
    public async Task AnUnbanOfAnUnknownSin_IsNotFound_WithTheUnbanWording()
    {
        this._env.Database.Returns<SinSql.FoundRow>("Sins.Find");

        (await this.Publish(PublishType.Unban))
            .ShouldFail()
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe("Could not find a ban with Sin Id: 7");
    }

    /// <summary>Through the boundary: the post's outcome is tagged, and the action counted by type.</summary>
    [Theory]
    [InlineData(false, true, "posted")]
    [InlineData(true, true, "edited")]
    [InlineData(true, false, "reposted")]
    public async Task ThePublishsRootSpan_SaysWhatHappenedToThePost(
        bool stored,
        bool stillThere,
        string tag
    )
    {
        this._env.Settings.Has(Guild, new ModuleStates { Moderation = true });
        this._env.Database.Returns("Sins.Find", Found(SinType.Kick));
        if (stored)
            this._env.Database.Returns("PublishedMessages.Stored", _stored);
        if (stillThere)
            this._env.Discord.Has(
                new MessageSnapshot(_stored, _banLog, Some(Guild), BotId, "", At, None, [])
            );

        (
            await this._env.Run(
                CommandBoundary<CommandRuntime>.Run(
                    Slash("Publish"),
                    Eff<CommandRuntime, Privacy>.Pure(Privacy.Public),
                    invocation =>
                        PublishRequest.Validate(
                            invocation,
                            new PublishInput(Call(), SinNumber, PublishType.Kick)
                        ),
                    PublishSin<CommandRuntime>.Run,
                    Module.Moderation
                )
            )
        ).ShouldSucceed();

        this._env.Telemetry.Spans.Single(span => span.Operation.IsRoot)
            .Tagged.Find(ModerationTelemetry.PublishPostTag)
            .ShouldBe(Some((object)tag));
        this._env.Telemetry.Counts.ShouldContain(count =>
            count.Counter == Counter.ModerationActions
            && count.Tags.Find(ModerationTelemetry.ModerationAction) == Some((object)"publish_kick")
        );
    }
}
