// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.UserLogging;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Logging.UserLogging;

/// <summary>Members and stored values as the user log reads them.</summary>
internal static class UserLogFixture
{
    public static readonly UserId TheMember = new(40);

    public static string UserAvatar(string hash) =>
        $"https://cdn.discordapp.com/avatars/{TheMember.Value}/{hash}.png?size=1024";

    public static MemberProfile Profile(
        string username = "user1",
        string displayName = "user1",
        bool hasNickname = false,
        string avatar = "abc",
        GuildId? guild = null
    ) =>
        new(
            guild ?? Guild,
            TheMember,
            Username.FromDiscord(username),
            DisplayName.FromDiscord(displayName),
            hasNickname,
            AvatarUrl.FromDiscord(UserAvatar(avatar)),
            UserAvatar(avatar)
        );

    public static StoredProfile Stored(
        string? username = "user1",
        StoredDisplayName? displayName = null,
        string? avatarUrl = null
    ) =>
        new(
            Optional(username).Map(Username.FromDiscord),
            displayName ?? Name("user1"),
            Optional(avatarUrl ?? UserAvatar("abc")).Map(AvatarUrl.FromDiscord)
        );

    public static StoredDisplayName Name(string name) =>
        new StoredDisplayName.Name(DisplayName.FromDiscord(name));

    public static UserLogSql.LatestRow Row(StoredProfile stored) =>
        new(
            stored.Username,
            stored.DisplayName is not StoredDisplayName.Missing,
            stored.DisplayName is StoredDisplayName.Name(var name) ? Some(name) : None,
            stored.Avatar
        );
}
