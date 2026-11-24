// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.Warn;

/// <summary>
///     <c>/Warn</c>: the shell (spec 3.2). It copies what the core needs and hands it to the runner. Channel-level on
///     purpose, so channel-only moderators can warn: no guild-wide gate.
/// </summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequirePermissions([], [DiscordPermission.ManageMessages])]
internal sealed class Warn(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Warn")]
    [Description("Issue a warning to the user.")]
    public Task WarnAsync(CommandContext ctx,
        [Parameter("user")] [Description("The user to warn.")]
        DiscordUser user,
        [MinMaxLength(maxLength: 1000)] [RemainingText] [Parameter("reason")] [Description("The reason for the warn.")]
        string reason)
        => runner.Run(ctx,
            invocation => WarnRequest.Validate(invocation,
                new WarnInput(ModeratorCallInput.From(ctx), UserSnapshot.From(user), reason)),
            WarnUser<CommandRuntime>.Run);
}

/// <summary>The command's arguments, as the shell copied them from DSharpPlus. Unchecked.</summary>
public sealed record WarnInput(ModeratorCallInput Call, UserSnapshot Target, string Reason);

/// <summary>A warn that may go ahead (spec 3.2, section 3.3). Only <see cref="Validate" /> makes one.</summary>
public sealed record WarnRequest
{
    private WarnRequest(ModeratorCall call, UserSnapshot target, ModerationReason reason)
    {
        this.Call = call;
        this.Target = target;
        this.Reason = reason;
    }

    /// <summary>The call's time is the sin's, the reason's, the embed's and the log's (spec 3.2, OQ-3).</summary>
    public ModeratorCall Call { get; }

    public UserSnapshot Target { get; }
    public ModerationReason Reason { get; }

    /// <summary>
    ///     Pure and applicative (Q2a): every check runs, and each failure is reported, one per line. Warning yourself
    ///     with a blank reason gets both messages. No hierarchy or bot checks (MOD-66).
    /// </summary>
    public static Validation<Error, WarnRequest> Validate(Invocation invocation, WarnInput input) =>
        (ModeratorCall.Of(invocation, input.Call),
            ModerationChecks.NotSelf(invocation, input.Target.Id, "warn"),
            ValidReason(input.Reason))
        .Apply((call, _, reason) => new WarnRequest(call, input.Target, reason))
        .As();

    // C10: a warn needs a reason, so a blank one is refused, not taken as none (M-7). Slash caps it at 1000; text
    // doesn't, so a longer one gets ModerationReason's own message.
    private static Validation<Error, ModerationReason> ValidReason(string reason) =>
        string.IsNullOrWhiteSpace(reason)
            ? Fail<Error, ModerationReason>(new Invalid("The reason can't be empty."))
            : ModerationReason.Create(reason);
}

/// <summary>
///     Everything a warn does, in order (spec 3.2, section 2): the member lookup, the sin, the DM, then the reply,
///     which the boundary also posts to the mod log. The DM goes before the reply, so the reply says how it went (Q3b).
/// </summary>
public static class WarnUser<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>,
    Has<Eff<RT>, ILogIO>, Has<Eff<RT>, IAlertIO>
{
    public const string Action = "warn";

    public static Eff<RT, Reply> Run(WarnRequest request) =>
        from member in Membership(request)
        from sin in Db<RT>.WriteReturning<SinId>(SinSql.Insert(NewSin.Warn(
            request.Call.Acting.Actor, request.Target.Id, request.Call.Guild,
            request.Call.At, request.Reason)))
        from dm in ModerationDirectMessages<RT>.Send(Action, request.Call.Guild, request.Target, member,
            WarnEmbeds.DirectMessage(request, sin))
        from _ in ModerationTelemetry<RT>.Acted(Action, dm)
        select Reply.Of(WarnEmbeds.Warned(request, sin, dm))
            .Logged(request.Call.Guild, GuildLogType.Moderation, request.Call.At);

    /// <summary>
    ///     None for a bot, without a lookup, and for a user who isn't in the server (<c>NotFound</c>). It runs before
    ///     the insert, so an outage here refuses the warn with nothing recorded.
    /// </summary>
    private static Eff<RT, Option<MemberSnapshot>> Membership(WarnRequest request) =>
        request.Target.IsBot
            ? Eff<RT, Option<MemberSnapshot>>.Pure(None)
            : Discord<RT>.FindMember(request.Call.Guild, request.Target.Id);
}
