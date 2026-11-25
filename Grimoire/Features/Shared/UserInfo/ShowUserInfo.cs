// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using Grimoire.Features.Moderation;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Shared.UserInfo;

/// <summary>No module gate: each section checks its own module, so the profile shows with every module off.</summary>
[RequireGuild]
[RequireUserGuildPermissions(DiscordPermission.ManageMessages)]
internal sealed class UserInfoCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("UserInfo")]
    [Description("Get information about a user.")]
    public Task GetUserInfo(CommandContext ctx,
        [Parameter("user")] [Description("The user to get the information of.")]
        DiscordUser user)
        => runner.Run(ctx,
            invocation => UserInfoRequest.Validate(invocation,
                new UserInfoInput(ModeratorCallInput.From(ctx), UserSnapshot.From(user), Optional(user.BannerColor))),
            ShowUserInfo<CommandRuntime>.Run);
}

/// <summary>The banner colour is the profile's colour for someone who isn't in the server.</summary>
public sealed record UserInfoInput(ModeratorCallInput Call, UserSnapshot Target, Option<DiscordColor> BannerColour);

public sealed record UserInfoRequest
{
    private UserInfoRequest(ModeratorCall call, UserSnapshot target, Option<DiscordColor> bannerColour)
    {
        this.Call = call;
        this.Target = target;
        this.BannerColour = bannerColour;
    }

    public ModeratorCall Call { get; }
    public UserSnapshot Target { get; }
    public Option<DiscordColor> BannerColour { get; }

    [System.Diagnostics.Contracts.Pure]
    public static Validation<Error, UserInfoRequest> Validate(Invocation invocation, UserInfoInput input) =>
        ModeratorCall.Of(invocation, input.Call)
            .Map(call => new UserInfoRequest(call, input.Target, input.BannerColour));
}

/// <summary>What the embed's header shows (SIN-15). A member's comes from the guild; anyone else's from their account.</summary>
public sealed record Profile(DiscordColor Colour, string Name, string AvatarUrl, Option<DateTimeOffset> JoinedAt,
    Seq<RoleId> Roles)
{
    [System.Diagnostics.Contracts.Pure]
    public static Profile Of(UserSnapshot user, Option<DiscordColor> bannerColour, Option<MemberSnapshot> member) =>
        member.Match(
            Some: found => new Profile(found.Colour, found.DisplayName, AvatarOr(found.AvatarUrl, user),
                found.JoinedAt, found.Roles),
            None: () => new Profile(bannerColour.IfNone(DiscordColor.Blurple), user.Username.Value,
                user.AvatarUrl, None, []));

    private static string AvatarOr(string avatar, UserSnapshot user) =>
        string.IsNullOrEmpty(avatar) ? user.AvatarUrl : avatar;
}

/// <summary>The User Log section: the newest usernames and nicknames.</summary>
public sealed record NameHistory(Seq<Username> Usernames, Seq<Nickname> Nicknames);

/// <summary>
///     The Leveling section. <c>CanGainXp</c> is None when the exclusions couldn't be read: "Unknown", not a guess
///     (I-5). The level is today's formula until 3.15 brings DD-7's <c>LevelCurve</c> (OQ-2).
/// </summary>
public sealed record LevelSection(int Level, Option<bool> CanGainXp, Seq<RoleId> EarnedRewards);

public static class ShowUserInfo<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITimeIO>,
    Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ILogIO>
{
    /// <summary>How many usernames and nicknames the User Log section shows.</summary>
    public const int NamesShown = 3;

    public static Eff<RT, Reply> Run(UserInfoRequest request) =>
        from member in Discord<RT>.FindMember(request.Call.Guild, request.Target.Id)
        from names in Names(request)
        from level in Level(request, member)
        from sins in Sins(request)
        select Reply.Of(UserInfoEmbeds.Info(Profile.Of(request.Target, request.BannerColour, member), names, level,
            sins));

    private static Eff<RT, Option<NameHistory>> Names(UserInfoRequest request) =>
        Settings<RT>.IsEnabled(request.Call.Guild, Module.UserLog).Bind(enabled => enabled
            ? from usernames in Db<RT>.Query<Username>(UserInfoSql.Usernames(request.Target.Id, NamesShown))
              from nicknames in Db<RT>.Query<Nickname>(UserInfoSql.Nicknames(request.Call.Guild, request.Target.Id,
                  NamesShown))
              select Some(new NameHistory(usernames, nicknames))
            : Eff<RT, Option<NameHistory>>.Pure(None));

    /// <summary>
    ///     None with Leveling off, and when the rewards can't be read: the rest of the profile is still worth showing,
    ///     so a failed lookup only leaves out the level fields (I-5).
    /// </summary>
    private static Eff<RT, Option<LevelSection>> Level(UserInfoRequest request, Option<MemberSnapshot> member) =>
        Settings<RT>.WhenEnabled<LevelingConfig>(request.Call.Guild).Bind(config => config.Match(
            Some: leveling =>
                from xp in Db<RT>.QuerySingle<long>(UserInfoSql.TotalXp(request.Call.Guild, request.Target.Id))
                from rewards in Boundary<RT>.Attempt(Settings<RT>.Read<LevelRewards>(request.Call.Guild))
                from exclusions in Boundary<RT>.Attempt(Settings<RT>.Read<XpExclusions>(request.Call.Guild))
                select LevelOf(request, member, leveling, xp, rewards, exclusions),
            None: () => Eff<RT, Option<LevelSection>>.Pure(None)));

    [System.Diagnostics.Contracts.Pure]
    private static Option<LevelSection> LevelOf(UserInfoRequest request, Option<MemberSnapshot> member,
        LevelingConfig leveling, long xp, Fin<LevelRewards> rewards, Fin<XpExclusions> exclusions)
    {
        var level = leveling.Resolve().GetLevelFromXp(xp);
        var roles = member.Map(found => found.Roles).IfNone([]).ToHashSet();
        var canGainXp = exclusions.Match(
            Succ: found => Some(!found.ExcludesMember(request.Target.Id, roles)),
            Fail: _ => Option<bool>.None);
        return rewards.Match(
            Succ: found => Some(new LevelSection(level, canGainXp,
                toSeq(found.Entries.Where(reward => reward.RewardLevel <= level).Select(reward => reward.RoleId)))),
            Fail: _ => Option<LevelSection>.None);
    }

    /// <summary>The sins the user received that still count: pardoned and lapsed ones are left out (Q34, DD-1).</summary>
    private static Eff<RT, Option<SinCounts>> Sins(UserInfoRequest request) =>
        Settings<RT>.IsEnabled(request.Call.Guild, Module.Moderation).Bind(enabled => enabled
            ? from config in Settings<RT>.Read<ModerationConfig>(request.Call.Guild)
              from rows in Db<RT>.Query<SinSql.SinRow>(SinSql.ForUser(request.Call.Guild, request.Target.Id, None))
              select Some(ActiveCounts(rows.Map(row => row.ToRecord()), config.AutoPardon, request.Call.At))
            : Eff<RT, Option<SinCounts>>.Pure(None));

    [System.Diagnostics.Contracts.Pure]
    public static SinCounts ActiveCounts(Seq<SinRecord> sins, AutoPardonWindow window, DateTimeOffset now) =>
        SinCounts.Of(sins.Filter(sin => SinStanding.Of(sin, window, now).Counts).Map(sin => sin.Type));
}
