// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Features.Logging.UserLogging;

/// <summary>The user log's embeds. Pure.</summary>
public static class UserLogEmbeds
{
    private const string None = "`None`";

    /// <summary>An account younger than this is flagged on its join.</summary>
    public static readonly TimeSpan NewAccount = TimeSpan.FromDays(7);

    [Pure]
    public static DiscordEmbed UsernameChanged(MemberProfile member, Username before, Username after,
        DateTimeOffset at) =>
        new DiscordEmbedBuilder()
            .WithAuthor("Username Updated")
            .AddField("User", Mention(member.User))
            .AddField("Before", before.Value, true)
            .AddField("After", after.Value, true)
            .WithThumbnail(member.UserAvatarUrl)
            .WithTimestamp(at)
            .WithColor(GrimoireColor.Mint)
            .Build();

    [Pure]
    public static DiscordEmbed DisplayNameChanged(MemberProfile member, Option<DisplayName> before,
        DisplayName after, DateTimeOffset at) =>
        new DiscordEmbedBuilder()
            .WithAuthor("Display Name Updated")
            .AddField("User", Mention(member.User))
            .AddField("Before", before.Map(name => name.Value).IfNone(None), true)
            .AddField("After", after.Value, true)
            .WithThumbnail(member.Avatar.Value)
            .WithTimestamp(at)
            .WithColor(GrimoireColor.Mint)
            .Build();

    /// <summary>The avatar log's lead embed: the old avatar as thumbnail; the new one is attached below it.</summary>
    [Pure]
    public static DiscordEmbedBuilder AvatarChanged(MemberProfile member, AvatarFileName before, DateTimeOffset at) =>
        new DiscordEmbedBuilder()
            .WithAuthor("Avatar Updated")
            .WithDescription($"**User:** {Mention(member.User)}\n\nOld avatar in thumbnail. New avatar down below")
            .WithThumbnail(before.Value)
            .WithColor(GrimoireColor.Purple)
            .WithTimestamp(at);

    [Pure]
    public static DiscordEmbed Joined(JoinedMember joined, InviteUsed invite, DateTimeOffset at)
    {
        var isNew = joined.Created > at - NewAccount;
        var embed = new DiscordEmbedBuilder()
            .WithAuthor("User Joined")
            .AddField("Name", Mention(joined.Profile.User), true)
            .AddField("Created", Formatter.Timestamp(joined.Created), true)
            .AddField("Invite Used", InviteText(invite))
            .WithColor(isNew ? GrimoireColor.Yellow : GrimoireColor.Green)
            .WithThumbnail(joined.Profile.Avatar.Value)
            .WithFooter($"Total Members: {joined.MemberCount}")
            .WithTimestamp(at);
        return (isNew ? embed.AddField("New Account", $"Created {Formatter.Timestamp(joined.Created)}") : embed)
            .Build();
    }

    [Pure]
    public static DiscordEmbed Left(LeftMember left, DateTimeOffset at)
    {
        var roles = left.Roles.Map(role => $"<@&{role.Value}>");
        return new DiscordEmbedBuilder()
            .WithAuthor("User Left")
            .AddField("Name", Mention(left.User), true)
            .AddField("Created", Formatter.Timestamp(left.Created), true)
            .AddField("Joined", left.Joined.Map(joined => Formatter.Timestamp(joined)).IfNone("Unknown"), true)
            .WithColor(GrimoireColor.Red)
            .WithThumbnail(left.Avatar)
            .WithFooter($"Total Members: {left.MemberCount}")
            .WithTimestamp(at)
            .AddMessageTextToFields($"Roles[{roles.Count}]", roles.IsEmpty ? "None" : string.Join(' ', roles))
            .Build();
    }

    /// <summary>The join log's invite field.</summary>
    [Pure]
    public static string InviteText(InviteUsed invite) => invite switch
    {
        InviteUsed.Invite(var url, var uses, var creator) =>
            $"{url.Value} ({uses} uses)\n**Created By:** {creator.Map(name => name.Value).IfNone("Unknown")}",
        InviteUsed.Several(var urls, var count) => SeveralText(urls, count),
        InviteUsed.Vanity => "Vanity Invite",
        InviteUsed.CannotSee => "Unknown (I need Manage Server to see invites)",
        InviteUsed.Unknown => "Unknown Invite"
    };

    /// <summary>"Unknown Invite (one of a, b, c)", with "and N more" past the URLs shown.</summary>
    private static string SeveralText(Seq<InviteUrl> urls, int count)
    {
        var shown = string.Join(", ", urls.Map(url => url.Value));
        return count > urls.Count
            ? $"Unknown Invite (one of {shown} and {count - urls.Count} more)"
            : $"Unknown Invite (one of {shown})";
    }

    private static string Mention(UserId user) => $"<@{user.Value}>";
}
