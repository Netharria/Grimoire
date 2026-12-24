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
internal sealed class UpdateSinReasonCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Reason")]
    [Description("Update the reason for a user's sin.")]
    public Task ReasonAsync(
        CommandContext ctx,
        [MinMaxValue(1)]
        [Parameter("sin_id")]
        [Description("The id of the sin to be updated.")]
            SinId sinId,
        [MinMaxLength(maxLength: 1000)]
        [RemainingText]
        [Parameter("reason")]
        [Description("The reason the sin will be updated to.")]
            string reason
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                UpdateReasonRequest.Validate(
                    invocation,
                    new UpdateReasonInput(call, sinId, reason)
                ),
            UpdateReason<CommandRuntime>.Run
        );
}

public sealed record UpdateReasonInput(ModeratorCallInput Call, SinId Sin, string Reason);

public sealed record UpdateReasonRequest
{
    private UpdateReasonRequest(ModeratorCall call, SinId sin, ModerationReason reason)
    {
        this.Call = call;
        this.Sin = sin;
        this.Reason = reason;
    }

    public ModeratorCall Call { get; }
    public SinId Sin { get; }
    public ModerationReason Reason { get; }

    /// <summary>Pure and applicative: the call and a required reason.</summary>
    [Pure]
    public static Validation<Error, UpdateReasonRequest> Validate(
        Invocation invocation,
        UpdateReasonInput input
    ) =>
        (ModeratorCall.Of(invocation, input.Call), ModerationChecks.RequiredReason(input.Reason))
            .Apply((call, reason) => new UpdateReasonRequest(call, input.Sin, reason))
            .As();
}

public static class UpdateReason<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>The new reason becomes the sin's newest; the reply and the log show the previous one too.</summary>
    public static Eff<RT, Reply> Run(UpdateReasonRequest request) =>
        from found in SinLookup<RT>.Find(request.Call.Guild, request.Sin)
        from written in Db<RT>.WriteReturning<bool>(
            SinSql.AddReason(
                request.Call.Guild,
                request.Sin,
                request.Call.Acting.Actor,
                request.Reason,
                request.Call.At
            )
        )
        from _ in Effect.Unless(
            written,
            Eff<RT, Unit>.Fail(new NotFound(SinLookup<RT>.NotFoundMessage))
        )
        from __ in ModerationTelemetry<RT>.Acted(Action)
        select Reply
            .Of(UpdateSinReason.ReasonUpdated(found, request.Call, request.Reason))
            .Logged(request.Call.Guild, GuildLogType.Moderation, request.Call.At);

    public const string Action = "reason";
}

public static class UpdateSinReason
{
    [Pure]
    public static DiscordEmbed ReasonUpdated(
        FoundSin found,
        ModeratorCall call,
        ModerationReason reason
    ) =>
        SinEmbeds
            .WithPrevious(SinEmbeds.Action("Reason updated", found, call, reason), found.Sin.Reason)
            .Build();
}
