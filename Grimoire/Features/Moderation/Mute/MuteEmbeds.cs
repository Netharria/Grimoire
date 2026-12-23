// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Moderation.Mute;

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
    DateTimeOffset At)
{
    [Pure]
    public static MuteNotice Of(MuteRequest request, SinId sin) =>
        new(request.Call.Guild, request.Call.GuildName, request.Target.Id, sin, request.Call.Acting.Actor,
            request.Duration, request.Reason, request.Call.At);
}

/// <summary>The mute's embeds. Pure.</summary>
public static class MuteEmbeds
{
    public const string CreateTitle = "Mute role";
    public const string CreateCommand = "/Mutes Create";
    public const string MuteRoleName = "Muted";
    public const string Creating = "Step 1 of 3: creating the mute role…";

    /// <summary>Who runs Fix: <c>/Mutes Create</c>, once the role is made.</summary>
    public static FixCaller Create { get; } = new(CreateTitle, CreateCommand);

    /// <summary><c>/Mutes Create</c>'s reply: the role made and saved, then Fix's summary, with Fix's report attached.</summary>
    [Pure]
    public static Reply Created(RoleSnapshot role, FixOutcome outcome) =>
        FixEmbeds.After(CreateTitle, $"Created <@&{role.Id.Value}> and saved it as the mute role.", outcome);

    /// <summary><c>/Mutes Create</c>'s refusal when the mute role is already set and present.</summary>
    [Pure]
    public static Invalid AlreadySet(RoleSnapshot role) =>
        new($"<@&{role.Id.Value}> is already the mute role. Run `{FixEmbeds.FixCommand}` to update its permissions, or "
            + "`/Mutes Set` to choose another.");

    /// <summary><c>/Mutes Create</c>'s reply when the role was made but the setting couldn't be saved.</summary>
    [Pure]
    public static Reply NotSaved(RoleSnapshot role) =>
        Reply.Of(GrimoireColor.Yellow,
            $"I made <@&{role.Id.Value}> but couldn't save it as the mute role. Run `/Mutes Set` with it to try again.",
            CreateTitle);

    /// <summary>The mod log line for the new role.</summary>
    [Pure]
    public static GuildLogMessage RoleCreated(ModeratorCall call, RoleSnapshot role) =>
        GuildLogMessage.Text(call.Guild, GuildLogType.Moderation, call.At,
            $"<@{call.Acting.Moderator.Value}> created <@&{role.Id.Value}> to use as the mute role.",
            GrimoireColor.Purple);

    /// <summary>
    ///     <c>/Mutes Set</c>'s reply: green and logged with who set it when it changed, pointing at
    ///     <c>/Diagnostics Fix</c>; yellow, saying it's already so, when it didn't.
    /// </summary>
    [Pure]
    public static Reply RoleSet(SetMuteRoleRequest request, bool changed)
    {
        var role = MentionText.Of(request.Role.Id);
        return changed
            ? Reply.Of(GrimoireColor.Green,
                    $"Will now use {role} for muting members. Run `/Diagnostics Fix` so it's denied in every channel.")
                .Logged(GuildLogMessage.Text(request.Call.Guild, GuildLogType.Moderation, request.Call.At,
                    $"{MentionText.Of(request.Call.Acting.Moderator)} set the mute role to {role}.",
                    GrimoireColor.Purple))
            : Reply.Of(GrimoireColor.Yellow, $"{role} is already the mute role.");
    }

    /// <inheritdoc cref="Muted(MuteNotice, DirectMessageOutcome, MuteApplication, Option{ChannelId})" />
    [Pure]
    public static DiscordEmbed Muted(MuteRequest request, SinId sin, DirectMessageOutcome dm,
        MuteApplication application) =>
        Muted(MuteNotice.Of(request, sin), dm, application);

    /// <summary>
    ///     The reply, and the mod log post: User, Sin Id and Moderator on the first row (no Moderator for the system),
    ///     Length and Notified on the second, the Channel the spam was in for a spam mute, then the Reason, and a
    ///     Status only when the role isn't on yet.
    /// </summary>
    [Pure]
    public static DiscordEmbed Muted(MuteNotice notice, DirectMessageOutcome dm, MuteApplication application,
        Option<ChannelId> where = default)
    {
        var embed = ModerationEmbeds.Action("Mute", notice.Target, notice.Sin, notice.Actor, None, None,
                GrimoireColor.Red, notice.At)
            .AddField("Length", notice.Duration.ToString(), true)
            .AddField("Notified", ModerationEmbeds.Notified(dm), true);
        where.IfSome(channel => embed.AddField("Channel", MentionText.Of(channel), true));
        notice.Reason.IfSome(reason => embed.AddField("Reason", reason.Value));
        MuteRoles.Status(application).IfSome(status => embed.AddField("Status", status));
        return embed.Build();
    }

    /// <summary>What the muted member is sent, with the server's name in bold.</summary>
    [Pure]
    public static DiscordEmbed DirectMessage(MuteRequest request) =>
        ModerationEmbeds.DirectMessage("Muted",
            $"You have been muted in **{request.Call.GuildName}** for {request.Duration} by "
            + $"{MentionText.Of(request.Call.Acting.Moderator)}{ModerationEmbeds.ForReason(request.Reason)}",
            GrimoireColor.Red);

    /// <summary>What the member is sent when the mute ends.</summary>
    [Pure]
    public static DiscordEmbed Ended(string guildName) =>
        ModerationEmbeds.DirectMessage("Mute ended", $"Your mute in **{guildName}** has ended.", GrimoireColor.Green);

    /// <summary>The mod log's line for an expiry.</summary>
    [Pure]
    public static string ExpiredLog(UserId user) => $"Mute on {MentionText.Of(user)} has expired.";

    /// <summary>A queued or waiting mute that's now in force.</summary>
    [Pure]
    public static string NowInForceLog(UserId user) => $"Mute on {MentionText.Of(user)} is now in force.";

    /// <summary>A Pending mute that ran out before it could be applied.</summary>
    [Pure]
    public static string EndedUnappliedLog(UserId user) =>
        $"Mute on {MentionText.Of(user)} ended before it could be applied.";

    /// <summary>An expiry that gave up: the role may still be on the member.</summary>
    [Pure]
    public static string GaveUpLog(UserId user, ItemFailure failure) =>
        $"Mute on {MentionText.Of(user)} ended, but I couldn't take the mute role off: "
        + $"{GaveUpWhy(failure)}. Remove it by hand.";

    /// <summary>A member who rejoined during their mute.</summary>
    [Pure]
    public static string RejoinedLog(UserId user) =>
        $"{MentionText.Of(user)} rejoined while muted; the mute role is back on.";

    /// <summary>The startup check's restore.</summary>
    [Pure]
    public static string RestoredLog(UserId user) =>
        $"{MentionText.Of(user)} rejoined while I was offline; the mute role is back on.";

    [Pure]
    private static string GaveUpWhy(ItemFailure failure) => failure switch
    {
        ItemFailure.Refused => "I'm not allowed to (Manage Roles, or the role order)",
        ItemFailure.Defect => "something went wrong",
        ItemFailure.TargetGone => "they weren't in the server",
        ItemFailure.RoleGone => "the mute role no longer exists",
        _ => throw new UnreachableException($"Unhandled failure {failure}.")
    };
}

/// <summary>The unmute's embeds. Pure.</summary>
public static class UnmuteEmbeds
{
    /// <summary>The reply and the log: green, or yellow with the explanation when no role was left.</summary>
    [Pure]
    public static DiscordEmbed Unmuted(UnmuteRequest request, DirectMessageOutcome dm, Option<string> explanation)
    {
        var embed = ModerationEmbeds.Action("Unmute", request.Target.Id, None,
            request.Call.Acting.Actor, None, dm,
            explanation.IsSome ? GrimoireColor.Yellow : GrimoireColor.Green, request.Call.At);
        explanation.IfSome(text => embed.WithDescription(text));
        return embed.Build();
    }

    [Pure]
    public static DiscordEmbed DirectMessage(UnmuteRequest request) =>
        ModerationEmbeds.DirectMessage("Unmuted",
            $"You have been unmuted in **{request.Call.GuildName}** by "
            + MentionText.Of(request.Call.Acting.Moderator),
            GrimoireColor.Green);
}
