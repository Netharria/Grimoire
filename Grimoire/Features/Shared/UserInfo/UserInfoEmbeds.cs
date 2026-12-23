// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Features.Shared.UserInfo;

public static class UserInfoEmbeds
{
    public const string NotOnServer = "Not On Server";

    /// <summary>The profile, then the modules' fields.</summary>
    [Pure]
    public static DiscordEmbed Info(Profile profile, Seq<InfoField> fields)
    {
        var embed = new DiscordEmbedBuilder()
            .WithColor(profile.Colour)
            .WithAuthor($"User info for {profile.Name}")
            .AddField("Joined On", profile.JoinedAt.Match(at => Formatter.Timestamp(at), () => NotOnServer), true)
            .WithThumbnail(profile.AvatarUrl);
        foreach (var field in fields)
            embed.AddField(field.Name, field.Value, true);
        return embed.Build();
    }
}
