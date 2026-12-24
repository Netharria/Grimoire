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
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation.Sins;

[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequireUserGuildPermissions(DiscordPermission.ManageMessages)]
internal sealed class ForgetSinCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Forget")]
    [Description("Forget a user's sin. This will permanently remove the sin from the bots memory.")]
    public Task ForgetAsync(
        CommandContext ctx,
        [MinMaxValue(1)]
        [Parameter("sin_id")]
        [Description("The id of the sin to be forgotten.")]
            SinId sinId
    ) =>
        runner.Run(
            ctx,
            (invocation, call) => ForgetRequest.Validate(invocation, new ForgetInput(call, sinId)),
            Forget<CommandRuntime>.Run
        );
}

public sealed record ForgetInput(ModeratorCallInput Call, SinId Sin);

public sealed record ForgetRequest
{
    private ForgetRequest(ModeratorCall call, SinId sin)
    {
        this.Call = call;
        this.Sin = sin;
    }

    public ModeratorCall Call { get; }
    public SinId Sin { get; }

    [Pure]
    public static Validation<Error, ForgetRequest> Validate(
        Invocation invocation,
        ForgetInput input
    ) => ModeratorCall.Of(invocation, input.Call).Map(call => new ForgetRequest(call, input.Sin));
}

public static class Forget<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>
    ///     Refuses a mute that's still in force. The delete cascades.
    /// </summary>
    public static Eff<RT, Reply> Run(ForgetRequest request) =>
        from found in SinLookup<RT>.Find(request.Call.Guild, request.Sin)
        from _ in Effect.When(found.MuteInForce, Eff<RT, Unit>.Fail(new Invalid(MuteInForce)))
        from deleted in Db<RT>.Execute(SinSql.Forget(request.Call.Guild, request.Sin))
        from __ in Effect.When(
            deleted == 0,
            Eff<RT, Unit>.Fail(new NotFound(SinLookup<RT>.NotFoundMessage))
        )
        from ___ in ModerationTelemetry<RT>.Acted(Action)
        select Reply
            .Of(ForgetSin.Forgotten(found, request.Call))
            .Logged(request.Call.Guild, GuildLogType.Moderation, request.Call.At);

    public const string MuteInForce =
        "This sin's mute is still in force. Use `/Unmute` first, then forget it.";

    public const string Action = "forget";
}

public static class ForgetSin
{
    /// <summary>Says the public post stays when the sin was published.</summary>
    [Pure]
    public static DiscordEmbed Forgotten(FoundSin found, ModeratorCall call)
    {
        var embed = ModerationEmbeds.Action(
            "Sin forgotten",
            found.Sin.User,
            found.Sin.Id,
            Some<ModerationActor>(call.Acting.Actor),
            None,
            None,
            GrimoireColor.Green,
            call.At
        );
        return (found.Published ? embed.WithDescription(PublishedPostStays) : embed).Build();
    }

    public const string PublishedPostStays =
        "Its post in the public ban log stays; delete it there if needed.";
}
