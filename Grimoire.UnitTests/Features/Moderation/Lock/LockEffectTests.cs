// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Features.Shared.Messages;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Lock.LockFixture;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Lock;

/// <summary><c>/Lock</c>'s act step against the fake runtime.</summary>
public sealed class LockChannelTests
{
    private readonly TestEnv _env = Env();

    private Task<Fin<Reply>> Lock(
        TargetInput? target = null,
        MemberSnapshot? bot = null,
        string reason = "raid"
    )
    {
        var request = LockRequest
            .Validate(
                Slash("lock"),
                new LockInput(
                    CallWith(bot ?? AdminBot),
                    target ?? new TargetInput.Known(Text),
                    "2h",
                    reason
                )
            )
            .ShouldSucceed();
        return this._env.Run(LockChannel<CommandRuntime>.Run(request));
    }

    [Fact]
    public async Task AChannel_IsRecordedFirst_ThenLocked_ThenActivated()
    {
        this._env.Discord.HasOverwrite(
            TextId,
            Everyone(
                new DiscordPermissions(DiscordPermission.SendMessages),
                new DiscordPermissions(DiscordPermission.AttachFiles)
            )
        );

        var reply = await this.Lock().ShouldSucceed();

        this._env.Journal.Entries.ShouldBe([
            PermissionsIn,
            PermissionsIn,
            PermissionsIn,
            GetOverwrites,
            "begin",
            $"db {LockSql.ChannelReplaceName}",
            $"db {LockSql.ChannelInsertName}",
            "commit",
            SetOverwrite,
            $"db {LockSql.ChannelActivateName}",
        ]);
        this._env.Discord.EveryoneOverwrite(Guild, TextId)
            .ShouldBe(
                new Overwrite(DiscordPermissions.None, TextSet | DiscordPermission.AttachFiles)
            );
        this._env.Discord.OverwriteChanges.ShouldHaveSingleItem()
            .Reason.ShouldBe("Locked by mod: raid");
        var insert = this._env.Database.Calls.Single(call =>
            call.Name == LockSql.ChannelInsertName
        );
        Value(insert.Parameters!, "Allowed").ShouldBe(1L << 11);
        Value(insert.Parameters!, "LeasedUntil").ShouldBe(At + OutboxSchedule.Lease);
        (
            Field(reply.Embed, "Channel"),
            Field(reply.Embed, "Length"),
            Field(reply.Embed, "Reason")
        ).ShouldBe(($"<#{TextId.Value}>", "2 Hours", "raid"));
        FieldNames(reply.Embed).ShouldNotContain("Status");
        reply.Log.ShouldBeSome().Type.ShouldBe(GuildLogType.Moderation);
        this._env.Telemetry.Counts.ShouldContain(count => count.Counter == Counter.LockTransitions);
        this._env.Telemetry.Counts.ShouldContain(count =>
            count.Counter == Counter.ModerationActions
        );
    }

    /// <summary>A locked channel is already locked: the record carries the bits, and nothing is sent.</summary>
    [Fact]
    public async Task AnAlreadyLockedChannel_SendsNoOverwrite()
    {
        this._env.Discord.HasOverwrite(TextId, Everyone(DiscordPermissions.None, TextSet));

        await this.Lock().ShouldSucceed();

        this._env.Journal.Entries.ShouldNotContain(SetOverwrite);
        this._env.Journal.Entries.ShouldContain($"db {LockSql.ChannelActivateName}");
    }

    [Fact]
    public async Task AThread_IsRecordedActive_AndIndexed_WithNoDiscordWrite()
    {
        var reply = await this.Lock(new TargetInput.Known(ThreadChannel)).ShouldSucceed();

        this._env.Journal.Entries.ShouldBe([
            PermissionsIn,
            PermissionsIn,
            "begin",
            $"db {LockSql.ThreadReplaceName}",
            $"db {LockSql.ThreadInsertName}",
            "commit",
            "index Add",
        ]);
        this._env.ThreadLocks.Says(Guild, ThreadId, At)
            .ShouldBe(None, "the index loads the guild on its first ask");
        Field(reply.Embed, "Channel").ShouldBe($"<#{ThreadId.Value}>");
    }

    [Fact]
    public async Task AModeratorWithoutManageMessagesThere_IsRefused_BeforeAnything()
    {
        this._env.Discord.HasPermissions(TextId, Moderator, DiscordPermissions.None);

        (await this.Lock().ShouldFail())
            .ShouldBeOfType<Forbidden>()
            .Message.ShouldBe(
                $"You need **Manage Messages** in <#{TextId.Value}> to lock or unlock it."
            );
        this._env.Journal.Entries.ShouldBe([PermissionsIn]);
    }

    /// <summary>A voice channel without Connect for the bot is refused before anything is recorded.</summary>
    [Fact]
    public async Task ABotThatCantDenyTheSet_IsRefused_BeforeAnythingIsRecorded()
    {
        var bot = TheBot with
        {
            Permissions =
                TextSet
                | DiscordPermission.Speak
                | DiscordPermission.ViewChannel
                | DiscordPermission.ManageRoles,
        };
        this._env.Discord.Has(bot);
        this._env.Discord.HasPermissions(VoiceId, BotId, bot.Permissions);

        var error = await this.Lock(new TargetInput.Known(Voice), bot).ShouldFail();

        error.ShouldBeOfType<Forbidden>().Refusal.ShouldBeSome().Permission.ShouldBe("Connect");
        this._env.Journal.Entries.ShouldNotContain("begin");
    }

    [Fact]
    public async Task ABotAPersonGaveAManageRolesOverwrite_MayDenyWhatItLacks()
    {
        var bot = TheBot with
        {
            Permissions = new DiscordPermissions(
                DiscordPermission.ViewChannel,
                DiscordPermission.ManageRoles
            ),
        };
        this._env.Discord.Has(bot);
        this._env.Discord.HasPermissions(
            VoiceId,
            BotId,
            bot.Permissions | DiscordPermission.Connect
        );
        this._env.Discord.HasOverwrite(
            VoiceId,
            new OverwriteSnapshot(
                new OverwriteTarget.Member(BotId),
                new Overwrite(
                    BotOverwrite.Allows | DiscordPermission.ManageRoles | DiscordPermission.Connect,
                    DiscordPermissions.None
                )
            )
        );

        await this.Lock(new TargetInput.Known(Voice), bot).ShouldSucceed();

        this._env.Discord.EveryoneOverwrite(Guild, VoiceId).Denied.ShouldBe(VoiceSet);
    }

    [Fact]
    public async Task ATextIdOfAnotherServersChannel_IsNotFound()
    {
        this._env.Discord.Has(Text with { Id = new ChannelId(999), Guild = Some(new GuildId(77)) });

        (await this.Lock(new TargetInput.ById(new ChannelId(999))).ShouldFail())
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe("I can't find <#999> in this server.");
        (
            await this.Lock(new TargetInput.ById(new ChannelId(998))).ShouldFail()
        ).ShouldBeOfType<NotFound>();
    }

    [Fact]
    public async Task ATextIdOfTheWrongKind_IsInvalid() =>
        (await this.Lock(new TargetInput.ById(NewsId)).ShouldFail())
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("I can't lock announcement channels.");

    [Fact]
    public async Task ATextIdOfAChannelHere_IsLocked() =>
        Field((await this.Lock(new TargetInput.ById(VoiceId)).ShouldSucceed()).Embed, "Channel")
            .ShouldBe($"<#{VoiceId.Value}>");

    [Fact]
    public async Task AFailedRecord_ChangesNothing()
    {
        this._env.Database.Fails(LockSql.ChannelInsertName, FakeDiscord.Outage());

        (await this.Lock().ShouldFail()).ShouldBeOfType<Unavailable>();
        this._env.Journal.Entries.ShouldContain("rollback");
        this._env.Journal.Entries.ShouldNotContain(SetOverwrite);
    }

    [Theory]
    [InlineData(
        "forbidden",
        "Queued: I'm not allowed to change this channel's permissions. I'll keep trying until the lock ends."
    )]
    [InlineData("outage", "Queued: Discord didn't answer. I'll keep trying until the lock ends.")]
    public async Task ARefusedOrFailedOverwrite_IsQueued(string kind, string status)
    {
        this._env.Discord.Fails(
            "Discord.SetOverwrite",
            kind == "forbidden"
                ? FakeDiscord.MissingPermission(Guild, "Manage Roles")
                : FakeDiscord.Outage()
        );

        var reply = await this.Lock().ShouldSucceed();

        Field(reply.Embed, "Status").ShouldBe(status);
        this._env.Journal.Entries.ShouldNotContain($"db {LockSql.ChannelActivateName}");
    }

    /// <summary>The channel deleted between the checks and the overwrite: the lock ends at once.</summary>
    [Fact]
    public async Task AChannelDeletedJustBefore_EndsTheLock()
    {
        this._env.Discord.Fails(
            "Discord.SetOverwrite",
            new NotFound("That channel no longer exists.")
        );

        var reply = await this.Lock().ShouldSucceed();

        Field(reply.Embed, "Status")
            .ShouldBe("The channel no longer exists, so the lock has ended.");
        var expire = this._env.Database.Calls.Single(call =>
            call.Name == LockSql.ChannelExpireName
        );
        Value(expire.Parameters!, "GaveUp").ShouldBe(nameof(ItemFailure.TargetGone));
    }

    [Fact]
    public async Task AFailedActivate_AfterTheOverwrite_StillReportsTheLock()
    {
        this._env.Database.Fails(LockSql.ChannelActivateName, FakeDiscord.Outage());

        var reply = await this.Lock().ShouldSucceed();

        FieldNames(reply.Embed).ShouldNotContain("Status");
        this._env.Log.Entries.ShouldContain(entry =>
            entry.Template.Contains("could not mark its lock Active")
        );
    }
}

/// <summary><c>/Unlock</c>'s act step.</summary>
public sealed class UnlockChannelTests
{
    private readonly TestEnv _env = Env();

    private Task<Fin<Reply>> Unlock(TargetInput? target = null, string? reason = null)
    {
        var request = UnlockRequest
            .Validate(
                Slash("unlock"),
                new UnlockInput(CallWith(AdminBot), target ?? new TargetInput.Known(Text), reason)
            )
            .ShouldSucceed();
        return this._env.Run(UnlockChannel<CommandRuntime>.Run(request));
    }

    [Fact]
    public async Task AChannelNotLocked_IsNotFound()
    {
        var error = await this.Unlock().ShouldFail();

        error.ShouldBeOfType<NotFound>().Message.ShouldBe($"<#{TextId.Value}> is not locked.");
    }

    [Fact]
    public async Task ALockedChannel_IsRestoredBeforeItsRecordIsRemoved()
    {
        var channelLock = AChannelLock(new ItemState.Active(At), At.AddHours(1), 1L << 11);
        this._env.Database.Returns(LockSql.ChannelInForceName, RecordOf(channelLock));
        this._env.Discord.HasOverwrite(TextId, Everyone(DiscordPermissions.None, TextSet));

        var reply = await this.Unlock(reason: "all clear").ShouldSucceed();

        var entries = this._env.Journal.Entries.ToList();
        entries
            .IndexOf(SetOverwrite)
            .ShouldBeLessThan(entries.IndexOf($"db {LockSql.ChannelRemoveName}"));
        this._env.Discord.EveryoneOverwrite(Guild, TextId)
            .ShouldBe(
                new Overwrite(
                    new DiscordPermissions(DiscordPermission.SendMessages),
                    DiscordPermissions.None
                )
            );
        this._env.Discord.OverwriteChanges.ShouldHaveSingleItem()
            .Reason.ShouldBe("Unlocked by mod: all clear");
        Value(
                this
                    ._env.Database.Calls.Single(call => call.Name == LockSql.ChannelRemoveName)
                    .Parameters!,
                "Reason"
            )
            .ShouldBe("all clear");
        Field(reply.Embed, "Reason").ShouldBe("all clear");
    }

    /// <summary>A refused restore leaves the lock in force, to run again.</summary>
    [Fact]
    public async Task ARefusedRestore_LeavesTheRecord()
    {
        this._env.Database.Returns(
            LockSql.ChannelInForceName,
            RecordOf(AChannelLock(new ItemState.Active(At), At.AddHours(1)))
        );
        this._env.Discord.HasOverwrite(TextId, Everyone(DiscordPermissions.None, TextSet));
        this._env.Discord.Fails(
            "Discord.SetOverwrite",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        (await this.Unlock().ShouldFail()).ShouldBeOfType<Forbidden>();
        this._env.Journal.Entries.ShouldNotContain($"db {LockSql.ChannelRemoveName}");
    }

    /// <summary>A remove that updates no row lost a race with the expiry: done, and the reply is the same.</summary>
    [Fact]
    public async Task ARemoveOfNoRow_IsStillAnUnlock()
    {
        this._env.Database.Returns(
            LockSql.ChannelInForceName,
            RecordOf(AChannelLock(new ItemState.Active(At), At.AddHours(1)))
        );
        this._env.Database.Affects(LockSql.ChannelRemoveName, 0);

        await this.Unlock().ShouldSucceed();

        this._env.Telemetry.Counts.ShouldNotContain(count =>
            count.Counter == Counter.LockTransitions
        );
    }

    [Fact]
    public async Task AThread_IsRemoved_AndLeavesTheIndex()
    {
        this._env.Database.Returns(
            LockSql.ThreadInForceName,
            RecordOf(AThreadLock(At.AddHours(1)))
        );
        this._env.ThreadLocks.Has(Guild, (ThreadId, At.AddHours(1)));

        await this.Unlock(new TargetInput.Known(ThreadChannel)).ShouldSucceed();

        this._env.Journal.Entries.ShouldContain($"db {LockSql.ThreadRemoveName}");
        this._env.ThreadLocks.Says(Guild, ThreadId, At).ShouldBe(Some(false));
        this._env.Journal.Entries.ShouldNotContain(SetOverwrite);
    }

    /// <summary>An expiry that gave up is finished by /Unlock, from the row; no row changes.</summary>
    [Fact]
    public async Task AGaveUpExpiry_IsRestored_WithoutARowChange()
    {
        this._env.Database.Returns(
            LockSql.ChannelLatestName,
            RecordOf(
                AChannelLock(
                    new ItemState.Expired(At),
                    At,
                    1L << 11,
                    failure: Some(ItemFailure.Refused)
                )
            )
        );
        this._env.Discord.HasOverwrite(TextId, Everyone(DiscordPermissions.None, TextSet));

        await this.Unlock().ShouldSucceed();

        this._env.Discord.EveryoneOverwrite(Guild, TextId)
            .Allowed.ShouldBe(new DiscordPermissions(DiscordPermission.SendMessages));
        this._env.Journal.Entries.ShouldNotContain($"db {LockSql.ChannelRemoveName}");
    }

    /// <summary>/Unlock checks the bot's permissions too, before anything changes.</summary>
    [Fact]
    public async Task ABotWithoutManageRolesThere_IsRefusedBeforeTheRestore()
    {
        var bot = TheBot with
        {
            Permissions = new DiscordPermissions(DiscordPermission.ViewChannel),
        };
        this._env.Discord.Has(bot);
        this._env.Discord.HasPermissions(TextId, BotId, bot.Permissions);
        this._env.Database.Returns(
            LockSql.ChannelInForceName,
            RecordOf(AChannelLock(new ItemState.Active(At), At.AddHours(1)))
        );
        var request = UnlockRequest
            .Validate(
                Slash("unlock"),
                new UnlockInput(CallWith(bot), new TargetInput.Known(Text), null)
            )
            .ShouldSucceed();

        var error = await this._env.Run(UnlockChannel<CommandRuntime>.Run(request)).ShouldFail();

        error
            .ShouldBeOfType<Forbidden>()
            .Refusal.ShouldBeSome()
            .Permission.ShouldBe("Manage Roles");
        this._env.Journal.Entries.ShouldNotContain(SetOverwrite);
    }
}

/// <summary>The processor's work on one due lock.</summary>
public sealed class LockProcessorTests
{
    private static readonly DateTimeOffset _end = At.AddHours(1);
    private readonly TestEnv _env = Env();

    private Seq<string> Logs =>
        this._env.GuildLog.Sent.Map(sent => sent.Message.Embeds[0].Description ?? string.Empty);

    private Task<Fin<Unit>> Process(ChannelLock channelLock, DateTimeOffset now) =>
        this._env.Run(LockProcessing<GrimoireRuntime>.Process(channelLock, now));

    [Fact]
    public async Task AQueuedLock_IsApplied_AndLogged()
    {
        await this.Process(AChannelLock(new ItemState.Pending(), _end), At.AddMinutes(1))
            .ShouldSucceed();

        this._env.Discord.EveryoneOverwrite(Guild, TextId).Denied.ShouldBe(TextSet);
        this._env.Journal.Entries.ShouldContain($"db {LockSql.ChannelActivateName}");
        this.Logs.ShouldContain($"Lock on <#{TextId.Value}> is now in force.");
    }

    [Fact]
    public async Task ARefusedApply_UsesATry_AndReportsTheIssue()
    {
        this._env.Discord.Fails(
            "Discord.SetOverwrite",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        await this.Process(AChannelLock(new ItemState.Pending(), _end), At.AddMinutes(1))
            .ShouldSucceed();

        var failed = this._env.Database.Calls.Single(call =>
            call.Name == LockSql.ChannelFailedName
        );
        (Value(failed.Parameters!, "Next"), Value(failed.Parameters!, "Failure")).ShouldBe(
            (At.AddMinutes(2), nameof(ItemFailure.Refused))
        );
        this._env.GuildIssues.Reported.ShouldContain(issue =>
            issue.Code == $"lock.cannot-lock:{TextId.Value}"
        );
    }

    [Fact]
    public async Task AnOutage_FailsTheItem_WithoutUsingATry()
    {
        this._env.Discord.Fails("Discord.SetOverwrite", FakeDiscord.Outage());

        (
            await this.Process(AChannelLock(new ItemState.Pending(), _end), At.AddMinutes(1))
                .ShouldFail()
        ).ShouldBeOfType<Unavailable>();
        this._env.Database.Calls.ShouldNotContain(call => call.Name == LockSql.ChannelFailedName);
    }

    [Fact]
    public async Task AnApplyOnADeletedChannel_EndsTheLock()
    {
        await this.Process(
                AChannelLock(new ItemState.Pending(), _end, channel: new ChannelId(9)),
                At.AddMinutes(1)
            )
            .ShouldSucceed();

        Value(
                this
                    ._env.Database.Calls.Single(call => call.Name == LockSql.ChannelExpireName)
                    .Parameters!,
                "GaveUp"
            )
            .ShouldBe(nameof(ItemFailure.TargetGone));
    }

    /// <summary>Restored, Expired, announced in the channel and the mod log.</summary>
    [Fact]
    public async Task AnEndedLock_IsRestored_Expired_AndAnnounced()
    {
        this._env.Discord.HasOverwrite(TextId, Everyone(DiscordPermissions.None, TextSet));

        await this.Process(AChannelLock(new ItemState.Active(At), _end, 1L << 11), _end)
            .ShouldSucceed();

        this._env.Discord.EveryoneOverwrite(Guild, TextId)
            .ShouldBe(
                new Overwrite(
                    new DiscordPermissions(DiscordPermission.SendMessages),
                    DiscordPermissions.None
                )
            );
        this._env.Discord.OverwriteChanges.ShouldHaveSingleItem()
            .Reason.ShouldBe(LockActions<GrimoireRuntime>.ExpiredReason);
        this._env.Discord.Sent.ShouldHaveSingleItem().Channel.ShouldBe(TextId);
        this.Logs.ShouldContain($"Lock on <#{TextId.Value}> has expired.");
        Value(
                this
                    ._env.Database.Calls.Single(call => call.Name == LockSql.ChannelExpireName)
                    .Parameters!,
                "GaveUp"
            )
            .ShouldBeNull();
    }

    /// <summary>A category can't hold messages, so the announcement is the mod log's only.</summary>
    [Fact]
    public async Task ACategorysEnd_IsAnnouncedInTheModLogOnly()
    {
        await this.Process(AChannelLock(new ItemState.Active(At), _end, channel: CategoryId), _end)
            .ShouldSucceed();

        this._env.Discord.Sent.ShouldBeEmpty();
        this.Logs.ShouldContain($"Lock on <#{CategoryId.Value}> has expired.");
    }

    [Fact]
    public async Task NothingToRestore_SendsNoOverwrite()
    {
        await this.Process(AChannelLock(new ItemState.Active(At), _end), _end).ShouldSucceed();

        this._env.Discord.OverwriteChanges.ShouldBeEmpty();
        this._env.Journal.Entries.ShouldContain($"db {LockSql.ChannelExpireName}");
    }

    [Fact]
    public async Task APendingLockAtItsEnd_SaysItWasNeverApplied()
    {
        await this.Process(AChannelLock(new ItemState.Pending(), _end), _end).ShouldSucceed();

        this.Logs.ShouldContain($"Lock on <#{TextId.Value}> ended before it could be applied.");
        this._env.Discord.Sent.ShouldBeEmpty();
    }

    /// <summary>A deleted channel: Expired with TargetGone, nothing posted.</summary>
    [Fact]
    public async Task AnEndedLockOnADeletedChannel_IsClosedQuietly()
    {
        await this.Process(
                AChannelLock(new ItemState.Active(At), _end, channel: new ChannelId(9)),
                _end
            )
            .ShouldSucceed();

        Value(
                this
                    ._env.Database.Calls.Single(call => call.Name == LockSql.ChannelExpireName)
                    .Parameters!,
                "GaveUp"
            )
            .ShouldBe(nameof(ItemFailure.TargetGone));
        this._env.GuildLog.Sent.ShouldBeEmpty();
    }

    /// <summary>Refused at tries 1 to 3, retried at 1, 4 and 10 minutes; then given up, with the red log.</summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 4)]
    [InlineData(2, 10)]
    public async Task ARefusedRestore_IsRetried(int attempts, int minutes)
    {
        this._env.Discord.HasOverwrite(TextId, Everyone(DiscordPermissions.None, TextSet));
        this._env.Discord.Fails(
            "Discord.SetOverwrite",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        await this.Process(
                AChannelLock(new ItemState.Active(At), _end, 1L << 11, attempts: attempts),
                _end
            )
            .ShouldSucceed();

        Value(
                this
                    ._env.Database.Calls.Single(call => call.Name == LockSql.ChannelFailedName)
                    .Parameters!,
                "Next"
            )
            .ShouldBe(_end.AddMinutes(minutes));
        this._env.GuildIssues.Reported.ShouldContain(issue =>
            issue.Code == $"lock.cannot-unlock:{TextId.Value}"
        );
    }

    [Fact]
    public async Task ARefusedRestore_GivesUpAfterTheThirdRetry()
    {
        this._env.Discord.HasOverwrite(TextId, Everyone(DiscordPermissions.None, TextSet));
        this._env.Discord.Fails(
            "Discord.SetOverwrite",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        await this.Process(
                AChannelLock(new ItemState.Active(At), _end, 1L << 11, attempts: 3),
                _end
            )
            .ShouldSucceed();

        Value(
                this
                    ._env.Database.Calls.Single(call => call.Name == LockSql.ChannelExpireName)
                    .Parameters!,
                "GaveUp"
            )
            .ShouldBe(nameof(ItemFailure.Refused));
        this.Logs.ShouldContain(text =>
            text.Contains("Run `/Unlock` on it", StringComparison.Ordinal)
        );
        this._env.Telemetry.Counts.ShouldContain(count =>
            count.Counter == Counter.LockTransitions
            && count.Tags.Find(LockTelemetry.LockTransition) == Some((object)"gave_up")
        );
    }

    /// <summary>The re-lock race: the expiry lost to a newer lock, which is applied again.</summary>
    [Fact]
    public async Task ALostRace_ReappliesTheNewerLock()
    {
        this._env.Discord.HasOverwrite(TextId, Everyone(DiscordPermissions.None, TextSet));
        this._env.Database.Affects(LockSql.ChannelExpireName, 0);
        var newer = AChannelLock(new ItemState.Active(At.AddMinutes(30)), _end.AddHours(1)) with
        {
            SetAt = At.AddMinutes(30),
        };
        this._env.Database.Returns(LockSql.ChannelInForceName, RecordOf(newer));

        await this.Process(AChannelLock(new ItemState.Active(At), _end), _end).ShouldSucceed();

        this._env.Discord.EveryoneOverwrite(Guild, TextId).Denied.ShouldBe(TextSet);
        this._env.Discord.OverwriteChanges.Count.ShouldBe(2);
    }

    [Fact]
    public async Task AThreadLocksEnd_ExpiresIt_LeavesTheIndex_AndAnnounces()
    {
        this._env.ThreadLocks.Has(Guild, (ThreadId, _end));

        await this
            ._env.Run(LockProcessing<GrimoireRuntime>.Expire(AThreadLock(_end), _end))
            .ShouldSucceed();

        this._env.ThreadLocks.Says(Guild, ThreadId, At).ShouldBe(Some(false));
        this._env.Discord.Sent.ShouldHaveSingleItem().Channel.ShouldBe(ThreadId);
        this.Logs.ShouldContain($"Lock on <#{ThreadId.Value}> has expired.");
    }

    [Fact]
    public async Task ADeletedThreadsEnd_RecordsTargetGone_Quietly()
    {
        var gone = AThreadLock(_end) with { Channel = new ChannelId(9) };

        await this._env.Run(LockProcessing<GrimoireRuntime>.Expire(gone, _end)).ShouldSucceed();

        Value(
                this
                    ._env.Database.Calls.Single(call => call.Name == LockSql.ThreadExpireName)
                    .Parameters!,
                "GaveUp"
            )
            .ShouldBe(nameof(ItemFailure.TargetGone));
        this._env.GuildLog.Sent.ShouldBeEmpty();
    }
}

/// <summary>A message or reaction in a locked thread.</summary>
public sealed class ThreadLockEnforcementTests
{
    private static readonly MessageId _post = new(800);
    private readonly TestEnv _env = Env();

    public ThreadLockEnforcementTests()
    {
        this._env.Discord.Has(Member(Target, 5));
    }

    /// <summary>What the pipeline does with a thread's message: decide, then remove it when the lock says so.</summary>
    private Task<Fin<Unit>> Message(Poster poster) =>
        this._env.Run(
            ThreadLockEnforcement<GrimoireRuntime>
                .Decide(Guild, ThreadId, poster)
                .Bind(verdict =>
                    Effect.When(
                        verdict is ThreadLockVerdict.Remove,
                        ThreadLockEnforcement<GrimoireRuntime>.Remove(
                            Guild,
                            ThreadId,
                            _post,
                            poster
                        )
                    )
                )
        );

    private async Task<ThreadLockVerdict> Decide(Poster poster) =>
        (
            await this._env.Run(
                ThreadLockEnforcement<GrimoireRuntime>.Decide(Guild, ThreadId, poster)
            )
        ).ShouldSucceed();

    [Fact]
    public async Task AMembersPost_IsDeleted_AfterTheHandoff()
    {
        this._env.ThreadLocks.Has(Guild, (ThreadId, At.AddHours(1)));

        await this.Message(PosterOf(Target)).ShouldSucceed();

        var entries = this._env.Journal.Entries.ToList();
        entries
            .IndexOf("deletions Expect")
            .ShouldBeLessThan(entries.IndexOf("discord Discord.DeleteMessage"));
        this._env.Discord.Deleted.ShouldBe([(ThreadId, _post)]);
        this._env.Telemetry.Counts.ShouldContain(count =>
            count.Counter == Counter.ThreadLockEnforced
            && count.Tags.Find(LockTelemetry.ThreadLockAuthor) == Some((object)"member")
        );
    }

    /// <summary>A PluralKit proxy is a webhook's post, and is deleted with no permission lookup.</summary>
    [Fact]
    public async Task AWebhooksPost_IsDeleted()
    {
        this._env.ThreadLocks.Has(Guild, (ThreadId, At.AddHours(1)));

        await this.Message(new Poster.Webhook()).ShouldSucceed();

        this._env.Discord.Deleted.ShouldBe([(ThreadId, _post)]);
        this._env.Journal.Entries.ShouldNotContain(PermissionsIn);
    }

    [Fact]
    public async Task StaffPosts_Stay()
    {
        this._env.ThreadLocks.Has(Guild, (ThreadId, At.AddHours(1)));
        this._env.Discord.HasPermissions(
            ThreadId,
            Target,
            new DiscordPermissions(DiscordPermission.ManageMessages)
        );

        await this.Message(PosterOf(Target)).ShouldSucceed();

        this._env.Discord.Deleted.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnUnlockedThread_CostsNoPermissionLookup()
    {
        this._env.ThreadLocks.Has(Guild);

        await this.Message(PosterOf(Target)).ShouldSucceed();

        this._env.Journal.Entries.ShouldNotContain(PermissionsIn);
        this._env.Discord.Deleted.ShouldBeEmpty();
    }

    /// <summary>The guild's first ask since startup loads its locks once.</summary>
    [Fact]
    public async Task TheFirstAsk_LoadsTheGuild()
    {
        this._env.Database.Returns(
            LockSql.ThreadsInForceName,
            new LockSql.LockedThreadRecord(ThreadId, At.AddHours(1))
        );

        await this.Message(PosterOf(Target)).ShouldSucceed();
        await this.Message(PosterOf(Target)).ShouldSucceed();

        this._env.Journal.Entries.Count(entry => entry == $"db {LockSql.ThreadsInForceName}")
            .ShouldBe(1);
        this._env.Discord.Deleted.Count.ShouldBe(2);
    }

    /// <summary>A lock past its end isn't enforced, before the processor's tick.</summary>
    [Fact]
    public async Task ALockPastItsEnd_IsNotEnforced()
    {
        this._env.ThreadLocks.Has(Guild, (ThreadId, this._env.Clock.Now.AddMinutes(-1)));

        (await this.Decide(PosterOf(Target))).ShouldBeOfType<ThreadLockVerdict.NotLocked>();
    }

    [Fact]
    public async Task TheVerdicts_RemoveExemptAndNotLocked()
    {
        this._env.ThreadLocks.Has(Guild, (ThreadId, At.AddHours(1)));
        this._env.Discord.HasPermissions(
            ThreadId,
            Moderator,
            new DiscordPermissions(DiscordPermission.ManageMessages)
        );

        (await this.Decide(PosterOf(Target))).ShouldBeOfType<ThreadLockVerdict.Remove>();
        (await this.Decide(PosterOf(Moderator))).ShouldBeOfType<ThreadLockVerdict.Exempt>();
        (await this.Decide(new Poster.Webhook())).ShouldBeOfType<ThreadLockVerdict.Remove>();
        this._env.Discord.Deleted.ShouldBeEmpty("deciding deletes nothing");
    }

    [Fact]
    public async Task ARefusedDelete_ReportsTheIssue_AndSucceeds()
    {
        this._env.ThreadLocks.Has(Guild, (ThreadId, At.AddHours(1)));
        this._env.Discord.Fails(
            "Discord.DeleteMessage",
            FakeDiscord.MissingPermission(Guild, "Manage Messages")
        );

        await this.Message(PosterOf(Target)).ShouldSucceed();

        this._env.GuildIssues.Reported.ShouldContain(issue =>
            issue.Code == $"lock.cannot-enforce:{ThreadId.Value}"
        );
    }

    [Fact]
    public async Task AReaction_IsRemoved()
    {
        this._env.ThreadLocks.Has(Guild, (ThreadId, At.AddHours(1)));
        var emoji = ReactionEmoji.Standard.Create("👍").ShouldSucceed();

        await this
            ._env.Run(
                ThreadLockEnforcement<GrimoireRuntime>.Reaction(
                    Guild,
                    ThreadId,
                    _post,
                    emoji,
                    PosterOf(Target)
                )
            )
            .ShouldSucceed();

        this._env.Discord.ReactionRemovals.ShouldHaveSingleItem()
            .ShouldBe(new FakeReactionRemoval(ThreadId, _post, emoji, Target, "Thread is locked."));
    }

    [Fact]
    public async Task AReactionRemoval_IsAnnouncedBeforeTheBotRemovesIt()
    {
        this._env.ThreadLocks.Has(Guild, (ThreadId, At.AddHours(1)));
        var emoji = ReactionEmoji.Standard.Create("👍").ShouldSucceed();

        await this
            ._env.Run(
                ThreadLockEnforcement<GrimoireRuntime>.Reaction(
                    Guild,
                    ThreadId,
                    _post,
                    emoji,
                    PosterOf(Target)
                )
            )
            .ShouldSucceed();

        var entries = this._env.Journal.Entries.ToList();
        entries.ShouldContain("deletions ExpectReaction");
        entries
            .IndexOf("deletions ExpectReaction")
            .ShouldBeLessThan(entries.IndexOf("discord Discord.DeleteReaction"));
        (
            await this._env.Run(
                BotDeletions<GrimoireRuntime>.TakeReaction(
                    new ReactionKey(Guild, ThreadId, _post, Target, emoji)
                )
            )
        )
            .ShouldSucceed()
            .ShouldBeTrue();
    }
}
