// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.Features.Shared;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Features.Moderation.Mute.MuteFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.SpamFilter;

/// <summary>The whole spam filter against the fake runtime.</summary>
public sealed class CatchSpamTests
{
    private const string DeleteMessage = "discord Discord.DeleteMessage";
    private const string Expect = "deletions Expect";
    private const string Score = "spam Score";
    private const string MutesSince = $"db {SinSql.MutesSinceName}";
    private const string InsertSin = $"db {SinSql.InsertName}";
    private const string InsertMute = $"db {MuteSql.InsertPendingUnlessInForceName}";

    private static readonly ChannelId _channel = new(20);
    private static readonly ChannelId _category = new(21);
    private static readonly MessageId _message = new(900);

    private readonly TestEnv _env = Env();

    public CatchSpamTests()
    {
        this._env.Settings.Has(Guild, new ModuleStates { Moderation = true, AntiSpam = true });
        this._env.Database.Returns<SinSql.SinRow>(SinSql.MutesSinceName)
            .Affects(MuteSql.InsertPendingUnlessInForceName, 1);
        this._env.Discord.Has(
            new MessageSnapshot(_message, _channel, Guild, Target, "spam", At, None, [])
        );
        this._env.SpamTracker.Says(new SpamVerdict.Spam(70));
        this._env.Discord.HasBot(Bot);
    }

    private static MemberSnapshot Bot =>
        TheBot with
        {
            Permissions = new DiscordPermissions(DiscordPermission.ManageRoles),
        };

    private GuildLogMessage TheLog => this._env.GuildLog.Sent.ShouldHaveSingleItem();

    private static SpamMessage Message(MemberSnapshot? author = null, bool owner = false) =>
        new(
            Guild,
            GuildName,
            _channel,
            new Dictionary<ChannelId, ChannelId?> { [_channel] = _category, [_category] = null },
            new MessageFacts(_message, At, 4, 0, 0, false, 0, 0),
            author ?? Muted(false),
            owner
        );

    /// <summary>What the pipeline does with a scored message: score it, then catch it on a spam verdict.</summary>
    private Task<Fin<Unit>> Attempt(SpamMessage? message = null)
    {
        var spam = message ?? Message();
        this._env.Discord.Has(spam.Author);
        return this._env.Run(
            CatchSpam<GrimoireRuntime>
                .Score(spam)
                .Bind(check =>
                    Effect.When(
                        check is SpamCheck.Scored(SpamVerdict.Spam),
                        CatchSpam<GrimoireRuntime>.Catch(spam)
                    )
                )
        );
    }

    private async Task Run(SpamMessage? message = null) =>
        (await this.Attempt(message)).ShouldSucceed();

    /// <summary>The recorded mute's length: its end time less its set time.</summary>
    private TimeSpan Length() =>
        (DateTimeOffset)Parameter(this._env, MuteSql.InsertPendingUnlessInForceName, "EndTime")!
        - (DateTimeOffset)Parameter(this._env, MuteSql.InsertPendingUnlessInForceName, "SetAt")!;

    private static string Description(GuildLogMessage log) =>
        log.Message.Embeds.Single().Description!;

    private static SinSql.SinRow MuteRow(long id, DateTimeOffset at, bool pardoned = false) =>
        new(
            new SinId(id),
            (int)SinType.Mute,
            Target,
            Guild,
            null,
            at,
            None,
            pardoned ? Some(new ModeratorId(9)) : None,
            pardoned ? Some(at) : None,
            None
        );

    [Theory]
    [InlineData(DiscordPermission.ManageChannels, false)]
    [InlineData(DiscordPermission.SendMessages, true)]
    public async Task Staff_AreNotScored(DiscordPermission permission, bool owner)
    {
        await this.Run(
            Message(Muted(false) with { Permissions = new DiscordPermissions(permission) }, owner)
        );

        this._env.Journal.Entries.ShouldNotContain(Score);
    }

    [Fact]
    public async Task ANeverOverride_UpTheTree_StopsTheScore()
    {
        this._env.Settings.Has(Guild, SpamFilterOverrides.Empty.With(_category, ChannelRule.Never));

        await this.Run();

        this._env.Journal.Entries.ShouldNotContain(Score);
    }

    [Fact]
    public async Task ACleanMessage_WritesNothing_AndCallsDiscordForNothing()
    {
        this._env.SpamTracker.Says(new SpamVerdict.Clean());

        await this.Run();

        this._env.Journal.Entries.ShouldContain(Score);
        this._env.Journal.Entries.ShouldNotContain(entry =>
            entry.StartsWith("db ", StringComparison.Ordinal)
            || entry.StartsWith("discord ", StringComparison.Ordinal)
        );
    }

    /// <summary>/Mute's order, as the System, and the delete last, handed to the delete log first.</summary>
    [Fact]
    public async Task Spam_IsMutedLoggedAndDeleted_InThatOrder()
    {
        await this.Run();

        var entries = this._env.Journal.Entries.ToList();
        string[] order = [MutesSince, InsertSin, InsertMute, Grant, SendDm, Expect, DeleteMessage];
        var positions = order.Select(entry => entries.IndexOf(entry)).ToList();
        positions.ShouldAllBe(position => position >= 0);
        positions.ShouldBe(positions.Order().ToList());
        entries.ShouldNotContain(entry =>
            entry.EndsWith(MuteSql.ReplaceInForceName, StringComparison.Ordinal)
        );
        this._env.Discord.Deleted.ShouldBe([(_channel, _message)]);

        Value(
                this._env.Database.Calls.Single(call => call.Name == SinSql.InsertName).Parameters!,
                "Actor"
            )
            .ShouldBeNull("the System");
        Parameter(this._env, MuteSql.InsertPendingUnlessInForceName, "SetBy")
            .ShouldBeNull("the System");
        this.Length().ShouldBe(TimeSpan.FromMinutes(1));

        var embed = this.TheLog.Message.Embeds.Single();
        embed.Author!.Name.ShouldBe("Mute");
        (
            Field(embed, "Length"),
            Field(embed, "Channel"),
            Field(embed, "Reason"),
            Field(embed, "Notified")
        ).ShouldBe(("1 Minute", $"<#{_channel.Value}>", "Auto mod: Spam detected.", "By DM"));
        embed.Fields!.Single(field => field.Name == "Channel").Inline.ShouldBeTrue();
        FieldNames(embed).ShouldNotContain("Moderator");
        FieldNames(embed).ShouldNotContain("Status");

        this._env.Telemetry.Counts.ShouldContain(count => count.Counter == Counter.SpamCaught);
        this._env.Telemetry.Counts.ShouldContain(count =>
            count.Counter == Counter.ModerationActions
        );
    }

    [Fact]
    public async Task TheDm_NamesTheServer_AndTheLength()
    {
        await this.Run();

        this._env.Discord.DirectMessages.ShouldHaveSingleItem()
            .Message.Embeds.Single()
            .Description.ShouldBe(
                $"You have been muted in **{GuildName}** for 1 Minute by the spam filter: you sent too many "
                    + "messages too quickly."
            );
    }

    /// <summary>Every active mute in the last day doubles the next; a pardoned one doesn't count.</summary>
    [Fact]
    public async Task TheLength_DoublesForEachActiveMute_ButNotForAPardonedOne()
    {
        this._env.Database.Returns(
            SinSql.MutesSinceName,
            MuteRow(1, this._env.Clock.Now.AddHours(-2)),
            MuteRow(2, this._env.Clock.Now.AddHours(-1)),
            MuteRow(3, this._env.Clock.Now.AddMinutes(-30), true)
        );

        await this.Run();

        this.Length().ShouldBe(TimeSpan.FromMinutes(4));
        Parameter(this._env, SinSql.MutesSinceName, "Since")
            .ShouldBe(this._env.Clock.Now.AddDays(-1));
    }

    [Fact]
    public async Task ARefusedGrant_IsQueued_AndTheSpamIsStillDeleted()
    {
        this._env.Discord.Fails(
            "Discord.GrantRole",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        await this.Run();

        Field(this.TheLog.Message.Embeds.Single(), "Status").ShouldStartWith("Queued:");
        this._env.Discord.Deleted.ShouldBe([(_channel, _message)]);
    }

    [Fact]
    public async Task AnOutageInTheRecord_RunsNothingAfterIt()
    {
        this._env.Database.Fails(SinSql.InsertName, new Unavailable("down"));

        (await this.Attempt()).ShouldFail().ShouldBeOfType<Unavailable>();

        this._env.Journal.Entries.ShouldNotContain(Grant);
        this._env.Journal.Entries.ShouldNotContain(DeleteMessage);
        this._env.GuildLog.Sent.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMemberAlreadyMuted_GetsNoNewMute_AndTheLineSaysWhy(bool active)
    {
        var inForce = AMute(
            active ? new ItemState.Active(At.AddHours(-1)) : new ItemState.Pending(),
            At.AddHours(3)
        );
        this._env.Database.Returns(MuteSql.InForceName, Row(inForce));

        await this.Run();

        this._env.Journal.Entries.ShouldNotContain(InsertSin);
        this._env.Journal.Entries.ShouldNotContain(Grant);
        this._env.Discord.Deleted.ShouldBe([(_channel, _message)]);
        Description(this.TheLog)
            .ShouldBe(
                active
                    ? $"Deleted spam from <@{Target.Value}> in <#{_channel.Value}>. They're already muted until "
                        + $"<t:{At.AddHours(3).ToUnixTimeSeconds()}:f>, but the mute role doesn't stop them posting there. "
                        + "Check the channel's permissions, or run `/Diagnostics Fix`."
                    : $"Deleted spam from <@{Target.Value}> in <#{_channel.Value}>. Their mute until "
                        + $"<t:{At.AddHours(3).ToUnixTimeSeconds()}:f> isn't in force yet: I couldn't give the mute role, and "
                        + "I'm still trying."
            );
    }

    /// <summary>A /Mute that commits between the read and the insert: the sin is rolled back, and the mute read again.</summary>
    [Fact]
    public async Task AMuteThatAppearsMeanwhile_IsAlreadyMuted()
    {
        var reads = 0;
        var inForce = AMute(new ItemState.Pending(), At.AddHours(3));
        this._env.Database.Affects(MuteSql.InsertPendingUnlessInForceName, 0)
            .Returns(MuteSql.InForceName, _ =>
                reads++ == 0 ? Seq<MuteSql.MuteRecord>() : Seq(Row(inForce))
            );

        await this.Run();

        this._env.Journal.Entries.ShouldContain("rollback");
        this._env.Journal.Entries.ShouldNotContain(Grant);
        Description(this.TheLog).ShouldContain("isn't in force yet");
    }

    /// <summary>Only the race's own failure is read again: an outage in the record still fails, mute in force or not.</summary>
    [Fact]
    public async Task AnOutageInTheRecord_IsNotTakenForTheRace()
    {
        var reads = 0;
        this._env.Database.Fails(SinSql.InsertName, new Unavailable("down"))
            .Returns(MuteSql.InForceName, _ =>
                reads++ == 0
                    ? Seq<MuteSql.MuteRecord>()
                    : Seq(Row(AMute(new ItemState.Pending(), At.AddHours(3))))
            );

        (await this.Attempt()).ShouldFail().ShouldBeOfType<Unavailable>();

        this._env.GuildLog.Sent.ShouldBeEmpty();
    }

    /// <summary>With Moderation off the spam is deleted and the mod log told; nothing is recorded.</summary>
    [Fact]
    public async Task WithModerationOff_TheSpamIsDeleted_AndTheLogSaysWhy()
    {
        this._env.Settings.Has(Guild, new ModuleStates { Moderation = false, AntiSpam = true });

        await this.Run();

        this._env.Journal.Entries.ShouldNotContain(MutesSince);
        this._env.Discord.Deleted.ShouldBe([(_channel, _message)]);
        Description(this.TheLog)
            .ShouldBe(
                $"Deleted spam from <@{Target.Value}> in <#{_channel.Value}>. Nobody was muted: the Moderation module is off."
            );
    }

    [Fact]
    public async Task WithNoMuteRole_TheSpamIsDeleted_AndTheLogSaysWhy()
    {
        this._env.Settings.Has(Guild, new ModerationConfig());

        await this.Run();

        this._env.Journal.Entries.ShouldNotContain(MutesSince);
        Description(this.TheLog)
            .ShouldEndWith("no mute role is set. Use `/Mutes Create` or `/Mutes Set`.");
    }

    /// <summary>A deleted role is a guild issue; nothing recorded, the spam still deleted.</summary>
    [Fact]
    public async Task AMissingMuteRole_IsAGuildIssue()
    {
        this._env.Discord.Fails("Discord.GetRole", new NotFound("gone"));

        await this.Run();

        this._env.GuildIssues.Reported.ShouldHaveSingleItem()
            .Code.ShouldBe("spam.mute-role-missing");
        this._env.Journal.Entries.ShouldNotContain(InsertSin);
        this._env.Discord.Deleted.ShouldBe([(_channel, _message)]);
    }

    /// <summary>No Manage Roles, or the role at or above the bot.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABotThatCantGiveTheRole_IsAGuildIssue(bool hasManageRoles)
    {
        this._env.Discord.HasBot(hasManageRoles ? Bot with { TopRolePosition = 40 } : TheBot);

        await this.Run();

        this._env.GuildIssues.Reported.ShouldHaveSingleItem().Code.ShouldBe("spam.cannot-mute");
        this._env.Journal.Entries.ShouldNotContain(InsertSin);
        this._env.Discord.Deleted.ShouldBe([(_channel, _message)]);
        Description(this.TheLog).ShouldEndWith("Nobody was muted: I can't give the mute role.");
    }

    [Fact]
    public async Task ACleanMessage_ReadsNoBot()
    {
        this._env.SpamTracker.Says(new SpamVerdict.Clean());

        await this.Run();

        this._env.Journal.Entries.ShouldNotContain("discord Discord.GetBotMember");
    }

    /// <summary>A failed read of the bot fails the catch before anything is recorded or deleted.</summary>
    [Fact]
    public async Task AFailedBotRead_FailsTheCatch_BeforeTheDelete()
    {
        this._env.Discord.Fails("Discord.GetBotMember", FakeDiscord.Outage());
        this._env.Discord.Has(Message().Author);

        (await this._env.Run(CatchSpam<GrimoireRuntime>.Catch(Message())))
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();

        this._env.Journal.Entries.ShouldNotContain(InsertSin);
        this._env.Discord.Deleted.ShouldBeEmpty();
    }

    /// <summary>A refused delete is the guild's setup, so the handler succeeds after telling it.</summary>
    [Fact]
    public async Task ARefusedDelete_IsAGuildIssue_AndTheHandlerSucceeds()
    {
        this._env.Discord.Fails(
            "Discord.DeleteMessage",
            FakeDiscord.MissingPermission(Guild, "Manage Messages")
        );

        await this.Run();

        this._env.GuildIssues.Reported.ShouldHaveSingleItem()
            .Code.ShouldBe($"spam.cannot-delete:{_channel.Value}");
        this.TheLog.Message.Embeds.Single().Author!.Name.ShouldBe("Mute");
    }

    [Fact]
    public async Task AnOutageInTheDelete_FailsTheHandler_AfterTheRest()
    {
        this._env.Discord.Fails("Discord.DeleteMessage", new Unavailable("down"));

        (await this.Attempt()).ShouldFail().ShouldBeOfType<Unavailable>();

        this._env.Journal.Entries.ShouldContain(Grant);
        this._env.GuildLog.Sent.ShouldHaveSingleItem();
    }

    /// <summary>The delete log learns it was the spam filter before the delete can arrive.</summary>
    [Fact]
    public async Task TheDelete_IsExpectedAsSpam()
    {
        await this.Run();

        this._env.BotDeletions.Take(_message)
            .Run()
            .ShouldBe(Some<BotDeletion>(new BotDeletion.Spam()));
    }

    /// <summary>A log that can't be queued doesn't stop the delete.</summary>
    [Fact]
    public async Task ALogThatCantBeQueued_StillDeletes()
    {
        this._env.GuildLog.Fails = new Unavailable("closed");

        await this.Run();

        this._env.Discord.Deleted.ShouldBe([(_channel, _message)]);
    }
}
