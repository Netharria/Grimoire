// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Leveling.Rewards;

internal partial class RewardCommands
{
    [UsedImplicitly]
    [Command("Remove")]
    [Description("Removes a reward from the server.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    public Task RemoveAsync(
        CommandContext ctx,
        [Parameter("role")] [Description("The role to be removed as a reward.")] DiscordRole role
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                ModeratorCall
                    .Of(invocation, call)
                    .Map(validated => new RemoveRewardRequest(validated, role.GetRoleId())),
            RemoveReward<CommandRuntime>.Run
        );
}

/// <summary>The reward to remove: a role, which may already be deleted.</summary>
public sealed record RemoveRewardRequest(ModeratorCall Call, RoleId Role);

/// <summary>
///     <c>/Rewards Remove</c>: one write. A role that isn't a reward is refused; a removal is replied and posted to the
///     mod log.
/// </summary>
public static class RemoveReward<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(RemoveRewardRequest request) =>
        from write in Settings<RT>.Update<LevelRewards, Set<RoleId>>(request.Call, rewards =>
            Fin.Succ(rewards.Remove([request.Role]))
        )
        from reply in Replied(request, write)
        select reply;

    private static Eff<RT, Reply> Replied(RemoveRewardRequest request, Write<Set<RoleId>> write) =>
        write.Match(
            _ => Eff<RT, Reply>.Pure(RemoveReward.Removed(request)),
            () => Eff<RT, Reply>.Fail(new NotFound(RemoveReward.NotAReward(request.Role)))
        );
}

/// <summary>The command's wording. Pure.</summary>
public static class RemoveReward
{
    [Pure]
    public static string NotAReward(RoleId role) =>
        $"Did not find a saved reward for {MentionText.Of(role)}.";

    [Pure]
    public static Reply Removed(RemoveRewardRequest request)
    {
        var line =
            $"{MentionText.Of(request.Call.Acting.Moderator)} removed "
            + $"{MentionText.Of(request.Role)} reward";
        return Reply
            .Of(GrimoireColor.DarkPurple, line)
            .Logged(
                GuildLogMessage.Text(
                    request.Call.Guild,
                    GuildLogType.Moderation,
                    request.Call.At,
                    line,
                    GrimoireColor.DarkPurple
                )
            );
    }
}
