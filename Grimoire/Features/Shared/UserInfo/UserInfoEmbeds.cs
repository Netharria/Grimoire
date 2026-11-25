// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.Features.Moderation.Sins;
using LanguageExt;

namespace Grimoire.Features.Shared.UserInfo;

public static class UserInfoEmbeds
{
    public const string NotOnServer = "Not On Server";

    /// <summary>The profile, then each section whose module is on, in today's order and wording.</summary>
    [System.Diagnostics.Contracts.Pure]
    public static DiscordEmbed Info(Profile profile, Option<NameHistory> names, Option<LevelSection> level,
        Option<SinCounts> sins)
    {
        var embed = new DiscordEmbedBuilder()
            .WithColor(profile.Colour)
            .WithAuthor($"User info for {profile.Name}")
            .AddField("Joined On", profile.JoinedAt.Match(at => Formatter.Timestamp(at), () => NotOnServer), true)
            .WithThumbnail(profile.AvatarUrl);

        names.IfSome(history => embed
            .AddField("Usernames", ListOr(history.Usernames.Map(name => name.Value), "Unknown Usernames"), true)
            .AddField("Nicknames", ListOr(history.Nicknames.Map(name => name.Value), "Unknown Nicknames"), true));

        level.IfSome(section => embed
            .AddField("Level", section.Level.ToString(CultureInfo.InvariantCulture), true)
            .AddField("Can Gain Xp", section.CanGainXp.Match(can => can ? "Yes" : "No", () => "Unknown"), true)
            .AddField("Earned Rewards", ListOr(section.EarnedRewards.Map(role => $"<@&{role.Value}>"), "None"), true));

        sins.IfSome(counts => SinEmbeds.AddCounts(embed, counts, SinType.Warn, SinType.Mute, SinType.Ban));

        return embed.Build();
    }

    private static string ListOr(Seq<string> items, string none) =>
        items.IsEmpty ? none : string.Join('\n', items);
}
