// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Ban;

/// <summary>The command's arguments, as the shell copied them. Unchecked.</summary>
public sealed record UnbanInput(UserSnapshot Target);

/// <summary>An unban that may go ahead (spec 3.3, section 3.1). Only <see cref="Validate" /> makes one.</summary>
public sealed record UnbanRequest
{
    private UnbanRequest(GuildId guild, ModeratorId moderator, UserSnapshot target, DateTimeOffset at)
    {
        this.Guild = guild;
        this.Moderator = moderator;
        this.Target = target;
        this.At = at;
    }

    public GuildId Guild { get; }
    public ModeratorId Moderator { get; }
    public UserSnapshot Target { get; }
    public DateTimeOffset At { get; }

    /// <summary>Only the guild: a banned user can't run the command, so self needs no check.</summary>
    public static Validation<Error, UnbanRequest> Validate(Invocation invocation, UnbanInput input) =>
        ModerationChecks.InGuild(invocation)
            .Map(guild => new UnbanRequest(guild, new ModeratorId(invocation.User.Value), input.Target,
                invocation.CreatedAt))
            .As();
}

/// <summary>
///     Everything <c>/Unban</c> does (spec 3.3, section 2.2): the claim, then the unban, cancelling the claim on any
///     failure (MOD-11, defect 8). The event posts the mod log.
/// </summary>
public static class UnbanUser<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>,
    Has<Eff<RT>, IBanHandoffIO>
{
    public const string Action = "unban";

    public static Eff<RT, Reply> Run(UnbanRequest request) =>
        from _ in BanHandoff<RT>.ExpectUnban(request.Guild, request.Target.Id, request.Moderator)
        from __ in Unbanned(request)
        from ___ in ModerationTelemetry<RT>.Acted(Action)
        select Reply.Of(BanEmbeds.Unbanned(request));

    private static Eff<RT, Unit> Unbanned(UnbanRequest request) =>
        Boundary<RT>.Attempt(Discord<RT>.Unban(request.Guild, request.Target.Id))
            .Bind(result => result.Match(
                Succ: Eff<RT, Unit>.Pure,
                Fail: error => BanHandoff<RT>.CancelUnban(request.Guild, request.Target.Id)
                    .Bind(_ => Eff<RT, Unit>.Fail(error is NotFound
                        ? new NotFound(
                            $"{request.Target.Username.Value} was not unbanned because user is not banned.")
                        : error))));
}
