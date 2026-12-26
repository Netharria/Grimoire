// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildLog;
using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Shared.GuildIssues;

/// <summary>
///     The known moderator-fixable problems: what to tell moderators to do about them, how to check later whether each
///     still holds, and whether <c>/Diagnostics Fix</c> can likely fix it.
/// </summary>
public static class GuildIssueCatalog
{
    /// <summary>
    ///     The reward roles Discord refused, one line each with its reason (<see cref="RewardRefusals" />), and one fix
    ///     line for each distinct fix.
    /// </summary>
    public static GuildIssue RewardRolesNotGrantable(
        GuildId guildId,
        Seq<(RoleId Role, RewardRefusal Reason)> refused
    ) =>
        new(
            guildId,
            "leveling.reward-roles-forbidden",
            "I could not give these level reward roles:\n"
                + string.Join(
                    '\n',
                    refused.Map(entry => $"- {RefusalLine(entry.Role, entry.Reason)}")
                ),
            string.Join(' ', refused.Map(entry => RefusalFix(entry.Role, entry.Reason)).Distinct()),
            new IssueCheck.RewardsGiveable(),
            IssueFix.ByHand
        );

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
            ["Purge"] = "Manage Messages",
        };

    public static GuildIssue BotMissingPermissions(GuildId guildId, string command)
    {
        var (summary, fix) = MissingPermissionText(command);
        return new GuildIssue(
            guildId,
            $"bot-missing-permissions:{command}",
            summary,
            fix,
            new IssueCheck.None(),
            IssueFix.ByHand
        );
    }

    /// <summary>What Discord refused a command, and the fix: the reply's text, in a server or not.</summary>
    [Pure]
    public static (string Summary, string Fix) MissingPermissionText(string command)
    {
        var permission = _permissionForCommand.TryGetValue(command.Split(' ')[0], out var required)
            ? $"**{required}**"
            : "the permissions this command needs";

        return (
            $"Discord refused `{command}`: I do not have permission to do that.",
            $"{Step(ManualSteps.InServer(permission, _style))}. If it's about a specific member or role: "
                + $"{ManualSteps.RoleOrder("theirs", _style)}. A channel's own permissions for my role can also block "
                + "it: check **Edit Channel > Permissions** there."
        );
    }

    /// <summary>
    ///     A permission Discord refused a <c>Discord&lt;RT&gt;</c> call. Names the channel, and asks to check its
    ///     overwrites, when the refusal was channel-specific. Fix can likely repair one in a channel.
    /// </summary>
    public static GuildIssue BotMissingPermission(BotRefusal refusal)
    {
        var where = refusal
            .Channel.Filter(_ => !refusal.Operation.Contains("<#", StringComparison.Ordinal))
            .Match(channel => $" in <#{channel.Value}>", () => string.Empty);
        var grant = refusal.Channel.Match(
            _ => ManualSteps.Grant("that channel", $"**{refusal.Permission}**", _style),
            () => ManualSteps.InServer($"**{refusal.Permission}**", _style)
        );
        var roleOrder = refusal.AboutRoleOrder
            ? $" For an action on a member or a role: {ManualSteps.RoleOrder("theirs", _style)}."
            : string.Empty;
        var channelKey = refusal.Channel.Match(channel => channel.Value.ToString(), () => "guild");
        var permission = PermissionNamed(refusal.Permission);
        var (check, fix) = (refusal.Channel.Case, permission.Case) switch
        {
            (ChannelId channel, DiscordPermission bit) => (
                new IssueCheck.PermissionsIn(channel, [bit]).As(),
                IssueFix.DiagnosticsFix
            ),
            (null, DiscordPermission bit) => (
                new IssueCheck.PermissionInServer(bit),
                IssueFix.ByHand
            ),
            _ => (new IssueCheck.None(), IssueFix.ByHand),
        };

        return new GuildIssue(
            refusal.Guild,
            $"bot-missing-permission:{refusal.Permission}:{channelKey}",
            $"Discord refused to let me {refusal.Operation}{where}: I don't have **{refusal.Permission}**.",
            $"{Step(grant)}.{roleOrder}",
            check,
            fix
        );
    }

    /// <summary>
    ///     A deleted channel, thread or role took settings with it that must be set again. The code names what was
    ///     deleted, so each deletion is shown. Resolved once each of them is set again.
    /// </summary>
    public static GuildIssue SettingsRemoved(
        GuildId guildId,
        ulong deletedId,
        string summary,
        string fix,
        Seq<RemovedSetting> removed
    ) =>
        new(
            guildId,
            $"settings.removed:{deletedId}",
            summary,
            fix,
            new IssueCheck.SetAgain(removed),
            IssueFix.ByHand
        );

    private static string RefusalLine(RoleId role, RewardRefusal reason) =>
        reason switch
        {
            RewardRefusal.Everyone => "@everyone can't be given as a reward.",
            RewardRefusal.NoManageRoles =>
                $"{MentionText.Of(role)}: I don't have **Manage Roles**.",
            RewardRefusal.Managed =>
                $"{MentionText.Of(role)} is managed by an integration, so nobody can give it.",
            RewardRefusal.AtOrAboveBot => $"{MentionText.Of(role)} is at or above my highest role.",
            _ => $"Discord refused {MentionText.Of(role)}, though nothing I can see stops it now.",
        };

    private static string RefusalFix(RoleId role, RewardRefusal reason) =>
        reason switch
        {
            RewardRefusal.Everyone => "Remove it with `/Rewards Remove`.",
            RewardRefusal.NoManageRoles =>
                $"{Step(ManualSteps.InServer([DiscordPermission.ManageRoles], _style))}.",
            RewardRefusal.Managed => $"Remove {MentionText.Of(role)} with `/Rewards Remove`.",
            RewardRefusal.AtOrAboveBot =>
                $"{Step(ManualSteps.RoleOrder(MentionText.Of(role), _style))}.",
            _ => "Run `/Diagnostics Check` to see whether it's still a problem.",
        };

    /// <summary>The weekly settings scan removed settings that must be set again. One per guild; a later one replaces it.</summary>
    public static GuildIssue SettingsRemovedByScan(
        GuildId guildId,
        string summary,
        string fix,
        Seq<RemovedSetting> removed
    ) =>
        new(
            guildId,
            "settings.removed:scan",
            summary,
            fix,
            new IssueCheck.SetAgain(removed),
            IssueFix.ByHand
        );

    public static GuildIssue CannotSendInChannel(GuildId guildId, ChannelId channelId) =>
        new(
            guildId,
            $"channel.cannot-send:{channelId}",
            $"I could not post in <#{channelId}>.",
            $"{Step(ManualSteps.Grant("that channel", [DiscordPermission.ViewChannel, DiscordPermission.SendMessages], _style))}.",
            new IssueCheck.PermissionsIn(
                channelId,
                [DiscordPermission.ViewChannel, DiscordPermission.SendMessages]
            ),
            IssueFix.DiagnosticsFix
        );

    public static GuildIssue CannotEmbedInChannel(GuildId guildId, ChannelId channelId) =>
        new(
            guildId,
            $"channel.cannot-embed:{channelId}",
            $"I could not post an embed custom command in <#{channelId}>.",
            $"{Step(ManualSteps.Grant("that channel", [DiscordPermission.EmbedLinks], _style))}.",
            new IssueCheck.PermissionsIn(
                channelId,
                [
                    DiscordPermission.ViewChannel,
                    DiscordPermission.SendMessages,
                    DiscordPermission.EmbedLinks,
                ]
            ),
            IssueFix.DiagnosticsFix
        );

    /// <summary>A log's channel is gone: a deletion missed while offline or while its module was off.</summary>
    public static GuildIssue LogChannelMissing(
        GuildId guildId,
        GuildLogType logType,
        ChannelId channelId
    ) =>
        new(
            guildId,
            $"log.channel-missing:{logType}",
            $"{Capitalised(LogNames.Of(logType))} is set to a channel that no longer exists (<#{channelId}>), so "
                + "those logs are lost.",
            $"Choose another channel with `{LogNames.CommandFor(logType)}`, or turn that log off.",
            new IssueCheck.LogPostable(logType),
            IssueFix.ByHand
        );

    /// <summary>The style the suggested fixes are written in: Markdown, naming the bot's role as "my role".</summary>
    private static readonly TextStyle _style = TextStyle.Markdown;

    private static readonly string _muteRoleFix =
        $"{Step(ManualSteps.InServer([DiscordPermission.ManageRoles], _style))}. Then, "
        + $"{ManualSteps.RoleOrder("the mute role", _style)}.";

    /// <summary>A step as a fix's sentence: capitalised.</summary>
    private static string Step(string step) => Capitalised(step);

    private static string Capitalised(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>
    ///     Discord refused a log post. Lists everything the log needs; <c>/Diagnostics Check</c> names the bit missing.
    /// </summary>
    public static GuildIssue LogChannelCannotPost(
        GuildId guildId,
        GuildLogType logType,
        ChannelId channelId
    ) =>
        new(
            guildId,
            $"log.cannot-post:{logType}",
            $"I can't post {LogNames.Of(logType)} in <#{channelId}>.",
            $"{Step(ManualSteps.Grant("that channel", LogChannelRules.Needs(logType, DiscordChannelType.Text), _style))}; "
                + $"or choose another channel with `{LogNames.CommandFor(logType)}`.",
            new IssueCheck.LogPostable(logType),
            IssueFix.DiagnosticsFix
        );

    /// <summary>"**View Channel**, **Send Messages** and **Embed Links**".</summary>
    public static GuildIssue CannotUnlockChannel(GuildId guildId, ChannelId channelId) =>
        new(
            guildId,
            $"lock.cannot-unlock:{channelId}",
            $"I could not restore the permissions of <#{channelId}> when its lock ended. I will try again for about "
                + "15 minutes, then leave it for you: run `/Unlock` on it.",
            _manageRolesFix,
            new IssueCheck.CanLock(channelId),
            IssueFix.DiagnosticsFix
        );

    private static readonly string _manageRolesFix =
        $"{Step(ManualSteps.Grant("that channel", [DiscordPermission.ManageRoles], _style))}. "
        + "`/Diagnostics Check` lists what else locks need there.";

    /// <summary>A queued lock the processor couldn't apply.</summary>
    public static GuildIssue CannotLockChannel(GuildId guildId, ChannelId channelId) =>
        new(
            guildId,
            $"lock.cannot-lock:{channelId}",
            $"I could not lock <#{channelId}>. The lock is recorded, and I will keep trying until it ends.",
            _manageRolesFix,
            new IssueCheck.CanLock(channelId),
            IssueFix.DiagnosticsFix
        );

    /// <summary>
    ///     Mutes and channel locks that ended while the bot was out of the server, so their role or overwrite may still be
    ///     in place. Shown when the bot is invited back; one per guild.
    /// </summary>
    public static GuildIssue ItemsEndedWhileAway(
        GuildId guildId,
        Seq<UserId> muted,
        Seq<ChannelId> locked
    )
    {
        Seq<string> ended =
        [
            .. muted.IsEmpty ? Seq<string>() : [Count(muted.Count, "mute")],
            .. locked.IsEmpty ? Seq<string>() : [Count(locked.Count, "lock")],
        ];
        Seq<string> steps =
        [
            .. muted.IsEmpty
                ? Seq<string>()
                : [$"`/Unmute` on {Listed(muted.Map(user => $"<@{user.Value}>"))}"],
            .. locked.IsEmpty
                ? Seq<string>()
                : [$"`/Unlock` on {Listed(locked.Map(channel => $"<#{channel.Value}>"))}"],
        ];
        return new GuildIssue(
            guildId,
            "moderation.ended-while-away",
            $"While I was away, {string.Join(" and ", ended)} ended, but I couldn't lift them.",
            $"Use {string.Join(" and ", steps)} if they're still in place.",
            new IssueCheck.None(),
            IssueFix.ByHand
        );
    }

    /// <summary>The bot lost Manage Messages in a locked thread, so posts there stay.</summary>
    public static GuildIssue CannotEnforceThreadLock(GuildId guildId, ChannelId threadId) =>
        new(
            guildId,
            $"lock.cannot-enforce:{threadId}",
            $"<#{threadId}> is locked, but I could not remove a post in it.",
            $"{Step(ManualSteps.Grant("that thread's channel", [DiscordPermission.ManageMessages], _style))}.",
            new IssueCheck.CanLock(threadId),
            IssueFix.DiagnosticsFix
        );

    /// <summary>"a", "a and b", "a, b and c"; past ten, "and N more".</summary>
    private static string Listed(Seq<string> items)
    {
        var shown = items.Take(10).ToSeq();
        var rest = items.Count - shown.Count;
        var parts = rest > 0 ? shown.Add($"{rest} more") : shown;
        return parts.Count == 1
            ? parts[0]
            : $"{string.Join(", ", parts.Take(parts.Count - 1))} and {parts[parts.Count - 1]}";
    }

    public static GuildIssue CannotUnmuteMember(GuildId guildId, UserId userId) =>
        new(
            guildId,
            $"mute.cannot-unmute:{userId}",
            $"I could not remove the mute role from <@{userId}> when their mute ended. I will try again for about "
                + "15 minutes, then leave it for you to remove by hand.",
            _muteRoleFix,
            new IssueCheck.None(),
            IssueFix.ByHand
        );

    private static string Count(int count, string noun) =>
        count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    public static GuildIssue CannotMuteMember(GuildId guildId, UserId userId) =>
        new(
            guildId,
            $"mute.cannot-mute:{userId}",
            $"I could not give the mute role to <@{userId}>. Their mute is recorded, and I will keep trying until it ends.",
            _muteRoleFix,
            new IssueCheck.None(),
            IssueFix.ByHand
        );

    public static GuildIssue MuteRoleMissing(GuildId guildId) =>
        new(
            guildId,
            "mute.role-missing",
            "The configured mute role no longer exists, so I could not give it to, or take it from, a muted member.",
            "Run `/Mutes Create` to make a new mute role, or `/Mutes Set` to choose an existing one, then remove the old role from the member by hand.",
            new IssueCheck.MuteRoleUsable(),
            IssueFix.ByHand
        );

    public static GuildIssue CannotGiveSpamMuteRole(GuildId guildId, RoleId roleId) =>
        new(
            guildId,
            "spam.cannot-mute",
            $"I caught spam but could not give the mute role {MentionText.Of(roleId)}, so nobody was muted.",
            _muteRoleFix,
            new IssueCheck.MuteRoleUsable(),
            IssueFix.ByHand
        );

    /// <summary>The spam filter couldn't delete what it caught. Once a day per channel.</summary>
    public static GuildIssue CannotDeleteSpam(GuildId guildId, ChannelId channelId) =>
        new(
            guildId,
            $"spam.cannot-delete:{channelId.Value}",
            $"I caught spam in {MentionText.Of(channelId)} but could not delete it.",
            $"{Step(ManualSteps.Grant("that channel", [DiscordPermission.ManageMessages], _style))}.",
            new IssueCheck.PermissionsIn(channelId, [DiscordPermission.ManageMessages]),
            IssueFix.DiagnosticsFix
        );

    public static GuildIssue SpamMuteRoleMissing(GuildId guildId) =>
        new(
            guildId,
            "spam.mute-role-missing",
            "I caught spam but the configured mute role no longer exists, so nobody was muted.",
            "Run `/Mutes Create` to make a new mute role, or `/Mutes Set` to choose an existing one.",
            new IssueCheck.MuteRoleUsable(),
            IssueFix.ByHand
        );

    public static GuildIssue CannotReadAuditLog(GuildId guildId) =>
        new(
            guildId,
            "audit-log.forbidden",
            "I cannot read the audit log, so I cannot tell who deleted messages or banned members outside my commands.",
            $"{Step(ManualSteps.InServer([DiscordPermission.ViewAuditLog], _style))}.",
            new IssueCheck.PermissionInServer(DiscordPermission.ViewAuditLog),
            IssueFix.ByHand
        );

    /// <summary>The permission whose name Discord's settings show as <paramref name="name" />.</summary>
    [Pure]
    public static Option<DiscordPermission> PermissionNamed(string name) =>
        toSeq(Enum.GetValues<DiscordPermission>())
            .Find(permission => PermissionNames.Of(permission) == name);
}
