// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Leveling;
using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.Features.Shared.Messages;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Lock.LockFixture;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared.Messages;

/// <summary>The message pipeline against the fake runtime.</summary>
public sealed class HandleMessageTests
{
    private const string Log = "db " + MessageLogSql.SaveName;
    private const string Commands = "catalog Get";
    private const string Xp = "db " + XpSql.EarnName;
    private const string Expect = "deletions Expect";
    private const string Delete = "discord Discord.DeleteMessage";
    private const string Score = "spam Score";

    private static readonly MessageId _message = new(900);

    private static readonly ModuleStates _everythingOn = new()
    {
        Moderation = true,
        AntiSpam = true,
        MessageLog = true,
        Commands = true,
        Leveling = true,
    };

    private readonly TestEnv _env = Env();

    public HandleMessageTests()
    {
        this._env.Settings.Has(Guild, _everythingOn);
        this._env.Discord.Has(Member(Target, 5));
        this._env.SpamTracker.Says(new SpamVerdict.Clean());
        this._env.Database.Returns(MessageLogSql.SaveName, 1);
        this._env.Database.Returns(XpSql.EarnName, new XpSql.Earning(0, true));
    }

    private Seq<string> Entries => this._env.Journal.Entries;

    private static MessageContext Message(
        ChannelId? channel = null,
        Poster? poster = null,
        MessageKind kind = MessageKind.Regular
    ) =>
        new(
            Guild,
            GuildName,
            channel ?? TextId,
            (channel ?? TextId) == ThreadId,
            new Dictionary<ChannelId, ChannelId?>
            {
                [ThreadId] = TextId,
                [TextId] = CategoryId,
                [CategoryId] = null,
            },
            _message,
            kind,
            poster ?? PosterOf(Target),
            new MessageFacts(_message, At, 4, 0, 0, false, 0, 0),
            new MessageCopy(Target, At, "!hello", None, [])
        );

    private static bool NotBuiltIn(string name) => false;

    private async Task<Seq<StepFailure>> Run(MessageContext? message = null) =>
        (
            await this._env.Run(
                HandleMessage<GrimoireRuntime>.Run(message ?? Message(), NotBuiltIn)
            )
        ).ShouldSucceed();

    private void ShouldRunInOrder(params string[] entries)
    {
        var all = this.Entries.ToList();
        var positions = entries.Select(entry => all.IndexOf(entry)).ToList();
        positions.ShouldAllBe(position => position >= 0);
        positions.ShouldBe(positions.Order().ToList());
    }

    private void LockTheThread() => this._env.ThreadLocks.Has(Guild, (ThreadId, At.AddHours(1)));

    [Fact]
    public async Task AnOrdinaryMessage_IsScoredLogged_ThenRunsTheCommand_ThenXp()
    {
        (await this.Run()).ShouldBeEmpty();

        this.ShouldRunInOrder(Score, Log, Commands, Xp);
        this._env.Discord.Deleted.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheModuleStates_AreReadOnce()
    {
        await this.Run(Message(ThreadId));

        this.Entries.Count(entry => entry == "settings.read Modules").ShouldBe(1);
    }

    [Fact]
    public async Task AMessageInALockedThread_IsLoggedThenDeleted_AndNothingElseRuns()
    {
        this.LockTheThread();

        (await this.Run(Message(ThreadId))).ShouldBeEmpty();

        this.ShouldRunInOrder(Log, Expect, Delete);
        this.Entries.ShouldNotContain(Score);
        this.Entries.ShouldNotContain(Commands);
        this.Entries.ShouldNotContain(Xp);
        this._env.Discord.Deleted.ShouldBe([(ThreadId, _message)]);
    }

    [Fact]
    public async Task StaffInALockedThread_RunEveryStep()
    {
        this.LockTheThread();
        this._env.Discord.Has(Member(Moderator, 5));

        await this.Run(Message(ThreadId, PosterOf(Moderator)));

        this.ShouldRunInOrder(Score, Log, Commands, Xp);
        this._env.Discord.Deleted.ShouldBeEmpty();
    }

    [Fact]
    public async Task Spam_IsLoggedThenCaught_AndEarnsNothing()
    {
        this._env.SpamTracker.Says(new SpamVerdict.Spam(70));

        (await this.Run()).ShouldBeEmpty();

        this.ShouldRunInOrder(Score, Log, Expect, Delete);
        this.Entries.ShouldNotContain(Commands);
        this.Entries.ShouldNotContain(Xp);
        this._env.Discord.Deleted.ShouldBe([(TextId, _message)]);
    }

    /// <summary>The fate follows the verdict: a delete the bot isn't allowed still earns nothing.</summary>
    [Fact]
    public async Task SpamThatCantBeDeleted_StillEarnsNothing()
    {
        this._env.SpamTracker.Says(new SpamVerdict.Spam(70));
        this._env.Discord.Fails(
            "Discord.DeleteMessage",
            FakeDiscord.MissingPermission(Guild, "Manage Messages")
        );

        (await this.Run()).ShouldBeEmpty();

        this.Entries.ShouldNotContain(Xp);
        this._env.GuildIssues.Reported.ShouldContain(issue =>
            issue.Code.StartsWith("spam.cannot-delete")
        );
    }

    [Fact]
    public async Task AWebhook_IsLogged_AndOnlyTheLockLooksAtIt()
    {
        this.LockTheThread();

        await this.Run(Message(ThreadId, new Poster.Webhook()));

        this.ShouldRunInOrder(Log, Delete);
        this.Entries.ShouldNotContain(Score);
    }

    [Fact]
    public async Task AWebhookOutsideAThread_IsOnlyLogged()
    {
        await this.Run(Message(poster: new Poster.Webhook()));

        this.Entries.ShouldContain(Log);
        this.Entries.ShouldNotContain(Commands);
        this.Entries.ShouldNotContain(Xp);
        this.Entries.ShouldNotContain(Score);
    }

    [Fact]
    public async Task ABot_IsNotSaved_NorScoredNorRewarded()
    {
        await this.Run(Message(poster: PosterOf(Target, true)));

        this.Entries.Where(entry => entry.StartsWith("bridge", StringComparison.Ordinal))
            .ShouldBeEmpty();
        this.Entries.ShouldNotContain(Log);
        this.Entries.ShouldNotContain(Score);
    }

    [Fact]
    public async Task ASystemMessageInALockedThread_IsDeleted_AndNotLogged()
    {
        this.LockTheThread();

        await this.Run(Message(ThreadId, kind: MessageKind.Other));

        this.Entries.ShouldNotContain(Log);
        this._env.Discord.Deleted.ShouldBe([(ThreadId, _message)]);
    }

    [Fact]
    public async Task WithEveryModuleOff_NoStepRuns()
    {
        this.LockTheThread();
        this._env.Settings.Has(Guild, new ModuleStates());

        await this.Run(Message(ThreadId));

        this.Entries.ShouldNotContain(entry =>
            entry.StartsWith("bridge", StringComparison.Ordinal)
        );
        this.Entries.ShouldNotContain("index Enforces");
        this.Entries.ShouldNotContain(Score);
        this._env.Discord.Deleted.ShouldBeEmpty();
    }

    [Fact]
    public async Task AFailedPermissionLookup_KeepsTheMessage_AndIsReportedAsTheLock()
    {
        this.LockTheThread();
        this._env.Discord.Fails("Discord.PermissionsIn", FakeDiscord.Outage());

        var failures = await this.Run(Message(ThreadId));

        failures
            .ShouldHaveSingleItem()
            .Step.ShouldBe(HandleMessage<GrimoireRuntime>.ThreadLockStep);
        this.ShouldRunInOrder(Score, Log, Commands, Xp);
        this._env.Discord.Deleted.ShouldBeEmpty();
    }

    [Fact]
    public async Task AFailedLog_StillDeletes()
    {
        this.LockTheThread();

        this._env.Database.Fails(MessageLogSql.SaveName, new Unavailable("down"));

        var failures = await this.Run(Message(ThreadId));

        failures
            .ShouldHaveSingleItem()
            .Step.ShouldBe(HandleMessage<GrimoireRuntime>.MessageLogStep);
        this._env.Discord.Deleted.ShouldBe([(ThreadId, _message)]);
    }

    [Fact]
    public async Task AFailedCommand_StillRunsXp_AndBothFailuresAreKept()
    {
        this._env.Database.Fails(XpSql.EarnName, new Unavailable("down"));

        this._env.CommandCatalog.Fails = new Unavailable("down");

        var failures = await this.Run();

        failures
            .Map(failure => failure.Step)
            .ShouldBe([
                HandleMessage<GrimoireRuntime>.CustomCommandsStep,
                HandleMessage<GrimoireRuntime>.XpStep,
            ]);
    }

    [Fact]
    public async Task AFailedModuleRead_RunsNoStep_AndFails()
    {
        this._env.Settings.Fails<ModuleStates>(new Unavailable("down"));

        (await this._env.Run(HandleMessage<GrimoireRuntime>.Run(Message(), NotBuiltIn)))
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();

        this.Entries.ShouldNotContain(entry =>
            entry.StartsWith("bridge", StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData(false, false, "kept")]
    [InlineData(true, false, "thread_locked")]
    [InlineData(false, true, "spam")]
    public async Task TheFateAndPoster_AreTagged(bool locked, bool spam, string fate)
    {
        if (locked)
            this.LockTheThread();
        if (spam)
            this._env.SpamTracker.Says(new SpamVerdict.Spam(70));

        await this._env.Run(
            Telemetry<GrimoireRuntime>.Span(
                Operation.Event("Probe", Guild),
                HandleMessage<GrimoireRuntime>.Run(Message(locked ? ThreadId : TextId), NotBuiltIn)
            )
        );

        var span = this._env.Telemetry.Single("event Probe");
        span.Tagged.Find(MessageTelemetry.MessageFateTag).ShouldBe(Some((object)fate));
        span.Tagged.Find(MessageTelemetry.MessagePoster).ShouldBe(Some((object)"member"));
    }
}

/// <summary>The pure parts: which messages each step sees, and what becomes of a message.</summary>
public sealed class MessageRulesTests
{
    private static readonly ModuleStates _everythingOn = new()
    {
        Moderation = true,
        AntiSpam = true,
        MessageLog = true,
        Commands = true,
        Leveling = true,
    };

    public static TheoryData<string, bool, bool, bool, bool, bool> Gates =>
        new()
        {
            { "member", true, true, true, true, true },
            { "bot", true, false, false, false, false },
            { "webhook", true, false, true, false, false },
            { "member system message", true, false, false, false, false },
        };

    private static MessageContext Message(
        Poster poster,
        MessageKind kind = MessageKind.Regular,
        bool inThread = false
    ) =>
        new(
            Guild,
            GuildName,
            TextId,
            inThread,
            new Dictionary<ChannelId, ChannelId?>(),
            new MessageId(1),
            kind,
            poster,
            new MessageFacts(new MessageId(1), At, 1, 0, 0, false, 0, 0),
            new MessageCopy(Target, At, "a", None, [])
        );

    [Theory]
    [MemberData(nameof(Gates))]
    public void EachStep_SeesItsMessages(
        string who,
        bool threadLock,
        bool spam,
        bool log,
        bool commands,
        bool xp
    )
    {
        var message = Message(
            who switch
            {
                "bot" => PosterOf(Target, true),
                "webhook" => new Poster.Webhook(),
                _ => PosterOf(Target),
            },
            who == "member system message" ? MessageKind.Other : MessageKind.Regular,
            true
        );

        MessageGates.ThreadLock(message, _everythingOn).ShouldBe(threadLock);
        MessageGates.SpamFilter(message, _everythingOn).ShouldBe(spam);
        MessageGates.MessageLog(message, _everythingOn).ShouldBe(log);
        MessageGates.CustomCommands(message, _everythingOn).ShouldBe(commands);
        MessageGates.Xp(message, _everythingOn).ShouldBe(xp);
    }

    [Fact]
    public void TheLock_LooksOnlyInThreads() =>
        MessageGates.ThreadLock(Message(PosterOf(Target)), _everythingOn).ShouldBeFalse();

    [Fact]
    public void EachStep_FollowsItsModule()
    {
        var message = Message(PosterOf(Target), inThread: true);
        var off = new ModuleStates();

        MessageGates.ThreadLock(message, off).ShouldBeFalse();
        MessageGates.SpamFilter(message, off).ShouldBeFalse();
        MessageGates.MessageLog(message, off).ShouldBeFalse();
        MessageGates.CustomCommands(message, off).ShouldBeFalse();
        MessageGates.Xp(message, off).ShouldBeFalse();
    }

    [Fact]
    public void TheLock_WinsOverSpam() =>
        MessageFate
            .Of(new ThreadLockVerdict.Remove(), new SpamCheck.Scored(new SpamVerdict.Spam(70)))
            .ShouldBeOfType<MessageFate.ThreadLocked>();

    [Fact]
    public void ASpamVerdict_IsSpam_WhenTheLockKeepsIt() =>
        MessageFate
            .Of(new ThreadLockVerdict.Exempt(), new SpamCheck.Scored(new SpamVerdict.Spam(70)))
            .ShouldBeOfType<MessageFate.Spam>();

    [Fact]
    public void FailedOrSkippedDecisions_KeepTheMessage()
    {
        MessageFate
            .Of(
                Fin.Fail<ThreadLockVerdict>(new Unavailable("down")),
                Fin.Fail<SpamCheck>(new Unavailable("down"))
            )
            .ShouldBeOfType<MessageFate.Kept>();
        MessageFate
            .Of(new ThreadLockVerdict.NotChecked(), new SpamCheck.NotChecked())
            .ShouldBeOfType<MessageFate.Kept>();
        MessageFate
            .Of(new ThreadLockVerdict.NotLocked(), new SpamCheck.Scored(new SpamVerdict.Clean()))
            .ShouldBeOfType<MessageFate.Kept>();
    }

    [Fact]
    public void ThePosterTags() =>
        new[]
        {
            PosterOf(Target).Tag,
            PosterOf(Target, true).Tag,
            new Poster.Webhook().Tag,
        }.ShouldBe(["member", "bot", "webhook"]);
}
