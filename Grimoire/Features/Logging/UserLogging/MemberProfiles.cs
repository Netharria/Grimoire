// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Features.Logging.UserLogging;

/// <summary>The value a history table holds.</summary>
public enum ProfileField
{
    Username,
    DisplayName,
    Avatar,
}

/// <summary>A member's values as last recorded: what the next update is compared against.</summary>
public sealed record StoredProfile(
    Option<Username> Username,
    StoredDisplayName DisplayName,
    Option<AvatarUrl> Avatar
)
{
    /// <summary>What is stored once <paramref name="profile" /> is recorded.</summary>
    [Pure]
    public static StoredProfile Of(MemberProfile profile) =>
        new(profile.Username, new StoredDisplayName.Name(profile.DisplayName), profile.Avatar);
}

/// <summary>The newest display name row: none, a row from before display names were recorded, or a name.</summary>
public closed record StoredDisplayName
{
    public sealed record Missing : StoredDisplayName;

    /// <summary>A <c>null</c> row: the member had no nickname when it was recorded.</summary>
    public sealed record LegacyNoNickname : StoredDisplayName;

    public sealed record Name(DisplayName Value) : StoredDisplayName;

    /// <summary>This case as a <see cref="StoredDisplayName" />.</summary>
    public StoredDisplayName As() => this;
}

/// <summary>A member as Discord shows them now, copied from DSharpPlus's member.</summary>
/// <param name="HasNickname">Whether <paramref name="DisplayName" /> is a server nickname.</param>
/// <param name="Avatar">The avatar shown in this guild: the server avatar, else the user's, else the default.</param>
/// <param name="UserAvatarUrl">The user's own avatar, for the username log.</param>
public sealed record MemberProfile(
    GuildId Guild,
    UserId User,
    Username Username,
    DisplayName DisplayName,
    bool HasNickname,
    AvatarUrl Avatar,
    string UserAvatarUrl
)
{
    /// <summary>The member as DSharpPlus holds them, through <see cref="Of" />.</summary>
    public static MemberProfile From(GuildId guild, DiscordMember member) =>
        Of(
            guild,
            member.GetUserId(),
            Username.FromDiscord(member.Username),
            DisplayName.FromDiscord(member.DisplayName),
            member.Nickname,
            AvatarUrl.FromDiscord(member.DisplayAvatarUrl),
            member.AvatarUrl
        );

    /// <summary>The member's profile; a blank nickname is no nickname.</summary>
    [Pure]
    public static MemberProfile Of(
        GuildId guild,
        UserId user,
        Username username,
        DisplayName displayName,
        string? nickname,
        AvatarUrl avatar,
        string userAvatarUrl
    ) =>
        new(
            guild,
            user,
            username,
            displayName,
            !string.IsNullOrWhiteSpace(nickname),
            avatar,
            userAvatarUrl
        );
}
