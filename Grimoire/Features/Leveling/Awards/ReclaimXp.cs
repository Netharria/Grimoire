// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using DSharpPlus.Commands.Trees;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Leveling.Awards;

/// <summary><c>/Reclaim</c>: needs Manage Messages; works on a user who left.</summary>
[RequireGuild]
[ModuleGate(Module.Leveling)]
internal sealed class ReclaimXpCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Reclaim")]
    [Description("Takes away xp from user.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageMessages)]
    public Task ReclaimAsync(
        CommandContext ctx,
        [Parameter("user")] [Description("The user to take xp from.")] DiscordUser user,
        [Parameter("option")]
        [Description("Select either to take all of their xp or a specific amount.")]
        [SlashChoiceProvider<ReclaimChoices>]
            ReclaimLead option,
        [MinMaxValue(0)]
        [Parameter("amount")]
        [Description("The amount of xp to take.")]
            int amount = 0
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                ReclaimRequest.Validate(
                    invocation,
                    new ReclaimInput(call, UserSnapshot.From(user), option, amount)
                ),
            ReclaimXp<CommandRuntime>.Run
        );
}

/// <summary>The command's arguments, as the shell copied them. Unchecked.</summary>
public sealed record ReclaimInput(
    ModeratorCallInput Call,
    UserSnapshot User,
    ReclaimLead Lead,
    long Amount
);

/// <summary>A reclaim that may run. Only <see cref="Validate" /> makes one.</summary>
public sealed record ReclaimRequest
{
    /// <summary>
    ///     Pure. All ignores the amount; Amount needs one above 0, from text's number or slash's option.
    /// </summary>
    [Pure]
    public static Validation<Error, ReclaimRequest> Validate(
        Invocation invocation,
        ReclaimInput input
    ) =>
        ModeratorCall
            .Of(invocation, input.Call)
            .Bind(call =>
                AmountOf(input.Lead, input.Amount)
                    .Map(amount => new ReclaimRequest(call, input.User, amount))
            );

    private ReclaimRequest(ModeratorCall call, UserSnapshot user, ReclaimAmount amount)
    {
        this.Call = call;
        this.User = user;
        this.Amount = amount;
    }

    public ModeratorCall Call { get; }
    public UserSnapshot User { get; }
    public ReclaimAmount Amount { get; }

    [Pure]
    public static Validation<Error, ReclaimAmount> AmountOf(ReclaimLead lead, long amount) =>
        lead.Unreadable
            ? Fail<Error, ReclaimAmount>(new Invalid(Unreadable))
            : AmountOf(lead.Option, lead.Amount.IfNone(amount));

    public const string AmountMissing = "Specify an amount greater than 0";
    public const string Unreadable = "Use `!reclaim @user all` or `!reclaim @user <amount>`.";

    [Pure]
    public static Validation<Error, ReclaimAmount> AmountOf(XpOption option, long amount) =>
        option == XpOption.All ? Success<Error, ReclaimAmount>(new ReclaimAmount.All())
        : amount <= 0 ? Fail<Error, ReclaimAmount>(new Invalid(AmountMissing))
        : PositiveXpAmount.Create(amount).Map(xp => new ReclaimAmount.UpTo(xp).As());
}

/// <summary>How much <c>/Reclaim</c> takes: everything, or up to an amount.</summary>
public closed record ReclaimAmount
{
    /// <summary>The amount, or None for all of it.</summary>
    public Option<PositiveXpAmount> Limit =>
        this switch
        {
            UpTo upTo => upTo.Amount,
            All => None,
        };

    public sealed record All : ReclaimAmount;

    public sealed record UpTo(PositiveXpAmount Amount) : ReclaimAmount;

    /// <summary>This case as a <see cref="ReclaimAmount" />.</summary>
    public ReclaimAmount As() => this;
}

/// <summary>
///     <c>/Reclaim</c>: one transaction under the member's reclaim lock takes at most what they have; of two reclaims at
///     once, the second sees what the first left. Reward roles are kept.
/// </summary>
public static class ReclaimXp<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>
{
    public static Eff<RT, Reply> Run(ReclaimRequest request) =>
        from taken in Db<RT>.Transaction(session =>
            from _ in session.Execute(XpSql.ReclaimLock(request.Call.Guild, request.User.Id))
            from taken in session.QuerySingle<long>(
                XpSql.Reclaim(
                    request.Call.Guild,
                    request.User.Id,
                    request.Amount.Limit,
                    request.Call.At,
                    request.Call.Acting.Actor
                )
            )
            select taken
        )
        from _ in Effect.When(
            taken <= 0,
            Eff<RT, Unit>.Fail(new NotFound(ReclaimXp.NothingToTake(request)))
        )
        from __ in LevelingTelemetry<RT>.Adjusted("reclaim", false)
        select ReclaimXp.Render(request, taken);
}

/// <summary>The command's wording. Pure.</summary>
public static class ReclaimXp
{
    [Pure]
    public static string NothingToTake(ReclaimRequest request) =>
        $"{MentionText.Of(request.User.Id)} has no xp to take.";

    [Pure]
    public static Reply Render(ReclaimRequest request, long taken)
    {
        var user = MentionText.Of(request.User.Id);
        return Reply
            .Of(GrimoireColor.DarkPurple, $"{taken} xp has been taken from {user}.")
            .Logged(
                GuildLogMessage.Text(
                    request.Call.Guild,
                    GuildLogType.Moderation,
                    request.Call.At,
                    $"{taken} xp has been taken from {user} by {MentionText.Of(request.Call.Acting.Moderator)}.",
                    GrimoireColor.Purple
                )
            );
    }
}
