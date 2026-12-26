// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Leveling.Awards;

/// <summary><c>/Award</c>: needs Manage Messages and a member; no rank check.</summary>
[RequireGuild]
[ModuleGate(Module.Leveling)]
internal sealed class AwardXpCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Award")]
    [Description("Awards a user some xp.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageMessages)]
    public Task AwardAsync(
        CommandContext ctx,
        [Parameter("user")] [Description("The user to award xp.")] DiscordMember user,
        [MinMaxValue(1)] [Parameter("xp")] [Description("The amount of xp to grant.")] int xpToAward
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                AwardRequest.Validate(
                    invocation,
                    new AwardInput(call, MemberSnapshot.From(user), xpToAward)
                ),
            AwardXp<CommandRuntime>.Run
        );
}

/// <summary>The command's arguments, as the shell copied them. Unchecked.</summary>
public sealed record AwardInput(ModeratorCallInput Call, MemberSnapshot Member, long Xp);

/// <summary>An award that may be recorded. Only <see cref="Validate" /> makes one.</summary>
public sealed record AwardRequest
{
    private AwardRequest(ModeratorCall call, MemberSnapshot member, PositiveXpAmount xp)
    {
        this.Call = call;
        this.Member = member;
        this.Xp = xp;
    }

    public ModeratorCall Call { get; }
    public MemberSnapshot Member { get; }
    public PositiveXpAmount Xp { get; }

    public XpEntry.Awarded Entry =>
        new(
            this.Call.Guild,
            this.Member.User.Id,
            this.Call.At,
            this.Xp,
            this.Call.Acting.Moderator
        );

    [Pure]
    public static Validation<Error, AwardRequest> Validate(
        Invocation invocation,
        AwardInput input
    ) =>
        ModeratorCall
            .Of(invocation, input.Call)
            .Bind(call =>
                PositiveXpAmount
                    .Create(input.Xp)
                    .Map(xp => new AwardRequest(call, input.Member, xp))
            );
}

/// <summary>
///     <c>/Award</c>: one write; then the level-up post when it reached a level, and the rewards due at the new total.
///     Once the XP is recorded nothing fails the command: a reward that can't be given is named in the reply.
/// </summary>
public static class AwardXp<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IGuildIssueIO>
{
    public const string Collided =
        "Another XP entry was recorded for them at the same moment, so nothing was awarded. Run the command again.";

    public static Eff<RT, Reply> Run(AwardRequest request) =>
        from leveling in Settings<RT>.Read<LevelingConfig>(request.Call.Guild)
        from awarding in Db<RT>.WriteReturning<XpSql.Awarding>(XpSql.Award(request.Entry))
        from _ in Effect.Unless(awarding.Recorded, Eff<RT, Unit>.Fail(new Invalid(Collided)))
        from reply in Awarded(request, leveling.Resolve().Curve, XpTotal.FromSum(awarding.Before))
        select reply;

    private static Eff<RT, Reply> Awarded(AwardRequest request, LevelCurve curve, XpTotal before) =>
        from reached in Eff<RT, Option<Level>>.Pure(curve.Reached(before, before + request.Xp))
        from _ in Effect.ForSome(reached, Announced(request))
        from given in Rewards(request, curve.LevelAt(before + request.Xp))
        from __ in LevelingTelemetry<RT>.Adjusted("award", reached.IsSome)
        select AwardXp.Render(request, reached, given);

    /// <summary>The level-up post; a failure is logged, never the command's.</summary>
    private static Func<Level, Eff<RT, Unit>> Announced(AwardRequest request) =>
        level =>
            Boundary<RT>
                .Attempt(AnnounceLevel<RT>.Run(request.Member, level, request.Call.At))
                .Bind(posted =>
                    posted.Match(
                        _ => Effect.Done<RT>(),
                        error =>
                            Log<RT>.Warning(
                                nameof(AwardXp<RT>),
                                None,
                                "Could not post the level-up of an award: {Failure}",
                                error.Message
                            )
                    )
                );

    /// <summary>What came of each due reward; None when the rewards couldn't be checked at all.</summary>
    private static Eff<RT, Option<Seq<RewardGiven>>> Rewards(AwardRequest request, Level level) =>
        Boundary<RT>
            .Attempt(
                GrantRewards<RT>.Give(
                    request.Member,
                    request.Call.GuildName,
                    level,
                    request.Call.At
                )
            )
            .Bind(given =>
                given.Match(
                    results => Failures(results).Map(_ => Some(results)),
                    error =>
                        Log<RT>
                            .Warning(
                                nameof(AwardXp<RT>),
                                None,
                                "Could not check the rewards of an award: {Failure}",
                                error.Message
                            )
                            .Map(_ => Option<Seq<RewardGiven>>.None)
                )
            );

    private static Eff<RT, Unit> Failures(Seq<RewardGiven> results) =>
        results
            .Choose(result => result is RewardGiven.Failed failed ? Some(failed) : None)
            .Traverse(failed =>
                Log<RT>.Warning(
                    nameof(AwardXp<RT>),
                    None,
                    "Could not give reward role {RoleId} for an award: {Failure}",
                    failed.Reward.RoleId,
                    failed.Error.Message
                )
            )
            .As()
            .Map(_ => unit);
}

/// <summary>The command's wording. Pure.</summary>
public static class AwardXp
{
    [Pure]
    public static Reply Render(
        AwardRequest request,
        Option<Level> reached,
        Option<Seq<RewardGiven>> given
    )
    {
        var member = MentionText.Of(request.Member.User.Id);
        var lines =
            Seq($"{member} has been awarded {request.Xp.Value} xp.")
            + reached.Map(level => $"Now level {level}.").ToSeq()
            + given.Match(NotGiven, () =>
                Seq(
                    "Their rewards couldn't be checked; they'll get any that are due "
                        + "with their next earned XP."
                )
            );
        return Reply
            .Of(GrimoireColor.DarkPurple, string.Join('\n', lines))
            .Logged(
                GuildLogMessage.Text(
                    request.Call.Guild,
                    GuildLogType.Moderation,
                    request.Call.At,
                    $"{member} has been awarded {request.Xp.Value} xp by "
                        + $"{MentionText.Of(request.Call.Acting.Moderator)}.",
                    GrimoireColor.Purple
                )
            );
    }

    /// <summary>One line naming the reward roles that weren't given, if any.</summary>
    [Pure]
    private static Seq<string> NotGiven(Seq<RewardGiven> given) =>
        given.Choose(result =>
            result switch
            {
                RewardGiven.Refused refused => Some(refused.Reward.RoleId),
                RewardGiven.Failed failed => Some(failed.Reward.RoleId),
                RewardGiven.Granted or RewardGiven.Missing => None,
            }
        )
            is var roles
        && roles.IsEmpty
            ? []
            : Seq(
                $"I couldn't give the reward {(roles.Count == 1 ? "role" : "roles")} "
                    + $"{string.Join(' ', roles.Map(MentionText.Of))}."
            );
}
