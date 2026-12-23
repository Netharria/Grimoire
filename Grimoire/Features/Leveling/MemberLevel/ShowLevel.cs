// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using Grimoire.Features.Shared;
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

namespace Grimoire.Features.Leveling.MemberLevel;

/// <summary>
///     <c>/Level</c>: a member's XP, level, progress and next reward. Public for a moderator or in the user-command
///     channel.
/// </summary>
[RequireGuild]
[ModuleGate(Module.Leveling)]
internal sealed class LevelCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Level")]
    [Description("Gets the leveling details for the user.")]
    public Task LevelAsync(
        CommandContext ctx,
        [Parameter("user")]
        [Description("User to get details from. Blank will return your info.")]
            DiscordUser? user = null
    ) =>
        runner.Run(
            ctx,
            UserCommandPrivacy<CommandRuntime>.Of,
            invocation => LevelRequest.Validate(invocation, UserSnapshot.From(user ?? ctx.User)),
            ShowLevel<CommandRuntime>.Run
        );
}

/// <summary>Whose level to show: the given user, or the invoker.</summary>
public sealed record LevelRequest
{
    private LevelRequest(GuildId guild, UserSnapshot target)
    {
        Guild = guild;
        Target = target;
    }

    public GuildId Guild { get; }

    /// <summary>The user as the option or the invoker carried them: what shows when they're no longer a member.</summary>
    public UserSnapshot Target { get; }

    [Pure]
    public static Validation<Error, LevelRequest> Validate(
        Invocation invocation,
        UserSnapshot target
    ) =>
        invocation.Guild.Match(
            guild => Success<Error, LevelRequest>(new LevelRequest(guild, target)),
            () => Fail<Error, LevelRequest>(new Invalid("This command only works in a server."))
        );
}

/// <summary><c>/Level</c>: the sum, the member, the server and the settings, then the embed.</summary>
public static class ShowLevel<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ILogIO>
{
    public static Eff<RT, Reply> Run(LevelRequest request) =>
        from total in Db<RT>.QuerySingle<long>(XpSql.Total(request.Guild, request.Target.Id))
        from member in Discord<RT>.FindMember(request.Guild, request.Target.Id)
        from guild in Discord<RT>.GetGuild(request.Guild)
        from layout in Discord<RT>.GetLayout(request.Guild)
        from leveling in Settings<RT>.Read<LevelingConfig>(request.Guild)
        from rewards in Boundary<RT>.Attempt(Settings<RT>.Read<LevelRewards>(request.Guild))
        select Reply.Of(
            ShowLevel.Embed(
                request.Target,
                member,
                guild,
                layout,
                XpTotal.FromSum(total),
                leveling.Resolve().Curve,
                rewards.ToOption()
            )
        );
}

/// <summary>The next reward and the embed. Pure.</summary>
public static class ShowLevel
{
    /// <summary>
    ///     The member's colour, display name and avatar, or, for a user who left, their username and avatar in
    ///     Blurple. Next Reward is "Unavailable" when the rewards couldn't be read.
    /// </summary>
    [Pure]
    public static DiscordEmbed Embed(
        UserSnapshot target,
        Option<MemberSnapshot> member,
        GuildSnapshot guild,
        GuildLayout layout,
        XpTotal total,
        LevelCurve curve,
        Option<LevelRewards> rewards
    )
    {
        var progress = curve.ToNext(total);
        var (colour, name, avatar) = member.Match(
            present =>
                (
                    present.Colour.Value == 0 ? DiscordColor.Blurple : present.Colour,
                    present.DisplayName,
                    present.AvatarUrl
                ),
            () => (DiscordColor.Blurple, target.Username.Value, target.AvatarUrl)
        );
        return new DiscordEmbedBuilder()
            .WithColor(colour)
            .WithTitle($"Level and EXP for {name}")
            .AddField("XP", $"{total.Value}", true)
            .AddField("Level", $"{progress.Level}", true)
            .AddField("Progress", $"{progress.Into}/{progress.Span}", true)
            .AddField("Next Reward", NextRewardText(rewards, progress.Level, layout), true)
            .WithThumbnail(avatar)
            .WithFooter(guild.Name, layout.IconUrl.Match(url => url, () => (string?)null))
            .Build();
    }

    [Pure]
    private static string NextRewardText(
        Option<LevelRewards> rewards,
        Level level,
        GuildLayout layout
    ) =>
        rewards.Match(
            read =>
                NextReward
                    .Of(read, level, layout)
                    .Match(
                        reward =>
                            $"{MentionText.Of(reward.RoleId)}\n at level {reward.RewardLevel}",
                        () => "None"
                    ),
            () => "Unavailable"
        );
}

/// <summary>The reward to show next. Pure.</summary>
public static class NextReward
{
    /// <summary>The lowest reward above <paramref name="level" /> whose role still exists; None when there's none.</summary>
    [Pure]
    public static Option<RewardEntry> Of(LevelRewards rewards, Level level, GuildLayout layout) =>
        toSeq(
            rewards
                .Entries.Where(reward =>
                    reward.RewardLevel > level
                    && layout.Roles.Exists(role => role.Id == reward.RoleId)
                )
                .OrderBy(reward => reward.RewardLevel)
                .ThenBy(reward => reward.RoleId.Value)
        ).Head;
}
