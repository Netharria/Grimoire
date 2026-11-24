// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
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
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Ban;

/// <summary><c>/Unban</c>: the shell (spec 3.3).</summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequireUserGuildPermissions(DiscordPermission.ManageMessages)]
[RequirePermissions([DiscordPermission.BanMembers], [])]
internal sealed class Unban(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Unban")]
    [Description("Unbans a user from the server.")]
    public Task UnbanAsync(CommandContext ctx,
        [Parameter("user")] [Description("The user to unban.")]
        DiscordUser user)
        => runner.Run(ctx,
            invocation => UnbanRequest.Validate(invocation,
                new UnbanInput(ModeratorCallInput.From(ctx), UserSnapshot.From(user))),
            UnbanUser<CommandRuntime>.Run);
}

/// <summary>The command's arguments, as the shell copied them. Unchecked.</summary>
public sealed record UnbanInput(ModeratorCallInput Call, UserSnapshot Target);

/// <summary>An unban that may go ahead (spec 3.3, section 3.1). Only <see cref="Validate" /> makes one.</summary>
public sealed record UnbanRequest
{
    private UnbanRequest(ModeratorCall call, UserSnapshot target)
    {
        this.Call = call;
        this.Target = target;
    }

    public ModeratorCall Call { get; }
    public UserSnapshot Target { get; }

    /// <summary>Only the call: a banned user can't run the command, so self needs no check.</summary>
    public static Validation<Error, UnbanRequest> Validate(Invocation invocation, UnbanInput input) =>
        ModeratorCall.Of(invocation, input.Call)
            .Map(call => new UnbanRequest(call, input.Target))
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
        from _ in BanHandoff<RT>.ExpectUnban(request.Call.Guild, request.Target.Id, request.Call.Acting.Moderator)
        from __ in Unbanned(request)
        from ___ in ModerationTelemetry<RT>.Acted(Action)
        select Reply.Of(BanEmbeds.Unbanned(request));

    private static Eff<RT, Unit> Unbanned(UnbanRequest request) =>
        Boundary<RT>.Attempt(Discord<RT>.Unban(request.Call.Guild, request.Target.Id))
            .Bind(result => result.Match(
                Succ: Eff<RT, Unit>.Pure,
                Fail: error => BanHandoff<RT>.CancelUnban(request.Call.Guild, request.Target.Id)
                    .Bind(_ => Eff<RT, Unit>.Fail(error is NotFound
                        ? new NotFound(
                            $"{request.Target.Username.Value} was not unbanned because user is not banned.")
                        : error))));
}
