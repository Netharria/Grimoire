// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.ChannelLocks;
using Grimoire.Features.Shared.Messages;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Structs;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using Microsoft.Extensions.Logging;
using static Grimoire.UnitTests.Features.Moderation.Lock.LockFixture;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Lock;

/// <summary>
///     The lock details: telemetry tags and counts, the embeds' layout and wording, and the branches that only one
///     outcome takes.
/// </summary>
public sealed class LockDetailTests
{
    private static readonly DateTimeOffset _end = At.AddHours(1);
    private readonly TestEnv _env = Env();

    private Seq<GuildLogMessage> Logs => this._env.GuildLog.Sent;

    private Seq<(Counter Counter, Tags Tags)> Transitions(string transition) =>
        this._env.Telemetry.Counts.Filter(count =>
            count.Counter == Counter.LockTransitions
            && count.Tags.Find(LockTelemetry.LockTransition) == Some((object)transition)
        );

    private Task<Fin<Unit>> Process(ChannelLock channelLock, DateTimeOffset now) =>
        this._env.Run(
            Telemetry<GrimoireRuntime>.Span(
                Operation.Event("probe", None),
                LockProcessing<GrimoireRuntime>.Process(channelLock, now)
            )
        );

    /// <summary>Runs inside a probe span, which is where tags and span events land.</summary>
    private Task<Fin<A>> Probed<A>(Eff<CommandRuntime, A> effect)
        where A : notnull =>
        this._env.Run(Telemetry<CommandRuntime>.Span(Operation.Event("probe", None), effect));

    private Option<object> RootTag(string name) =>
        this._env.Telemetry.Spans.Last().Tagged.Find(name);

    [Fact]
    public void TheTags_AreBounded()
    {
        LockTelemetry.KindOf(LockTarget.Of(ThreadChannel).ShouldSucceed()).ShouldBe("thread");
        LockTelemetry.KindOf(LockTarget.Of(Text).ShouldSucceed()).ShouldBe("channel");
        LockTelemetry.Of(new LockApplication.Applied(At)).ShouldBe("applied");
        LockTelemetry.Of(LockApplication.Queued.Of(FakeDiscord.Outage())).ShouldBe("queued");
        LockTelemetry.Of(new LockApplication.ChannelGone()).ShouldBe("channel_gone");
        (
            LockTelemetry.ViaCommand,
            LockTelemetry.ViaProcessor,
            LockTelemetry.Channel,
            LockTelemetry.Thread
        ).ShouldBe(("command", "processor", "channel", "thread"));
    }

    [Fact]
    public async Task ACommandsLock_TagsTheRootSpan_AndCountsTheActivation()
    {
        var request = LockRequest
            .Validate(
                Slash("lock"),
                new LockInput(CallWith(AdminBot), new TargetInput.Known(Text), "2h", null)
            )
            .ShouldSucceed();

        await this.Probed(LockChannel<CommandRuntime>.Run(request)).ShouldSucceed();

        this.RootTag(LockTelemetry.LockApplicationTag).ShouldBe(Some((object)"applied"));
        this.RootTag(LockTelemetry.LockKind).ShouldBe(Some((object)"channel"));
        var activated = this.Transitions("activated").ShouldHaveSingleItem();
        activated.Tags.Find(LockTelemetry.LockVia).ShouldBe(Some((object)"command"));
        activated.Tags.Find(LockTelemetry.LockKind).ShouldBe(Some((object)"channel"));
    }

    [Fact]
    public async Task AQueuedLock_CountsNoActivation()
    {
        this._env.Discord.Fails("Discord.SetOverwrite", FakeDiscord.Outage());
        var request = LockRequest
            .Validate(
                Slash("lock"),
                new LockInput(CallWith(AdminBot), new TargetInput.Known(Text), "2h", null)
            )
            .ShouldSucceed();

        await this.Probed(LockChannel<CommandRuntime>.Run(request)).ShouldSucceed();

        this.Transitions("activated").ShouldBeEmpty();
        this.RootTag(LockTelemetry.LockApplicationTag).ShouldBe(Some((object)"queued"));
    }

    /// <summary>A re-lock of an Active lock has nothing to activate: no update is sent.</summary>
    [Fact]
    public async Task SettingAnActiveLock_SendsNoActivate()
    {
        var application = await this
            ._env.Run(
                LockActions<GrimoireRuntime>.Set(
                    AChannelLock(new ItemState.Active(At), _end),
                    TextSet,
                    Overwrite.None,
                    "reason"
                )
            )
            .ShouldSucceed();

        application.ShouldBeOfType<LockApplication.Applied>().Activated.ShouldBeTrue();
        this._env.Journal.Entries.ShouldNotContain($"db {LockSql.ChannelActivateName}");
    }

    [Fact]
    public async Task AFailedActivate_IsApplied_ButNotActivated_AndLogsAWarning()
    {
        this._env.Database.Fails(LockSql.ChannelActivateName, FakeDiscord.Outage());

        var application = await this
            ._env.Run(
                LockActions<GrimoireRuntime>.Set(
                    AChannelLock(new ItemState.Pending(), _end),
                    TextSet,
                    Overwrite.None,
                    "reason"
                )
            )
            .ShouldSucceed();

        application.ShouldBeOfType<LockApplication.Applied>().Activated.ShouldBeFalse();
        var warning = this._env.Log.Entries.ShouldHaveSingleItem();
        (warning.Category, warning.Level).ShouldBe(("Grimoire.Moderation.Lock", LogLevel.Warning));
        warning.Template.ShouldBe(
            "Locked channel {ChannelId} in guild {GuildId}, but could not mark its lock Active: {Reason}"
        );
    }

    [Fact]
    public async Task ApplyingALockOnAThread_EndsIt() =>
        (
            await this
                ._env.Run(
                    LockActions<GrimoireRuntime>.Apply(
                        AChannelLock(new ItemState.Pending(), _end, channel: ThreadId),
                        "reason"
                    )
                )
                .ShouldSucceed()
        ).ShouldBeOfType<LockApplication.ChannelGone>();

    [Fact]
    public async Task ApplyingALockOnAChannelThatCantBeLocked_EndsIt() =>
        (
            await this
                ._env.Run(
                    LockActions<GrimoireRuntime>.Apply(
                        AChannelLock(new ItemState.Pending(), _end, channel: NewsId),
                        "reason"
                    )
                )
                .ShouldSucceed()
        ).ShouldBeOfType<LockApplication.ChannelGone>();

    [Fact]
    public async Task TheProcessorsApply_UsesItsAuditReason_AndCountsTheActivation()
    {
        await this.Process(AChannelLock(new ItemState.Pending(), _end), At.AddMinutes(1))
            .ShouldSucceed();

        this._env.Discord.OverwriteChanges.ShouldHaveSingleItem().Reason.ShouldBe("Lock applied");
        this.Transitions("activated")
            .ShouldHaveSingleItem()
            .Tags.Find(LockTelemetry.LockVia)
            .ShouldBe(Some((object)"processor"));
    }

    [Fact]
    public async Task AnApplyWhoseActivateFailed_CountsNoActivation()
    {
        this._env.Database.Fails(LockSql.ChannelActivateName, FakeDiscord.Outage());

        await this.Process(AChannelLock(new ItemState.Pending(), _end), At.AddMinutes(1))
            .ShouldSucceed();

        this.Transitions("activated").ShouldBeEmpty();
    }

    [Fact]
    public async Task ADefectAtApply_IsStored_ThenFailsTheItem_WithNoGuildIssue()
    {
        this._env.Discord.Fails("Discord.SetOverwrite", Error.New("boom"));

        (
            await this.Process(
                AChannelLock(new ItemState.Pending(), _end, attempts: 1),
                At.AddMinutes(1)
            )
        ).ShouldFail();

        var failed = this._env.Database.Calls.Single(call =>
            call.Name == LockSql.ChannelFailedName
        );
        Value(failed.Parameters!, "Failure").ShouldBe(nameof(ItemFailure.Defect));
        this._env.GuildIssues.Reported.ShouldBeEmpty();
        var failedEvent = this
            ._env.Telemetry.Spans.SelectMany(span => span.Events)
            .Single(e => e.Name == ModerationTelemetry.OutboxFailedEvent)
            .Tags;
        (
            failedEvent.Find(TelemetryNames.Attempt),
            failedEvent.Find(ModerationTelemetry.OutboxFailure)
        ).ShouldBe((Some((object)"2"), Some((object)"Defect")));
    }

    [Fact]
    public async Task ADefectAtRestore_IsStored_ThenFailsTheItem_WithNoGuildIssue()
    {
        this._env.Discord.HasOverwrite(TextId, Everyone(DiscordPermissions.None, TextSet));
        this._env.Discord.Fails("Discord.SetOverwrite", Error.New("boom"));

        (
            await this.Process(AChannelLock(new ItemState.Active(At), _end, 1L << 11), _end)
        ).ShouldFail();

        Value(
                this
                    ._env.Database.Calls.Single(call => call.Name == LockSql.ChannelFailedName)
                    .Parameters!,
                "Failure"
            )
            .ShouldBe(nameof(ItemFailure.Defect));
        this._env.GuildIssues.Reported.ShouldBeEmpty();
    }

    [Fact]
    public async Task ADefectsGiveUp_IsCountedGaveUp_AndStillFails()
    {
        this._env.Discord.HasOverwrite(TextId, Everyone(DiscordPermissions.None, TextSet));
        this._env.Discord.Fails("Discord.SetOverwrite", Error.New("boom"));

        (
            await this.Process(
                AChannelLock(new ItemState.Active(At), _end, 1L << 11, attempts: 3),
                _end
            )
        ).ShouldFail();

        this.Transitions("gave_up").ShouldHaveSingleItem();
        this.Transitions("expired").ShouldBeEmpty();
        var log = this.Logs.ShouldHaveSingleItem().Message.Embeds[0];
        (log.Author!.Name, log.Description, log.Color!.Value.Value).ShouldBe(
            (
                "Lock ended",
                LockProcessing.GaveUpLog(TextId, ItemFailure.Defect),
                GrimoireColor.Red.Value
            )
        );
    }

    [Fact]
    public async Task AGiveUpThatLostARace_PostsNothing()
    {
        this._env.Discord.HasOverwrite(TextId, Everyone(DiscordPermissions.None, TextSet));
        this._env.Discord.Fails(
            "Discord.SetOverwrite",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );
        this._env.Database.Affects(LockSql.ChannelExpireName, 0);

        await this.Process(
                AChannelLock(new ItemState.Active(At), _end, 1L << 11, attempts: 3),
                _end
            )
            .ShouldSucceed();

        this.Logs.ShouldBeEmpty();
        this.Transitions("gave_up").ShouldBeEmpty();
    }

    [Fact]
    public async Task ANormalExpiry_IsCountedExpired_ByTheProcessor()
    {
        await this.Process(AChannelLock(new ItemState.Active(At), _end), _end).ShouldSucceed();

        var expired = this.Transitions("expired").ShouldHaveSingleItem();
        expired.Tags.Find(LockTelemetry.LockVia).ShouldBe(Some((object)"processor"));
        expired.Tags.Find(LockTelemetry.LockKind).ShouldBe(Some((object)"channel"));
    }

    [Fact]
    public async Task ADeletedChannelsExpiry_IsCountedExpired_NotGaveUp()
    {
        await this.Process(
                AChannelLock(new ItemState.Active(At), _end, channel: new ChannelId(9)),
                _end
            )
            .ShouldSucceed();

        this.Transitions("expired").ShouldHaveSingleItem();
        this.Transitions("gave_up").ShouldBeEmpty();
    }

    [Fact]
    public async Task ARaceWithTheSameLock_DoesntReapply()
    {
        this._env.Database.Affects(LockSql.ChannelExpireName, 0);
        var same = AChannelLock(new ItemState.Active(At), _end);
        this._env.Database.Returns(LockSql.ChannelInForceName, RecordOf(same));

        await this.Process(same, _end).ShouldSucceed();

        this._env.Discord.OverwriteChanges.ShouldBeEmpty();
        this.Transitions("expired").ShouldBeEmpty();
    }

    [Fact]
    public async Task AReapply_UsesTheApplyReason()
    {
        this._env.Discord.HasOverwrite(TextId, Everyone(DiscordPermissions.None, TextSet));
        this._env.Database.Affects(LockSql.ChannelExpireName, 0);
        var newer = AChannelLock(new ItemState.Active(At.AddMinutes(30)), _end.AddHours(1)) with
        {
            SetAt = At.AddMinutes(30),
        };
        this._env.Database.Returns(LockSql.ChannelInForceName, RecordOf(newer));

        await this.Process(AChannelLock(new ItemState.Active(At), _end), _end).ShouldSucceed();

        this._env.Discord.OverwriteChanges.Map(change => change.Reason)
            .ShouldBe([LockActions<GrimoireRuntime>.ExpiredReason, "Lock applied"]);
    }

    [Fact]
    public async Task AThreadExpiry_RecordsNoFailure_AndCountsTheThreadKind()
    {
        this._env.ThreadLocks.Has(Guild, (ThreadId, _end));

        await this
            ._env.Run(LockProcessing<GrimoireRuntime>.Expire(AThreadLock(_end), _end))
            .ShouldSucceed();

        Value(
                this
                    ._env.Database.Calls.Single(call => call.Name == LockSql.ThreadExpireName)
                    .Parameters!,
                "GaveUp"
            )
            .ShouldBeNull();
        this.Transitions("expired")
            .ShouldHaveSingleItem()
            .Tags.Find(LockTelemetry.LockKind)
            .ShouldBe(Some((object)"thread"));
    }

    [Fact]
    public async Task AThreadExpiryThatLostARace_IsQuiet()
    {
        this._env.Database.Affects(LockSql.ThreadExpireName, 0);

        await this
            ._env.Run(LockProcessing<GrimoireRuntime>.Expire(AThreadLock(_end), _end))
            .ShouldSucceed();

        this.Transitions("expired").ShouldBeEmpty();
        this._env.Discord.Sent.ShouldBeEmpty();
        this.Logs.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnUnlockInForce_DoesntReadTheLatestLock_AndCountsTheRemoval()
    {
        this._env.Database.Returns(
            LockSql.ChannelInForceName,
            RecordOf(AChannelLock(new ItemState.Active(At), _end))
        );
        var request = UnlockRequest
            .Validate(
                Slash("unlock"),
                new UnlockInput(CallWith(AdminBot), new TargetInput.Known(Text), null)
            )
            .ShouldSucceed();

        await this._env.Run(UnlockChannel<CommandRuntime>.Run(request)).ShouldSucceed();

        this._env.Journal.Entries.ShouldNotContain($"db {LockSql.ChannelLatestName}");
        var removed = this.Transitions("removed").ShouldHaveSingleItem();
        removed.Tags.Find(LockTelemetry.LockVia).ShouldBe(Some((object)"command"));
    }

    [Fact]
    public async Task AReactionsRemoval_IsCountedAsAReaction()
    {
        this._env.Discord.Has(Member(Target, 5, true));
        this._env.ThreadLocks.Has(Guild, (ThreadId, At.AddDays(30)));

        await this
            ._env.Run(
                ThreadLockEnforcement<GrimoireRuntime>.Reaction(
                    Guild,
                    ThreadId,
                    new MessageId(1),
                    ReactionEmoji.Standard.Create("👍").ShouldSucceed(),
                    PosterOf(Target, true)
                )
            )
            .ShouldSucceed();

        var count = this._env.Telemetry.Counts.Single(entry =>
            entry.Counter == Counter.ThreadLockEnforced
        );
        count.Tags.Find(LockTelemetry.ThreadLockWhat).ShouldBe(Some((object)"reaction"));
        count.Tags.Find(LockTelemetry.ThreadLockAuthor).ShouldBe(Some((object)"bot"));
    }

    [Fact]
    public async Task AMessagesDeletion_IsCountedAsAMessage()
    {
        this._env.Discord.Has(Member(Target, 5));
        this._env.ThreadLocks.Has(Guild, (ThreadId, At.AddDays(30)));

        await this
            ._env.Run(
                ThreadLockEnforcement<GrimoireRuntime>.Remove(
                    Guild,
                    ThreadId,
                    new MessageId(1),
                    new Poster.Webhook()
                )
            )
            .ShouldSucceed();

        this._env.Telemetry.Counts.Single(entry => entry.Counter == Counter.ThreadLockEnforced)
            .Tags.Find(LockTelemetry.ThreadLockWhat)
            .ShouldBe(Some((object)"message"));
    }

    [Fact]
    public async Task AnOutageAtTheDelete_FailsTheHandler_WithNoGuildIssue()
    {
        this._env.ThreadLocks.Has(Guild, (ThreadId, At.AddDays(30)));
        this._env.Discord.Fails("Discord.DeleteMessage", FakeDiscord.Outage());

        (
            await this._env.Run(
                ThreadLockEnforcement<GrimoireRuntime>.Remove(
                    Guild,
                    ThreadId,
                    new MessageId(1),
                    new Poster.Webhook()
                )
            )
        )
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();

        this._env.GuildIssues.Reported.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheHandoff_NamesTheThreadLock()
    {
        this._env.ThreadLocks.Has(Guild, (ThreadId, At.AddDays(30)));

        await this
            ._env.Run(
                ThreadLockEnforcement<GrimoireRuntime>.Remove(
                    Guild,
                    ThreadId,
                    new MessageId(1),
                    new Poster.Webhook()
                )
            )
            .ShouldSucceed();

        this._env.BotDeletions.Take(new MessageId(1))
            .Run()
            .ShouldBe(Some<BotDeletion>(new BotDeletion.ThreadLocked()));
    }

    [Fact]
    public void TheLockEmbed_PutsChannelModeratorAndLengthOnOneRow()
    {
        var request = LockRequest
            .Validate(
                Slash("lock"),
                new LockInput(CallWith(AdminBot), new TargetInput.Known(Text), "2h", "raid")
            )
            .ShouldSucceed();

        var embed = LockChannel.Locked(
            request,
            LockTarget.Of(Text).ShouldSucceed(),
            new LockApplication.Applied(At)
        );

        embed.Author!.Name.ShouldBe("Lock");
        embed
            .Fields!.Select(field => (field.Name, field.Inline))
            .ShouldBe([
                ("Channel", true),
                ("Moderator", true),
                ("Length", true),
                ("Reason", false),
            ]);
        Field(embed, "Moderator").ShouldBe($"<@{Moderator.Value}>");
        (embed.Color!.Value.Value, embed.Timestamp).ShouldBe(
            (GrimoireColor.Purple.Value, (DateTimeOffset?)At)
        );
    }

    [Fact]
    public void TheUnlockEmbed_PutsChannelAndModeratorOnOneRow()
    {
        var embed = UnlockChannel.Unlocked(
            TextId,
            new ModeratorId(Moderator.Value),
            ModerationReason.FromDatabase("all clear"),
            At
        );

        embed.Author!.Name.ShouldBe("Unlock");
        embed
            .Fields!.Select(field => (field.Name, field.Value, field.Inline))
            .ShouldBe([
                ("Channel", $"<#{TextId.Value}>", true),
                ("Moderator", $"<@{Moderator.Value}>", true),
                ("Reason", "all clear", false),
            ]);
        (embed.Color!.Value.Value, embed.Timestamp).ShouldBe(
            (GrimoireColor.Purple.Value, (DateTimeOffset?)At)
        );
        UnlockChannel
            .Unlocked(TextId, new ModeratorId(Moderator.Value), None, At)
            .Fields!.Count.ShouldBe(2);
    }

    [Theory]
    [InlineData(ItemFailure.Refused, "I'm not allowed to (Manage Roles in that channel)")]
    [InlineData(ItemFailure.Defect, "something went wrong")]
    [InlineData(ItemFailure.TargetGone, "the channel no longer exists")]
    [InlineData(ItemFailure.RoleGone, "something went wrong")]
    public void TheGiveUpLog_SaysWhy_AndWhatToDo(ItemFailure failure, string why) =>
        LockProcessing
            .GaveUpLog(TextId, failure)
            .ShouldBe(
                $"Lock on <#{TextId.Value}> ended, but I couldn't restore its permissions: {why}. "
                    + "Run `/Unlock` on it once I have **Manage Roles** there."
            );

    [Fact]
    public void TheLogLines_NameTheChannel()
    {
        LockProcessing.ExpiredLog(TextId).ShouldBe($"Lock on <#{TextId.Value}> has expired.");
        LockProcessing
            .NowInForceLog(TextId)
            .ShouldBe($"Lock on <#{TextId.Value}> is now in force.");
        LockProcessing
            .EndedUnappliedLog(TextId)
            .ShouldBe($"Lock on <#{TextId.Value}> ended before it could be applied.");
    }

    /// <summary>A bit at 63 or above can't be a lock bit and doesn't fit a bigint: it's left out.</summary>
    [Fact]
    public void ToBits_LeavesOutBitsThatDontFit() =>
        LockRules
            .ToBits(new DiscordPermissions((DiscordPermission)63) | DiscordPermission.SendMessages)
            .ShouldBe(1L << 11);

    [Fact]
    public void TheIndex_ForgetsNothingAtTheExactEnd_ButStopsEnforcing() =>
        GuildThreadLocks
            .Enforces(
                Some(GuildThreadLocks.Load(None, [(ThreadId, At)])),
                ThreadId,
                At.AddTicks(-1)
            )
            .ShouldBe(Some(true));

    [Fact]
    public void AnEntryJustUnderAMinuteOld_IsStillTaken()
    {
        var clock = new ManualTime(At);
        var handoff = new LiveBotDeletionIO(clock);
        handoff.Expect([new MessageId(1)], new BotDeletion.ThreadLocked()).Run();

        clock.Now = At + LiveBotDeletionIO.MaxAge - TimeSpan.FromTicks(1);

        handoff
            .Take(new MessageId(1))
            .Run()
            .ShouldBe(Some<BotDeletion>(new BotDeletion.ThreadLocked()));
    }

    /// <summary>An old entry is pruned by the next Expect: failed deletes don't grow the map.</summary>
    [Fact]
    public void AnOldEntry_IsPrunedByTheNextExpect()
    {
        var clock = new ManualTime(At);
        var handoff = new LiveBotDeletionIO(clock);
        handoff.Expect([new MessageId(1)], new BotDeletion.ThreadLocked()).Run();
        clock.Now = At + LiveBotDeletionIO.MaxAge;
        handoff.Expect([new MessageId(2)], new BotDeletion.ThreadLocked()).Run();

        clock.Now = At;
        handoff.Take(new MessageId(1)).Run().ShouldBe(None);
    }

    [Fact]
    public void AFreshEntry_SurvivesTheNextExpectsPruning()
    {
        var clock = new ManualTime(At);
        var handoff = new LiveBotDeletionIO(clock);
        handoff.Expect([new MessageId(1)], new BotDeletion.ThreadLocked()).Run();
        clock.Now = At.AddSeconds(10);
        handoff.Expect([new MessageId(2)], new BotDeletion.ThreadLocked()).Run();

        handoff
            .Take(new MessageId(1))
            .Run()
            .ShouldBe(Some<BotDeletion>(new BotDeletion.ThreadLocked()));
    }

    /// <summary>The record returns the lock as stored: Pending, leased for 30 seconds, with the replaced lock's bits.</summary>
    [Fact]
    public async Task TheRecordedLock_IsLeased_AndCarriesTheReplacedBits()
    {
        this._env.Database.Returns(
            LockSql.ChannelReplaceName,
            new LockSql.CapturedRecord(2048, 64)
        );
        var order = new LockOrder(
            Guild,
            TextId,
            new ModeratorId(Moderator.Value),
            At,
            TwoHours,
            ModerationReason.FromDatabase("raid")
        );

        var recorded = await this
            ._env.Run(
                LockActions<GrimoireRuntime>.Record(
                    new NewChannelLock(
                        order,
                        new PreviouslyAllowedPermissions(1),
                        new PreviouslyDeniedPermissions(1)
                    )
                )
            )
            .ShouldSucceed();

        recorded.Retry.NextAttempt.ShouldBe(Some(At + OutboxSchedule.Lease));
        (recorded.PreviouslyAllowed.Permissions, recorded.PreviouslyDenied.Permissions).ShouldBe(
            (2048L, 64L)
        );
        (recorded.State, recorded.EndTime, recorded.Reason).ShouldBe(
            (new ItemState.Pending(), At.AddHours(2), ModerationReason.FromDatabase("raid"))
        );
    }

    [Fact]
    public async Task TheRecordedThreadLock_IsActive_AndIndexed()
    {
        var order = new LockOrder(
            Guild,
            ThreadId,
            new ModeratorId(Moderator.Value),
            At,
            TwoHours,
            None
        );

        var recorded = await this
            ._env.Run(LockActions<GrimoireRuntime>.Record(new NewThreadLock(order)))
            .ShouldSucceed();

        (recorded.State, recorded.EndTime).ShouldBe((new ItemState.Active(At), At.AddHours(2)));
        this._env.ThreadLocks.Has(Guild).Says(Guild, ThreadId, At).ShouldBe(Some(true));
    }

    private static ReactionKey ReactionOf(ulong message) =>
        new(
            new GuildId(1),
            new ChannelId(2),
            new MessageId(message),
            new UserId(3),
            ReactionEmoji.Standard.Create("👍").ShouldSucceed()
        );

    [Fact]
    public void AnExpectedReaction_IsTakenOnce()
    {
        var handoff = new LiveBotDeletionIO(new ManualTime(At));
        handoff.ExpectReaction(ReactionOf(1)).Run();

        handoff.TakeReaction(ReactionOf(1)).Run().ShouldBeTrue();
        handoff.TakeReaction(ReactionOf(1)).Run().ShouldBeFalse();
    }

    [Fact]
    public void AnExpectedReaction_ExpiresAfterAMinute()
    {
        var clock = new ManualTime(At);
        var handoff = new LiveBotDeletionIO(clock);
        handoff.ExpectReaction(ReactionOf(1)).Run();
        handoff.ExpectReaction(ReactionOf(2)).Run();

        clock.Now = At + LiveBotDeletionIO.MaxAge - TimeSpan.FromTicks(1);
        handoff.TakeReaction(ReactionOf(1)).Run().ShouldBeTrue();
        clock.Now = At + LiveBotDeletionIO.MaxAge;
        handoff.TakeReaction(ReactionOf(2)).Run().ShouldBeFalse();
    }

    [Fact]
    public void AMessageAndAReaction_DoNotTakeEachOther()
    {
        var handoff = new LiveBotDeletionIO(new ManualTime(At));
        handoff.Expect([new MessageId(1)], new BotDeletion.ThreadLocked()).Run();
        handoff.ExpectReaction(ReactionOf(1)).Run();

        handoff.TakeReaction(ReactionOf(1)).Run().ShouldBeTrue();
        handoff
            .Take(new MessageId(1))
            .Run()
            .ShouldBe(Some<BotDeletion>(new BotDeletion.ThreadLocked()));
    }

    private sealed class ManualTime(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => this.Now;
    }
}
