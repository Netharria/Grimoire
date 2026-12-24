// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Leveling.Rewards;

internal partial class RewardCommands
{
    [UsedImplicitly]
    [Command("View")]
    [Description("Displays all rewards on this server.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    public Task ViewAsync(CommandContext ctx) =>
        runner.Run(
            ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            ViewRewards<CommandRuntime>.Run
        );
}

/// <summary><c>/Rewards View</c>: the cached document as pages, one line per reward by level.</summary>
public static class ViewRewards<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        Settings<RT>.Read<LevelRewards>(call.Guild).Map(ViewRewards.Render);
}

/// <summary>The view's rendering. Pure.</summary>
public static class ViewRewards
{
    [Pure]
    public static Reply Render(LevelRewards rewards) =>
        rewards.Roles.IsEmpty
            ? Reply.Of(GrimoireColor.DarkPurple, Empty, Title)
            : Reply.Pages(
                GrimoireColor.DarkPurple,
                Title,
                TextPages.Of(Lines(rewards)).Map(page => page.TrimEnd('\n'))
            );

    public const string Title = "Rewards";
    public const string Empty = "This server does not have any rewards.";

    /// <summary>One line per reward, by level, with the role as a mention.</summary>
    [Pure]
    public static Seq<string> Lines(LevelRewards rewards) =>
        toSeq(
            rewards
                .Entries.OrderBy(reward => reward.RewardLevel)
                .ThenBy(reward => reward.RoleId.Value)
                .Select(reward =>
                    $"Level:{reward.RewardLevel} Role:{MentionText.Of(reward.RoleId)}"
                    + reward
                        .RewardMessage.Map(message => $" Reward Message: {message.Value}")
                        .IfNone("")
                    + "\n"
                )
        );
}
