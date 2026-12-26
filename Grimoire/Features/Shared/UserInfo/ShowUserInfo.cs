// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Shared.UserInfo;

/// <summary>
///     <c>/UserInfo</c>: a user's profile, then a section for each module that is on. It has no module gate: the
///     profile shows with every module off.
/// </summary>
[RequireGuild]
[RequireUserGuildPermissions(DiscordPermission.ManageMessages)]
internal sealed class UserInfoCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("UserInfo")]
    [Description("Get information about a user.")]
    public Task GetUserInfo(
        CommandContext ctx,
        [Parameter("user")] [Description("The user to get the information of.")] DiscordUser user
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                UserInfoRequest.Validate(
                    invocation,
                    new UserInfoInput(call, UserSnapshot.From(user), Optional(user.BannerColor))
                ),
            ShowUserInfo<CommandRuntime>.Run
        );
}

/// <summary>The banner colour is the profile's colour for someone who isn't in the server.</summary>
public sealed record UserInfoInput(
    ModeratorCallInput Call,
    UserSnapshot Target,
    Option<DiscordColor> BannerColour
);

public sealed record UserInfoRequest
{
    private UserInfoRequest(
        ModeratorCall call,
        UserSnapshot target,
        Option<DiscordColor> bannerColour
    )
    {
        this.Call = call;
        this.Target = target;
        this.BannerColour = bannerColour;
    }

    public ModeratorCall Call { get; }
    public UserSnapshot Target { get; }
    public Option<DiscordColor> BannerColour { get; }

    [Pure]
    public static Validation<Error, UserInfoRequest> Validate(
        Invocation invocation,
        UserInfoInput input
    ) =>
        ModeratorCall
            .Of(invocation, input.Call)
            .Map(call => new UserInfoRequest(call, input.Target, input.BannerColour));
}

/// <summary>The profile, then each module's part while it's on, in the parts' order.</summary>
public static class ShowUserInfo<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ILogIO>
{
    public static Eff<RT, Reply> Run(UserInfoRequest request) =>
        from member in Discord<RT>.FindMember(request.Call.Guild, request.Target.Id)
        from fields in Parts(
            new UserInfoTarget(request.Call.Guild, request.Target, member, request.Call.At)
        )
        select Reply.Of(
            ShowUserInfo.Info(Profile.Of(request.Target, request.BannerColour, member), fields)
        );

    private static Eff<RT, Seq<InfoField>> Parts(UserInfoTarget target) =>
        UserInfoParts<RT>.All.Fold(Eff<RT, Seq<InfoField>>.Pure([]), (sofar, part) =>
            sofar.Bind(fields => Part(part, target).Map(more => fields + more))
        );

    private static Eff<RT, Seq<InfoField>> Part(UserInfoPart<RT> part, UserInfoTarget target) =>
        Settings<RT>
            .IsEnabled(target.Guild, part.Module)
            .Bind(enabled => enabled ? part.Fields(target) : Eff<RT, Seq<InfoField>>.Pure([]));
}

public static class ShowUserInfo
{
    /// <summary>The profile, then the modules' fields.</summary>
    [Pure]
    public static DiscordEmbed Info(Profile profile, Seq<InfoField> fields)
    {
        var embed = new DiscordEmbedBuilder()
            .WithColor(profile.Colour)
            .WithAuthor($"User info for {profile.Name}")
            .AddField(
                "Joined On",
                profile.JoinedAt.Match(at => Formatter.Timestamp(at), () => NotOnServer),
                true
            )
            .WithThumbnail(profile.AvatarUrl);
        foreach (var field in fields)
            embed.AddField(field.Name, field.Value, true);
        return embed.Build();
    }

    public const string NotOnServer = "Not On Server";
}

/// <summary>What the embed's header shows. A member's comes from the guild; anyone else's from their account.</summary>
public sealed record Profile(
    DiscordColor Colour,
    string Name,
    string AvatarUrl,
    Option<DateTimeOffset> JoinedAt,
    Seq<RoleId> Roles
)
{
    [Pure]
    public static Profile Of(
        UserSnapshot user,
        Option<DiscordColor> bannerColour,
        Option<MemberSnapshot> member
    ) =>
        member.Match(
            found => new Profile(
                found.Colour,
                found.DisplayName,
                AvatarOr(found.AvatarUrl, user),
                found.JoinedAt,
                found.Roles
            ),
            () =>
                new Profile(
                    bannerColour.IfNone(DiscordColor.Blurple),
                    user.Username.Value,
                    user.AvatarUrl,
                    None,
                    []
                )
        );

    private static string AvatarOr(string avatar, UserSnapshot user) =>
        string.IsNullOrEmpty(avatar) ? user.AvatarUrl : avatar;
}
