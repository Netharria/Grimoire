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
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation.Sins;

[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequireUserGuildPermissions(DiscordPermission.ManageMessages)]
internal sealed class PardonSinCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Pardon")]
    [Description("Pardon a user's sin. This leaves the sin in the logs but marks it as pardoned.")]
    public Task PardonAsync(
        CommandContext ctx,
        [MinMaxValue(1)]
        [Parameter("sin_id")]
        [Description("The id of the sin to be pardoned.")]
            SinId sinId,
        [MinMaxLength(maxLength: 1000)]
        [RemainingText]
        [Parameter("reason")]
        [Description("The reason the sin is getting pardoned.")]
            string reason
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                PardonRequest.Validate(invocation, new PardonInput(call, sinId, reason)),
            Pardon<CommandRuntime>.Run
        );
}

public sealed record PardonInput(ModeratorCallInput Call, SinId Sin, string Reason);

public sealed record PardonRequest
{
    private PardonRequest(ModeratorCall call, SinId sin, ModerationReason reason)
    {
        this.Call = call;
        this.Sin = sin;
        this.Reason = reason;
    }

    /// <summary>The call's time is the pardon's (or the added reason's), the reply's and the log's.</summary>
    public ModeratorCall Call { get; }

    public SinId Sin { get; }
    public ModerationReason Reason { get; }

    /// <summary>Pure and applicative: the call and a required reason.</summary>
    [Pure]
    public static Validation<Error, PardonRequest> Validate(
        Invocation invocation,
        PardonInput input
    ) =>
        (ModeratorCall.Of(invocation, input.Call), ModerationChecks.RequiredReason(input.Reason))
            .Apply((call, reason) => new PardonRequest(call, input.Sin, reason))
            .As();
}

public static class Pardon<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>
    ///     The first pardon records who and when; a later one only adds a reason. The lookup gives the reply its
    ///     previous reason; the write checks the guild again, so a sin forgotten in between is <c>NotFound</c>.
    /// </summary>
    public static Eff<RT, Reply> Run(PardonRequest request) =>
        from found in SinLookup<RT>.Find(request.Call.Guild, request.Sin)
        from written in Db<RT>.WriteReturning<SinSql.PardonRow>(
            SinSql.Pardon(
                request.Call.Guild,
                request.Sin,
                request.Call.Acting.Moderator,
                request.Reason,
                request.Call.At
            )
        )
        from _ in Effect.Unless(
            written.Found,
            Eff<RT, Unit>.Fail(new NotFound(SinLookup<RT>.NotFoundMessage))
        )
        from __ in ModerationTelemetry<RT>.Acted(Action)
        from ___ in Telemetry<RT>.Tag(
            Tags.Of((ModerationTelemetry.PardonFirst, written.First ? "true" : "false"))
        )
        select ReplyOf(request, found, written.First);

    public const string Action = "pardon";

    [Pure]
    private static Reply ReplyOf(PardonRequest request, FoundSin found, bool first) =>
        first
            ? Reply
                .Of(SinEmbeds.Pardoned(found, request.Call, request.Reason, true))
                .Logged(request.Call.Guild, GuildLogType.Moderation, request.Call.At)
            : Reply
                .Of(SinEmbeds.Pardoned(found, request.Call, request.Reason, false))
                .Logged(
                    GuildLogMessage.Embed(
                        request.Call.Guild,
                        GuildLogType.Moderation,
                        request.Call.At,
                        PardonSin.PardonChanged(found, request.Call, request.Reason)
                    )
                );
}

public static class PardonSin
{
    /// <summary>The re-pardon's log: headed "Pardon reason changed", with the old reason and the new.</summary>
    [Pure]
    public static DiscordEmbed PardonChanged(
        FoundSin found,
        ModeratorCall call,
        ModerationReason reason
    ) =>
        SinEmbeds
            .WithPrevious(
                SinEmbeds.Action("Pardon reason changed", found, call, reason),
                found.Sin.Pardon.Bind(p => p.Reason)
            )
            .Build();
}
