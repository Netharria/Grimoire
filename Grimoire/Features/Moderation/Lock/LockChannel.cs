// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>
///     <c>/Lock</c>: the shell (spec 3.5). It copies what the core needs and hands it to the runner. Text reads
///     <c>!lock [#channel] 2h [reason]</c>; slash keeps duration, channel, reason (section 2.1.1).
/// </summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequirePermissions([DiscordPermission.ManageChannels, DiscordPermission.ManageRoles], [DiscordPermission.ManageMessages])]
internal sealed class LockCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Lock")]
    [Description("Locks a channel for a while. As text: !lock [#channel] 2h [reason]")]
    public Task LockAsync(CommandContext ctx,
        [SlashAutoCompleteProvider<DurationAutoCompleteProvider>]
        [Parameter("duration")]
        [Description("How long the lock lasts, such as 10m, 2h or 7d (up to 36500 of a unit).")]
        LockLead duration,
        [ChannelTypes(DiscordChannelType.Text, DiscordChannelType.PublicThread, DiscordChannelType.PrivateThread,
            DiscordChannelType.Category, DiscordChannelType.GuildForum, DiscordChannelType.Voice,
            DiscordChannelType.Stage)]
        [Parameter("channel")]
        [Description("The channel to lock. Current channel if not specified.")]
        // Nullable: DSharpPlus passes null for an optional struct's default, which a plain struct can't take.
        TrailingChannel? channel = null,
        [MinMaxLength(maxLength: 1000)] [RemainingText] [Parameter("reason")] [Description("The reason for the lock.")]
        string? reason = null)
        => runner.Run(ctx,
            invocation =>
            {
                var (target, why) = LockArguments.Assemble(ChannelSnapshot.From(ctx.Channel), duration.Target,
                    channel?.Value ?? default, reason);
                return LockRequest.Validate(invocation,
                    new LockInput(ModeratorCallInput.From(ctx), target, duration.Duration.Value, why));
            },
            LockChannel<CommandRuntime>.Run);
}

/// <summary>The command's arguments, as the shell copied them (spec 3.5, section 3.1). Unchecked.</summary>
/// <param name="Duration">The length as typed: "2h", "5 minutes". Validation parses it.</param>
public sealed record LockInput(ModeratorCallInput Call, TargetInput Target, string Duration, string? Reason);

/// <summary>A lock that may go ahead. Only <see cref="Validate" /> makes one.</summary>
public sealed record LockRequest
{
    private LockRequest(ModeratorCall call, TargetInput target, ModerationDuration duration,
        Option<ModerationReason> reason)
    {
        this.Call = call;
        this.Target = target;
        this.Duration = duration;
        this.Reason = reason;
    }

    /// <summary>The call's time, to the microsecond, is the lock's key, the reply's and the log's.</summary>
    public ModeratorCall Call { get; }

    /// <summary>A known channel's kind is checked here; a text id's is checked once it's looked up.</summary>
    public TargetInput Target { get; }

    public ModerationDuration Duration { get; }
    public Option<ModerationReason> Reason { get; }

    /// <summary>Pure and applicative (Q2a): the call, the duration (Q31), the target's kind, the reason.</summary>
    public static Validation<Error, LockRequest> Validate(Invocation invocation, LockInput input) =>
        (ModeratorCall.Of(invocation, input.Call),
            ModerationDuration.Parse(input.Duration),
            LockChecks.KindOf(input.Target),
            ModerationChecks.OptionalReason(input.Reason))
        .Apply((call, duration, _, reason) => new LockRequest(call, input.Target, duration, reason))
        .As();

    /// <summary>The audit log's reason for the overwrite: who asked, and why.</summary>
    public string AuditReason => LockChecks.AuditReason("Locked", this.Call.Acting.ModeratorName, this.Reason);
}

/// <summary>
///     Everything <c>/Lock</c> does, in order (spec 3.5, section 2.1): the target, the checks that can refuse before
///     anything is recorded, the record, the first try at the overwrite, then the reply. The processor retries
///     anything this try couldn't do.
/// </summary>
public static class LockChannel<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>,
    Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, IThreadLockIO>
{
    public const string Action = "lock";

    public static Eff<RT, Reply> Run(LockRequest request) =>
        from target in LockChecks<RT>.Resolve(request.Call.Guild, request.Target)
        from _ in LockChecks<RT>.Moderator(request.Call.Guild, target, request.Call.Acting.Invoker.User.Id)
        from overwrites in LockChecks<RT>.Bot(request.Call.Guild, target, request.Call.Acting.Bot)
        from application in LockTheTarget(request, target, overwrites)
        from __ in ModerationTelemetry<RT>.Acted(Action)
        from ___ in LockTelemetry<RT>.Applied(application, LockTelemetry.ViaCommand, LockTelemetry.KindOf(target))
        select Reply.Of(LockEmbeds.Locked(request, target, application))
            .Logged(request.Call.Guild, GuildLogType.Moderation, request.Call.At);

    /// <summary>A channel's lock sets its overwrite; a thread's is enforced from the index.</summary>
    private static Eff<RT, LockApplication> LockTheTarget(LockRequest request, LockTarget target,
        Seq<OverwriteSnapshot> overwrites) =>
        target switch
        {
            LockTarget.Channel channel => LockTheChannel(request, channel, overwrites),
            LockTarget.Thread => LockTheThread(request, target),
            _ => throw new UnreachableException($"Unhandled lock target {target}.")
        };

    /// <summary>
    ///     Captures @everyone's lock bits, records the lock, then sets the overwrite. A lock on a locked channel keeps
    ///     the first lock's bits (MOD-151); the overwrite is already locked, so nothing is sent.
    /// </summary>
    private static Eff<RT, LockApplication> LockTheChannel(LockRequest request, LockTarget.Channel target,
        Seq<OverwriteSnapshot> overwrites)
    {
        var current = Overwrites.Everyone(overwrites, request.Call.Guild);
        var captured = LockPermissions.Capture(current, target.LockSet);
        return from channelLock in LockActions<RT>.Record(new NewChannelLock(Order(request, target),
                captured.Allowed, captured.Denied))
            from application in LockActions<RT>.Set(channelLock, target.LockSet, current, request.AuditReason)
            from _ in EndIfGone(channelLock, application, request.Call.At)
            select application;
    }

    /// <summary>The channel was deleted before its overwrite was set: the lock ends at once, with TargetGone.</summary>
    private static Eff<RT, Unit> EndIfGone(ChannelLock channelLock, LockApplication application, DateTimeOffset at) =>
        Effect.When<RT>(application is LockApplication.ChannelGone,
            Db<RT>.Execute(LockSql.ExpireChannel(channelLock, at, Some(ItemFailure.TargetGone)))
                .Map(rows => unit));

    /// <summary>A thread lock changes nothing in Discord: it's Active from the commit (OQ-1), in the index at once.</summary>
    private static Eff<RT, LockApplication> LockTheThread(LockRequest request, LockTarget target) =>
        LockActions<RT>.Record(new NewThreadLock(Order(request, target)))
            .Map<LockApplication>(threadLock => new LockApplication.Applied(threadLock.SetAt));

    private static LockOrder Order(LockRequest request, LockTarget target) =>
        new(request.Call.Guild, target.Snapshot.Id, request.Call.Acting.Moderator, request.Call.At, request.Duration,
            request.Reason);
}
