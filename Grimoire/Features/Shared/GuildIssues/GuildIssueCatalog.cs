// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain;
using Grimoire.Settings.Enums;

namespace Grimoire.Features.Shared.GuildIssues;

/// <summary>The known moderator-fixable problems and what to tell moderators to do about them.</summary>
public static class GuildIssueCatalog
{
    private static readonly IReadOnlyDictionary<string, string> _permissionForCommand =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Mute"] = "Manage Roles",
            ["Unmute"] = "Manage Roles",
            ["Mutes"] = "Manage Roles",
            ["Kick"] = "Kick Members",
            ["Ban"] = "Ban Members",
            ["Unban"] = "Ban Members",
            ["Lock"] = "Manage Roles",
            ["Unlock"] = "Manage Roles",
            ["Purge"] = "Manage Messages"
        };

    public static GuildIssue BotMissingPermissions(GuildId guildId, string command)
    {
        var permission = _permissionForCommand.TryGetValue(command.Split(' ')[0], out var required)
            ? $"Make sure my role has the **{required}** permission. "
            : "Make sure my role has the permissions this command needs. ";

        return new GuildIssue(guildId, $"bot-missing-permissions:{command}",
            $"Discord refused `{command}`: I do not have permission to do that.",
            permission
            + "If it is about a specific member or role, move my role above theirs in Server Settings > Roles. "
            + "Channel permission overwrites for my role can also block it.");
    }

    /// <summary>
    ///     A permission Discord refused a <c>Discord&lt;RT&gt;</c> call. Names the channel, and asks to check its
    ///     overwrites, when the refusal was channel-specific.
    /// </summary>
    public static GuildIssue BotMissingPermission(BotRefusal refusal)
    {
        var where = refusal.Channel
            .Filter(_ => !refusal.Operation.Contains("<#", StringComparison.Ordinal))
            .Match(channel => $" in <#{channel.Value}>", () => string.Empty);
        var scope = refusal.Channel.Match(_ => " in that channel, and check its permission overwrites",
            () => string.Empty);
        var roleOrder = refusal.AboutRoleOrder
            ? " For an action on a member or a role, also move my role above theirs in Server Settings > Roles."
            : string.Empty;
        var channelKey = refusal.Channel.Match(channel => channel.Value.ToString(), () => "guild");

        return new GuildIssue(refusal.Guild, $"bot-missing-permission:{refusal.Permission}:{channelKey}",
            $"Discord refused to let me {refusal.Operation}{where}: I don't have **{refusal.Permission}**.",
            $"Give my role **{refusal.Permission}**{scope}.{roleOrder}");
    }

    public static GuildIssue RewardRolesNotGrantable(GuildId guildId, IEnumerable<RoleId> roles)
        => new(guildId, "leveling.reward-roles-forbidden",
            $"I could not give the level reward roles {Mentions(roles)}.",
            "Give my role the **Manage Roles** permission and move it above the reward roles in Server Settings > Roles.");

    /// <remarks>
    ///     The code names the roles, so each removal is shown, even a second one on the same day.
    /// </remarks>
    public static GuildIssue RewardsForDeletedRolesRemoved(GuildId guildId, IReadOnlyCollection<RewardEntry> rewards)
        => new(guildId,
            $"leveling.reward-roles-deleted:{string.Join(',', rewards.Select(reward => reward.RoleId).Order())}",
            "These level rewards were removed because their roles were deleted:\n"
            + string.Join('\n', rewards.OrderBy(reward => reward.RewardLevel)
                .Select(reward => $"**Level {reward.RewardLevel}:** role `{reward.RoleId}`")),
            "Nothing else needs fixing. To keep rewarding these levels, create new roles and add them with `/Rewards Add`.");

    /// <summary>
    ///     A deleted channel, thread or role took settings with it that must be set again. The code names what was
    ///     deleted, so each deletion is shown.
    /// </summary>
    public static GuildIssue SettingsRemoved(GuildId guildId, ulong deletedId, string summary, string fix)
        => new(guildId, $"settings.removed:{deletedId}", summary, fix);

    public static GuildIssue CannotSendInChannel(GuildId guildId, ChannelId channelId)
        => new(guildId, $"channel.cannot-send:{channelId}",
            $"I could not post in <#{channelId}>.",
            "Give my role **View Channel** and **Send Messages** in that channel, and check its permission overwrites.");

    public static GuildIssue CannotEmbedInChannel(GuildId guildId, ChannelId channelId)
        => new(guildId, $"channel.cannot-embed:{channelId}",
            $"I could not post an embed custom command in <#{channelId}>.",
            "Give my role **Embed Links** in that channel, and check its permission overwrites.");

    public static GuildIssue LogChannelMissing(GuildId guildId, GuildLogType logType, ChannelId channelId)
        => new(guildId, $"log.channel-missing:{logType}",
            $"The {logType} log is set to <#{channelId}>, which no longer exists, so those logs are lost.",
            "Set a new channel for it, or turn that log off.");

    public static GuildIssue CannotUnlockChannel(GuildId guildId, ChannelId channelId)
        => new(guildId, $"lock.cannot-unlock:{channelId}",
            $"I could not restore the permissions of <#{channelId}> when its lock ended. I will try again for about "
            + "15 minutes, then leave it for you: run `/Unlock` on it.",
            ManageRolesFix);

    /// <summary>A queued lock the processor couldn't apply.</summary>
    public static GuildIssue CannotLockChannel(GuildId guildId, ChannelId channelId)
        => new(guildId, $"lock.cannot-lock:{channelId}",
            $"I could not lock <#{channelId}>. The lock is recorded, and I will keep trying until it ends.",
            ManageRolesFix);

    /// <summary>The bot lost Manage Messages in a locked thread, so posts there stay.</summary>
    public static GuildIssue CannotEnforceThreadLock(GuildId guildId, ChannelId threadId)
        => new(guildId, $"lock.cannot-enforce:{threadId}",
            $"<#{threadId}> is locked, but I could not remove a post in it.",
            "Give my role **Manage Messages** in that thread's channel. `/Diagnostics Fix` gives me what locks need "
            + "wherever it can.");

    private const string ManageRolesFix =
        "Give my role **Manage Roles** in that channel (in the channel's settings it's called Manage Permissions). "
        + "`/Diagnostics Check` lists what else locks need there.";

    public static GuildIssue CannotUnmuteMember(GuildId guildId, UserId userId)
        => new(guildId, $"mute.cannot-unmute:{userId}",
            $"I could not remove the mute role from <@{userId}> when their mute ended. I will try again for about "
            + "15 minutes, then leave it for you to remove by hand.",
            "Give my role **Manage Roles** and move it above the mute role in Server Settings > Roles.");

    public static GuildIssue CannotMuteMember(GuildId guildId, UserId userId)
        => new(guildId, $"mute.cannot-mute:{userId}",
            $"I could not give the mute role to <@{userId}>. Their mute is recorded, and I will keep trying until it ends.",
            "Give my role **Manage Roles** and move it above the mute role in Server Settings > Roles.");

    public static GuildIssue MuteRoleMissing(GuildId guildId)
        => new(guildId, "mute.role-missing",
            "The configured mute role no longer exists, so I could not give it to, or take it from, a muted member.",
            "Run `/Mutes Create` to make a new mute role, or `/Mutes Set` to choose an existing one, then remove the old role from the member by hand.");

    public static GuildIssue CannotGiveSpamMuteRole(GuildId guildId, RoleId roleId)
        => new(guildId, "spam.cannot-mute",
            $"I caught spam but could not give the mute role {RoleExtensions.Mention(roleId)}, so nobody was muted.",
            "Give my role **Manage Roles** and move it above the mute role in Server Settings > Roles.");

    /// <summary>The spam filter couldn't delete what it caught. Once a day per channel.</summary>
    public static GuildIssue CannotDeleteSpam(GuildId guildId, ChannelId channelId)
        => new(guildId, $"spam.cannot-delete:{channelId.Value}",
            $"I caught spam in {ChannelExtensions.Mention(channelId)} but could not delete it.",
            "Give my role **Manage Messages** in that channel.");

    public static GuildIssue SpamMuteRoleMissing(GuildId guildId)
        => new(guildId, "spam.mute-role-missing",
            "I caught spam but the configured mute role no longer exists, so nobody was muted.",
            "Run `/Mutes Create` to make a new mute role, or `/Mutes Set` to choose an existing one.");

    public static GuildIssue CannotReadAuditLog(GuildId guildId)
        => new(guildId, "audit-log.forbidden",
            "I cannot read the audit log, so I cannot tell who deleted messages or banned members outside my commands.",
            "Give my role the **View Audit Log** permission.");

    private static string Mentions(IEnumerable<RoleId> roles) => string.Join(' ', roles.Select(RoleExtensions.Mention));
}
