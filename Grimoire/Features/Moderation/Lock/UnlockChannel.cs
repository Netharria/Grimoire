// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.ChannelLocks;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation.Lock;

/// <summary><c>/Unlock</c>: the shell. Text reads <c>!unlock [#channel] [reason]</c>.</summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequirePermissions(
    [DiscordPermission.ManageChannels, DiscordPermission.ManageRoles],
    [DiscordPermission.ManageMessages]
)]
internal sealed class UnlockCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Unlock")]
    [Description("Unlocks a channel. As text: !unlock [#channel] [reason]")]
    public Task UnlockAsync(
        CommandContext ctx,
        [ChannelTypes(
            DiscordChannelType.Text,
            DiscordChannelType.PublicThread,
            DiscordChannelType.PrivateThread,
            DiscordChannelType.Category,
            DiscordChannelType.GuildForum,
            DiscordChannelType.Voice,
            DiscordChannelType.Stage
        )]
        [Parameter("channel")]
        [Description("The channel to unlock. Current channel if not specified.")]
            LeadingChannel? channel = null,
        [MinMaxLength(maxLength: 1000)]
        [RemainingText]
        [Parameter("reason")]
        [Description("The reason for the unlock.")]
            string? reason = null
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
            {
                var (target, why) = LockArguments.Assemble(
                    ChannelSnapshot.From(ctx.Channel),
                    None,
                    channel?.Value ?? default,
                    reason
                );
                return UnlockRequest.Validate(invocation, new UnlockInput(call, target, why));
            },
            UnlockChannel<CommandRuntime>.Run
        );
}

/// <summary>The command's arguments, as the shell copied them. Unchecked.</summary>
public sealed record UnlockInput(ModeratorCallInput Call, TargetInput Target, string? Reason);

/// <summary>An unlock that may go ahead. Only <see cref="Validate" /> makes one.</summary>
public sealed record UnlockRequest
{
    private UnlockRequest(ModeratorCall call, TargetInput target, Option<ModerationReason> reason)
    {
        this.Call = call;
        this.Target = target;
        this.Reason = reason;
    }

    public ModeratorCall Call { get; }
    public TargetInput Target { get; }

    /// <summary>The optional reason, stored in the row's <c>RemoveReason</c>.</summary>
    public Option<ModerationReason> Reason { get; }

    public string AuditReason =>
        LockChecks.AuditReason("Unlocked", this.Call.Acting.ModeratorName, this.Reason);

    /// <summary>Pure and applicative: the call, the target's kind, the reason.</summary>
    public static Validation<Error, UnlockRequest> Validate(
        Invocation invocation,
        UnlockInput input
    ) =>
        (
            ModeratorCall.Of(invocation, input.Call),
            LockChecks.KindOf(input.Target),
            ModerationChecks.OptionalReason(input.Reason)
        )
            .Apply((call, _, reason) => new UnlockRequest(call, input.Target, reason))
            .As();
}

/// <summary>
///     Everything <c>/Unlock</c> does, in order: the target, the moderator's check, the case, then the overwrite before
///     the record, so a refusal leaves the lock in force to try again.
/// </summary>
public static class UnlockChannel<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IThreadLockIO>
{
    public static Eff<RT, Reply> Run(UnlockRequest request) =>
        from target in LockChecks<RT>.Resolve(request.Call.Guild, request.Target)
        from _ in LockChecks<RT>.Moderator(
            request.Call.Guild,
            target,
            request.Call.Acting.Invoker.User.Id
        )
        from found in Find(request.Call.Guild, target)
        from __ in Unlock(request, target, found)
        from ___ in ModerationTelemetry<RT>.Acted(Action)
        select Reply
            .Of(
                UnlockChannel.Unlocked(
                    target.Snapshot.Id,
                    request.Call.Acting.Moderator,
                    request.Reason,
                    request.Call.At
                )
            )
            .Logged(request.Call.Guild, GuildLogType.Moderation, request.Call.At);

    private static Eff<RT, UnlockCase> Find(GuildId guild, LockTarget target) =>
        target is LockTarget.Thread
            ? Db<RT>
                .QueryOptional<LockSql.ThreadLockRecord>(
                    LockSql.ThreadInForce(guild, target.Snapshot.Id)
                )
                .Map(row => UnlockCase.Of(target, None, row.Map(found => found.ToLock()), None))
            : from inForce in Db<RT>.QueryOptional<LockSql.ChannelLockRecord>(
                LockSql.ChannelInForce(guild, target.Snapshot.Id)
            )
            from latest in LatestUnlessInForce(guild, target, inForce)
            select UnlockCase.Of(
                target,
                inForce.Map(row => row.ToLock()),
                None,
                latest.Map(row => row.ToLock())
            );

    /// <summary>The latest lock, read only when none is in force: it may be an expiry that gave up.</summary>
    private static Eff<RT, Option<LockSql.ChannelLockRecord>> LatestUnlessInForce(
        GuildId guild,
        LockTarget target,
        Option<LockSql.ChannelLockRecord> inForce
    ) =>
        inForce.IsSome
            ? Eff<RT, Option<LockSql.ChannelLockRecord>>.Pure(None)
            : Db<RT>.QueryOptional<LockSql.ChannelLockRecord>(
                LockSql.ChannelLatest(guild, target.Snapshot.Id)
            );

    /// <summary>The overwrite before the record, so a refusal leaves the lock in force to try again.</summary>
    private static Eff<RT, Unit> Unlock(
        UnlockRequest request,
        LockTarget target,
        UnlockCase found
    ) =>
        found switch
        {
            UnlockCase.NotLocked => Eff<RT, Unit>.Fail(
                new NotFound($"{LockEmbeds.Mention(target.Snapshot.Id)} is not locked.")
            ),
            UnlockCase.Channel(var channelLock) => from checkedBot in LockChecks<RT>.Bot(
                request.Call.Guild,
                target,
                request.Call.Acting.Bot
            )
            from restored in LockActions<RT>.Restore(
                channelLock,
                target.Snapshot,
                request.AuditReason
            )
            from removed in Db<RT>.Execute(
                LockSql.RemoveChannel(
                    request.Call.Guild,
                    target.Snapshot.Id,
                    request.Call.Acting.Moderator,
                    request.Reason,
                    request.Call.At
                )
            )
            from counted in Counted(removed, LockTelemetry.Channel)
            select unit,
            UnlockCase.Thread => from removed in Db<RT>.Execute(
                LockSql.RemoveThread(
                    request.Call.Guild,
                    target.Snapshot.Id,
                    request.Call.Acting.Moderator,
                    request.Reason,
                    request.Call.At
                )
            )
            from unindexed in ThreadLocks<RT>.Remove(request.Call.Guild, target.Snapshot.Id)
            from counted in Counted(removed, LockTelemetry.Thread)
            select unit,
            UnlockCase.GaveUp(var channelLock) => from checkedBot in LockChecks<RT>.Bot(
                request.Call.Guild,
                target,
                request.Call.Acting.Bot
            )
            from restored in LockActions<RT>.Restore(
                channelLock,
                target.Snapshot,
                request.AuditReason
            )
            select unit,
        };

    /// <summary>A Remove that updated no row lost a race with the processor's expiry: done, and not counted.</summary>
    private static Eff<RT, Unit> Counted(int removed, string kind) =>
        removed > 0
            ? LockTelemetry<RT>.Transition("removed", LockTelemetry.ViaCommand, kind)
            : Effect.Done<RT>();

    public const string Action = "unlock";
}

public static class UnlockChannel
{
    /// <summary>The <c>/Unlock</c> reply and log.</summary>
    [Pure]
    public static DiscordEmbed Unlocked(
        ChannelId channel,
        ModeratorId moderator,
        Option<ModerationReason> reason,
        DateTimeOffset at
    )
    {
        var embed = new DiscordEmbedBuilder()
            .WithAuthor("Unlock")
            .AddField("Channel", LockEmbeds.Mention(channel), true)
            .AddField("Moderator", MentionText.Of(moderator), true)
            .WithColor(GrimoireColor.Purple)
            .WithTimestamp(at);
        reason.IfSome(value => embed.AddField("Reason", value.Value));
        return embed.Build();
    }
}

/// <summary>What <c>/Unlock</c> has to do, from what it found. Pure: <see cref="Of" />.</summary>
public closed record UnlockCase
{
    [Pure]
    public static UnlockCase Of(
        LockTarget target,
        Option<ChannelLock> channelInForce,
        Option<ThreadLock> threadInForce,
        Option<ChannelLock> latest
    ) =>
        target switch
        {
            LockTarget.Thread => threadInForce.Match(
                found => new Thread(found).As(),
                () => new NotLocked().As()
            ),
            LockTarget.Channel => channelInForce.Match(
                found => new Channel(found).As(),
                () => GaveUpOrNotLocked(latest)
            ),
        };

    /// <summary>A channel lock not in force: given up when the newest one expired on a failure, else not locked.</summary>
    [Pure]
    private static UnlockCase GaveUpOrNotLocked(Option<ChannelLock> latest) =>
        latest
            .Filter(found =>
                found.State is ItemState.Expired
                && found.Retry.LastFailure.Exists(failure =>
                    failure is ItemFailure.Refused or ItemFailure.Defect or ItemFailure.BotRemoved
                )
            )
            .Match(found => new GaveUp(found).As(), () => new NotLocked().As());

    public sealed record NotLocked : UnlockCase;

    /// <summary>In force: restore the overwrite, then Removed.</summary>
    public sealed record Channel(ChannelLock Lock) : UnlockCase;

    /// <summary>In force: Removed, and out of the index.</summary>
    public sealed record Thread(ThreadLock Lock) : UnlockCase;

    /// <summary>
    ///     The expiry gave up, or ended while the bot was out of the server, and the channel may still be locked:
    ///     restore only; the lock did end.
    /// </summary>
    public sealed record GaveUp(ChannelLock Lock) : UnlockCase;

    /// <summary>This case as a <see cref="UnlockCase" />.</summary>
    public UnlockCase As() => this;
}
