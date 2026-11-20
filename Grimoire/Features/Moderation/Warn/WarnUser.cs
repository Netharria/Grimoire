// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.Moderation.Sins;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.Warn;

/// <summary>The command's arguments, as the shell copied them from DSharpPlus. Unchecked.</summary>
public sealed record WarnInput(UserSnapshot Target, string GuildName, string Reason);

/// <summary>A warn that may go ahead (spec 3.2, section 3.3). Only <see cref="Validate" /> makes one.</summary>
public sealed record WarnRequest
{
    private WarnRequest(GuildId guild, string guildName, ModeratorId moderator, UserSnapshot target,
        ModerationReason reason, DateTimeOffset at)
    {
        this.Guild = guild;
        this.GuildName = guildName;
        this.Moderator = moderator;
        this.Target = target;
        this.Reason = reason;
        this.At = at;
    }

    public GuildId Guild { get; }
    public string GuildName { get; }
    public ModeratorId Moderator { get; }
    public UserSnapshot Target { get; }
    public ModerationReason Reason { get; }

    /// <summary>When Discord created the command: the time of the sin, the reason, the embed and the log (OQ-3).</summary>
    public DateTimeOffset At { get; }

    /// <summary>
    ///     Pure and applicative (Q2a): every check runs, and each failure is reported, one per line. Warning yourself
    ///     with a blank reason gets both messages. No hierarchy or bot checks (MOD-66).
    /// </summary>
    public static Validation<Error, WarnRequest> Validate(Invocation invocation, WarnInput input) =>
        (InGuild(invocation), NotSelf(invocation, input.Target), ValidReason(input.Reason))
        .Apply((guild, target, reason) => new WarnRequest(guild, input.GuildName,
            new ModeratorId(invocation.User.Value), target, reason, invocation.CreatedAt))
        .As();

    // [RequireGuild] makes this unreachable; the check keeps Validate total.
    private static Validation<Error, GuildId> InGuild(Invocation invocation) =>
        invocation.Guild.Match(
            Some: Success<Error, GuildId>,
            None: () => Fail<Error, GuildId>(new Invalid("This command can only be used in a server.")));

    private static Validation<Error, UserSnapshot> NotSelf(Invocation invocation, UserSnapshot target) =>
        target.Id == invocation.User
            ? Fail<Error, UserSnapshot>(new Invalid("You cannot warn yourself."))
            : Success<Error, UserSnapshot>(target);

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
            new ModerationActor.Moderator(request.Moderator), request.Target.Id, request.Guild, request.At,
            request.Reason)))
        from dm in ModerationDirectMessages<RT>.Send(Action, request.Guild, request.Target, member,
            WarnEmbeds.DirectMessage(request, sin))
        from _ in ModerationTelemetry<RT>.Acted(Action, dm)
        select Reply.Of(WarnEmbeds.Warned(request, sin, dm))
            .Logged(request.Guild, GuildLogType.Moderation, request.At);

    /// <summary>
    ///     None for a bot, without a lookup, and for a user who isn't in the server (<c>NotFound</c>). It runs before
    ///     the insert, so an outage here refuses the warn with nothing recorded.
    /// </summary>
    private static Eff<RT, Option<MemberSnapshot>> Membership(WarnRequest request) =>
        request.Target.IsBot
            ? Eff<RT, Option<MemberSnapshot>>.Pure(None)
            : Boundary<RT>.Attempt(Discord<RT>.GetMember(request.Guild, request.Target.Id))
                .Bind(found => found.Match(
                    Succ: member => Eff<RT, Option<MemberSnapshot>>.Pure(Some(member)),
                    Fail: error => error is NotFound
                        ? Eff<RT, Option<MemberSnapshot>>.Pure(None)
                        : Eff<RT, Option<MemberSnapshot>>.Fail(error)));
}
