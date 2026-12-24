// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Diagnostics;
using LanguageExt;

namespace Grimoire.Features.Moderation.Mute;

/// <summary>The mute's embeds. Pure.</summary>
public static class MuteEmbeds
{
    public const string CreateTitle = "Mute role";
    public const string CreateCommand = "/Mutes Create";

    /// <summary>Who runs Fix: <c>/Mutes Create</c>, once the role is made.</summary>
    public static FixCaller Create { get; } = new(CreateTitle, CreateCommand);

    /// <summary>What the muted member is sent, with the server's name in bold.</summary>
    [Pure]
    public static DiscordEmbed DirectMessage(MuteRequest request) =>
        ModerationEmbeds.DirectMessage(
            "Muted",
            $"You have been muted in **{request.Call.GuildName}** for {request.Duration} by "
                + $"{MentionText.Of(request.Call.Acting.Moderator)}{ModerationEmbeds.ForReason(request.Reason)}",
            GrimoireColor.Red
        );

    /// <summary>
    ///     The reply, and the mod log post: User, Sin Id and Moderator on the first row (no Moderator for the system),
    ///     Length and Notified on the second, the Channel the spam was in for a spam mute, then the Reason, and a
    ///     Status only when the role isn't on yet.
    /// </summary>
    [Pure]
    public static DiscordEmbed Muted(
        MuteNotice notice,
        DirectMessageOutcome dm,
        MuteApplication application,
        Option<ChannelId> where = default
    )
    {
        var embed = ModerationEmbeds
            .Action(
                "Mute",
                notice.Target,
                notice.Sin,
                notice.Actor,
                None,
                None,
                GrimoireColor.Red,
                notice.At
            )
            .AddField("Length", notice.Duration.ToString(), true)
            .AddField("Notified", ModerationEmbeds.Notified(dm), true);
        where.IfSome(channel => embed.AddField("Channel", MentionText.Of(channel), true));
        notice.Reason.IfSome(reason => embed.AddField("Reason", reason.Value));
        MuteRoles.Status(application).IfSome(status => embed.AddField("Status", status));
        return embed.Build();
    }

    /// <inheritdoc cref="Muted(MuteNotice, DirectMessageOutcome, MuteApplication, Option{ChannelId})" />
    [Pure]
    public static DiscordEmbed Muted(
        MuteRequest request,
        SinId sin,
        DirectMessageOutcome dm,
        MuteApplication application
    ) => Muted(MuteNotice.Of(request, sin), dm, application);
}

/// <summary>
///     What a mute's embeds show, whether <c>/Mute</c> or the spam filter recorded it: both build the same embed.
/// </summary>
public sealed record MuteNotice(
    GuildId Guild,
    string GuildName,
    UserId Target,
    SinId Sin,
    ModerationActor Actor,
    ModerationDuration Duration,
    Option<ModerationReason> Reason,
    DateTimeOffset At
)
{
    [Pure]
    public static MuteNotice Of(MuteRequest request, SinId sin) =>
        new(
            request.Call.Guild,
            request.Call.GuildName,
            request.Target.Id,
            sin,
            request.Call.Acting.Actor,
            request.Duration,
            request.Reason,
            request.Call.At
        );
}

/// <summary>The unmute's embeds. Pure.</summary>
public static class UnmuteEmbeds
{
    /// <summary>The reply and the log: green, or yellow with the explanation when no role was left.</summary>
    [Pure]
    public static DiscordEmbed Unmuted(
        UnmuteRequest request,
        DirectMessageOutcome dm,
        Option<string> explanation
    )
    {
        var embed = ModerationEmbeds.Action(
            "Unmute",
            request.Target.Id,
            None,
            request.Call.Acting.Actor,
            None,
            dm,
            explanation.IsSome ? GrimoireColor.Yellow : GrimoireColor.Green,
            request.Call.At
        );
        explanation.IfSome(text => embed.WithDescription(text));
        return embed.Build();
    }

    [Pure]
    public static DiscordEmbed DirectMessage(UnmuteRequest request) =>
        ModerationEmbeds.DirectMessage(
            "Unmuted",
            $"You have been unmuted in **{request.Call.GuildName}** by "
                + MentionText.Of(request.Call.Acting.Moderator),
            GrimoireColor.Green
        );
}
