// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Leveling.Rewards;

internal partial class RewardCommands
{
    [UsedImplicitly]
    [Command("Add")]
    [Description("Adds or updates rewards for the server.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    public Task AddAsync(
        CommandContext ctx,
        [Parameter("role")] [Description("The role to be added as a reward.")] DiscordRole role,
        [MinMaxValue(RewardEntry.MinimumLevel, int.MaxValue)]
        [Parameter("level")]
        [Description("The level the reward is awarded at.")]
            int level,
        [MinMaxLength(maxLength: 4096)]
        [RemainingText]
        [Parameter("message")]
        [Description(
            "The message to send to users when they earn a reward. Discord Markdown applies."
        )]
            string? message = null
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                AddRewardRequest.Validate(
                    invocation,
                    new AddRewardInput(
                        call,
                        RoleSnapshot.From(ctx.RequiredGuild.GetGuildId(), role),
                        level,
                        message
                    )
                ),
            AddReward<CommandRuntime>.Run
        );
}

/// <summary>The command's arguments, as the shell copied them. Unchecked.</summary>
public sealed record AddRewardInput(
    ModeratorCallInput Call,
    RoleSnapshot Role,
    int Level,
    string? Message
);

/// <summary>A reward that may be stored. Only <see cref="Validate" /> makes one.</summary>
public sealed record AddRewardRequest
{
    private AddRewardRequest(ModeratorCall call, RoleSnapshot role, RewardEntry reward)
    {
        this.Call = call;
        this.Role = role;
        this.Reward = reward;
    }

    public ModeratorCall Call { get; }
    public RoleSnapshot Role { get; }
    public RewardEntry Reward { get; }

    /// <summary>
    ///     Pure and applicative once the call is read: the level, the message, a role the invoker could give by hand,
    ///     and a role the bot can give (not @everyone, with Manage Roles, not managed, below the bot's highest role).
    /// </summary>
    public static Validation<Error, AddRewardRequest> Validate(
        Invocation invocation,
        AddRewardInput input
    ) =>
        ModeratorCall
            .Of(invocation, input.Call)
            .Bind(call =>
                (
                    InvokerRank.CanGive(call.Acting, input.Role),
                    Grantable(call.Acting.Bot, input.Role),
                    RewardMessage
                        .CreateIfNotNull(input.Message)
                        .Bind(message => RewardEntry.Create(input.Role.Id, input.Level, message))
                )
                    .Apply((_, role, reward) => new AddRewardRequest(call, role, reward))
                    .As()
            );

    /// <summary>The role, or why the bot can't give it.</summary>
    [Pure]
    public static Validation<Error, RoleSnapshot> Grantable(
        MemberSnapshot bot,
        RoleSnapshot role
    ) =>
        RewardRefusals.Of(bot, role) switch
        {
            RewardRefusal.Unknown => Success<Error, RoleSnapshot>(role),
            var refusal => Fail<Error, RoleSnapshot>(new Invalid(Refusal(bot, role, refusal))),
        };

    /// <summary>The refusal's wording.</summary>
    [Pure]
    public static string Refusal(MemberSnapshot bot, RoleSnapshot role, RewardRefusal refusal) =>
        refusal switch
        {
            RewardRefusal.Everyone => "@everyone can't be a reward: every member already has it.",
            RewardRefusal.NoManageRoles =>
                $"I can't give {MentionText.Of(role.Id)}: I don't have **Manage Roles**.",
            RewardRefusal.Managed =>
                "That role is managed by an integration, such as a bot or Server Booster, so it can't be given out.",
            _ =>
                $"{bot.DisplayName} will not be able to apply this reward role because the role has the same or a "
                    + "higher rank than it does.",
        };
}

/// <summary>
///     <c>/Rewards Add</c>: one write, then the reply; a change is posted to the mod log, an unchanged reward isn't.
/// </summary>
public static class AddReward<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(AddRewardRequest request) =>
        Settings<RT>
            .Update<LevelRewards, RewardChange>(request.Call, rewards =>
                Fin.Succ(rewards.Set(request.Reward))
            )
            .Map(write => AddReward.Render(request, write));
}

/// <summary>The command's wording. Pure.</summary>
public static class AddReward
{
    [Pure]
    public static Reply Render(AddRewardRequest request, Write<RewardChange> write)
    {
        var reply = Describe(
            write,
            MentionText.Of(request.Role.Id),
            MentionText.Of(request.Call.Acting.Moderator),
            request.Reward.RewardLevel
        );
        return reply.Log.Match(
            log =>
                Reply
                    .Of(reply.Color, reply.Reply)
                    .Logged(
                        GuildLogMessage.Text(
                            request.Call.Guild,
                            GuildLogType.Moderation,
                            request.Call.At,
                            log,
                            GrimoireColor.DarkPurple
                        )
                    ),
            () => Reply.Of(reply.Color, reply.Reply)
        );
    }

    /// <summary>Words what the command did. For a moved reward, it says members who have it keep it.</summary>
    [Pure]
    public static AddReply Describe(
        Write<RewardChange> write,
        string role,
        string moderator,
        Level level
    ) =>
        write.Match(
            change =>
                change switch
                {
                    RewardChange.Added => new AddReply(
                        GrimoireColor.Green,
                        $"{role} is now a reward at level {level}.",
                        $"{moderator} added {role} as a reward at level {level}."
                    ),
                    RewardChange.Moved moved => new AddReply(
                        GrimoireColor.Green,
                        $"{role} moved from level {moved.FromLevel} to level {level}. Members who already have it keep it.",
                        $"{moderator} moved the {role} reward from level {moved.FromLevel} to level {level}."
                    ),
                    RewardChange.MessageChanged => new AddReply(
                        GrimoireColor.Green,
                        $"Updated the message for the {role} reward (level {level}).",
                        $"{moderator} updated the message for the {role} reward (level {level})."
                    ),
                    RewardChange.Unchanged => Unchanged(role, level),
                },
            () => Unchanged(role, level)
        );

    private static AddReply Unchanged(string role, Level level) =>
        new(GrimoireColor.Yellow, $"{role} is already a reward at level {level}.", None);
}

/// <summary>The reply to <c>/Rewards Add</c>, and the mod log line when something changed.</summary>
public sealed record AddReply(DiscordColor Color, string Reply, Option<string> Log);
