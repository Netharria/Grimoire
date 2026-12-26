// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Leveling;

/// <summary>
///     Gives a member every reward they're due and don't hold, on every gain, including a reward role removed by
///     hand. One reward that can't be given never stops the others: refusals are a guild issue, granted rewards are
///     DMed and posted to the reward log, and any other failure fails the step once the rest are done.
/// </summary>
public static class GrantRewards<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IGuildIssueIO>
{
    /// <param name="guildName">The server's name, for the reward DM.</param>
    public static Eff<RT, Unit> Run(
        MemberSnapshot member,
        string guildName,
        Level level,
        DateTimeOffset at
    ) => from given in Give(member, guildName, level, at) from _ in FirstFailure(given) select unit;

    /// <summary>
    ///     As <see cref="Run" />, but returns what came of each due reward instead of failing on the first failure.
    /// </summary>
    public static Eff<RT, Seq<RewardGiven>> Give(
        MemberSnapshot member,
        string guildName,
        Level level,
        DateTimeOffset at
    ) =>
        from rewards in Settings<RT>.Read<LevelRewards>(member.Guild)
        from given in Give(member, guildName, RewardPlan.Due(rewards, level, member.Roles), at)
        select given;

    /// <summary>Nothing due makes no Discord call.</summary>
    private static Eff<RT, Seq<RewardGiven>> Give(
        MemberSnapshot member,
        string guildName,
        Seq<RewardEntry> due,
        DateTimeOffset at
    ) =>
        due.IsEmpty
            ? Eff<RT, Seq<RewardGiven>>.Pure([])
            : from layout in Discord<RT>.GetLayout(member.Guild)
            from given in Each(member, layout, RewardPlan.Of(due, layout))
            from _ in Report(member, guildName, layout, given, at)
            select given;

    private static Eff<RT, Seq<RewardGiven>> Each(
        MemberSnapshot member,
        GuildLayout layout,
        Seq<RewardStep> steps
    ) => steps.Traverse(step => Give(member, layout, step)).As();

    private static Eff<RT, RewardGiven> Give(
        MemberSnapshot member,
        GuildLayout layout,
        RewardStep step
    ) =>
        step is RewardStep.Grant grant
            ? Boundary<RT>
                .Attempt(Discord<RT>.GrantRole(member.Guild, member.User.Id, grant.Role.Id, Reason))
                .Map(answer => RewardGiven.Of(grant, answer, layout.Bot))
            : Eff<RT, RewardGiven>.Pure(
                RewardGiven
                    .Untried(step)
                    .IfNone(() => throw new UnreachableException("A grant is always tried."))
            );

    public const string Reason = "Level reward";

    /// <summary>The issue, the DMs, the post and the counts.</summary>
    private static Eff<RT, Unit> Report(
        MemberSnapshot member,
        string guildName,
        GuildLayout layout,
        Seq<RewardGiven> given,
        DateTimeOffset at
    ) =>
        from _ in Refusals(member.Guild, given)
        from dms in DirectMessages(member, guildName, layout.IconUrl, given)
        from __ in Posted(member, given, at)
        from ___ in LevelingTelemetry<RT>.Rewarded(given.Map(result => result.Result) + dms)
        select unit;

    private static Eff<RT, Unit> Refusals(GuildId guild, Seq<RewardGiven> given) =>
        given.Choose(result =>
            result is RewardGiven.Refused refused
                ? Some((refused.Reward.RoleId, refused.Reason))
                : None
        )
            is var refused
        && refused.IsEmpty
            ? Effect.Done<RT>()
            : GuildIssues<RT>.Report(GuildIssueCatalog.RewardRolesNotGrantable(guild, refused));

    /// <summary>One DM per granted reward with a message. A failed DM is logged and counted, never a failure.</summary>
    private static Eff<RT, Seq<RewardResult>> DirectMessages(
        MemberSnapshot member,
        string guildName,
        Option<string> guildIcon,
        Seq<RewardGiven> given
    ) =>
        given
            .Choose(result =>
                result is RewardGiven.Granted granted
                    ? granted.Reward.RewardMessage.Map(message => (granted, message))
                    : None
            )
            .Traverse(pair =>
                DirectMessage(member, guildName, guildIcon, pair.granted, pair.message)
            )
            .As()
            .Map(results => results.Somes());

    private static Eff<RT, Option<RewardResult>> DirectMessage(
        MemberSnapshot member,
        string guildName,
        Option<string> guildIcon,
        RewardGiven.Granted granted,
        RewardMessage message
    ) =>
        Boundary<RT>
            .Attempt(
                Discord<RT>.SendDirectMessage(
                    member.User.Id,
                    GrantRewards.RewardDm(guildName, guildIcon, granted.Role.Name, message)
                )
            )
            .Bind(sent =>
                sent.Match(
                    _ => Eff<RT, Option<RewardResult>>.Pure(None),
                    error =>
                        Log<RT>
                            .Information(
                                nameof(GrantRewards<RT>),
                                "Could not send the level reward message for role {RoleId}: {Failure}",
                                granted.Reward.RoleId,
                                error.GetType().Name
                            )
                            .Map(_ => Some(RewardResult.DmFailed))
                )
            );

    private static Eff<RT, Unit> Posted(
        MemberSnapshot member,
        Seq<RewardGiven> given,
        DateTimeOffset at
    ) =>
        given.Choose(result => result is RewardGiven.Granted granted ? Some(granted.Role.Id) : None)
            is var roles
        && roles.IsEmpty
            ? Effect.Done<RT>()
            : GuildLogs<RT>.Post(GrantRewards.Earned(member, roles, at));

    private static Eff<RT, Unit> FirstFailure(Seq<RewardGiven> given) =>
        given
            .Choose(result => result is RewardGiven.Failed failed ? Some(failed.Error) : None)
            .Head.Match(Eff<RT, Unit>.Fail, () => Effect.Done<RT>());
}

/// <summary>Which rewards a member is due and what to do with each. Pure.</summary>
public static class RewardPlan
{
    /// <summary>The rewards at or below the level whose role the member doesn't hold, lowest level first.</summary>
    [Pure]
    public static Seq<RewardEntry> Due(
        LevelRewards rewards,
        Level level,
        Seq<RoleId> memberRoles
    ) =>
        toSeq(
            rewards
                .Entries.Where(reward =>
                    reward.RewardLevel <= level
                    && !memberRoles.Exists(role => role == reward.RoleId)
                )
                .OrderBy(reward => reward.RewardLevel)
                .ThenBy(reward => reward.RoleId.Value)
        );

    /// <summary>Each due reward as a grant, a refusal the layout explains, or a missing role.</summary>
    [Pure]
    public static Seq<RewardStep> Of(Seq<RewardEntry> due, GuildLayout layout) =>
        due.Map(reward =>
            layout
                .Roles.Find(role => role.Id == reward.RoleId)
                .Match(
                    role =>
                        RewardRefusals.Of(layout.Bot, role)
                            is var reason
                                and not RewardRefusal.Unknown
                            ? new RewardStep.Refused(reward, reason).As()
                            : new RewardStep.Grant(reward, role).As(),
                    () => new RewardStep.Missing(reward).As()
                )
        );
}

/// <summary>What to do with one due reward.</summary>
public closed record RewardStep
{
    private RewardStep(RewardEntry reward)
    {
        this.Reward = reward;
    }

    public RewardEntry Reward { get; }

    /// <summary>The role exists and nothing in the layout stops the bot giving it.</summary>
    public sealed record Grant(RewardEntry Reward, RoleSnapshot Role) : RewardStep(Reward);

    /// <summary>The layout shows why the bot can't give it.</summary>
    public sealed record Refused(RewardEntry Reward, RewardRefusal Reason) : RewardStep(Reward);

    /// <summary>The role is gone; the role delete event or the weekly scan removes the reward.</summary>
    public sealed record Missing(RewardEntry Reward) : RewardStep(Reward);

    /// <summary>This case as a <see cref="RewardStep" />.</summary>
    public RewardStep As() => this;
}

/// <summary>What came of one reward.</summary>
public closed record RewardGiven
{
    /// <summary>The reward's result tag.</summary>
    public RewardResult Result =>
        this switch
        {
            Granted => RewardResult.Granted,
            Refused => RewardResult.Refused,
            Missing => RewardResult.Missing,
            Failed => RewardResult.Failed,
        };

    /// <summary>A grant's answer: <c>Forbidden</c> is a refusal, <c>NotFound</c> a missing role, anything else a failure.</summary>
    [Pure]
    public static RewardGiven Of(RewardStep.Grant grant, Fin<Unit> answer, MemberSnapshot bot) =>
        answer.Match(
            _ => new Granted(grant.Reward, grant.Role).As(),
            error =>
                error switch
                {
                    Forbidden => new Refused(grant.Reward, RewardRefusals.Of(bot, grant.Role)).As(),
                    NotFound => new Missing(grant.Reward).As(),
                    _ => new Failed(grant.Reward, error).As(),
                }
        );

    /// <summary>A step that wasn't tried.</summary>
    [Pure]
    public static Option<RewardGiven> Untried(RewardStep step) =>
        step switch
        {
            RewardStep.Refused refused => new Refused(refused.Reward, refused.Reason),
            RewardStep.Missing missing => new Missing(missing.Reward),
            RewardStep.Grant => None,
        };

    public sealed record Granted(RewardEntry Reward, RoleSnapshot Role) : RewardGiven;

    public sealed record Refused(RewardEntry Reward, RewardRefusal Reason) : RewardGiven;

    public sealed record Missing(RewardEntry Reward) : RewardGiven;

    public sealed record Failed(RewardEntry Reward, Error Error) : RewardGiven;

    /// <summary>This case as a <see cref="RewardGiven" />.</summary>
    public RewardGiven As() => this;
}

public static class GrantRewards
{
    /// <summary>The reward log's post: every role granted at once, in one line.</summary>
    [Pure]
    public static GuildLogMessage Earned(
        MemberSnapshot member,
        Seq<RoleId> granted,
        DateTimeOffset at
    ) =>
        GuildLogMessage.Text(
            member.Guild,
            GuildLogType.LevelRewards,
            at,
            $"{MentionText.Of(member.User.Id)} has earned "
                + string.Join(' ', granted.Map(MentionText.Of)),
            GrimoireColor.DarkPurple,
            member.User.Username.Value,
            $"{member.User.Id.Value}"
        );

    /// <summary>The DM sent with a reward that has a message. A typed <c>\n</c> becomes a line break.</summary>
    [Pure]
    public static DiscordMessageBuilder RewardDm(
        string guildName,
        Option<string> guildIcon,
        string roleName,
        RewardMessage message
    ) =>
        new DiscordMessageBuilder().AddEmbed(
            new DiscordEmbedBuilder()
                .WithAuthor(
                    $"Congratulations on earning {roleName}!",
                    iconUrl: guildIcon.Match(url => url, () => (string?)null)
                )
                .WithFooter($"Message from the moderators of {guildName}.")
                .WithDescription(message.Value.Replace("\\n", "\n", StringComparison.Ordinal))
        );
}
