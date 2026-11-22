// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.RegularExpressions;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain;
using LanguageExt;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>What a lock acts on (spec 3.5, section 3.2). Only <see cref="Of" /> makes one, from the channel's type.</summary>
public abstract record LockTarget
{
    private LockTarget()
    {
    }

    public abstract ChannelSnapshot Snapshot { get; init; }

    /// <summary>A text, voice, stage, forum or category channel: locked through @everyone's overwrite.</summary>
    public sealed record Channel(ChannelSnapshot Snapshot, DiscordPermissions LockSet) : LockTarget;

    /// <summary>A public or private thread: locked by deleting what's posted (KI-20).</summary>
    public sealed record Thread(ChannelSnapshot Snapshot) : LockTarget;

    [Pure]
    public static Validation<Error, LockTarget> Of(ChannelSnapshot channel) => channel.Type switch
    {
        DiscordChannelType.Text or DiscordChannelType.Category or DiscordChannelType.GuildForum
            or DiscordChannelType.Voice or DiscordChannelType.Stage =>
            Success<Error, LockTarget>(new Channel(channel, LockPermissions.SetFor(channel.Type))),
        DiscordChannelType.PublicThread or DiscordChannelType.PrivateThread =>
            Success<Error, LockTarget>(new Thread(channel)),
        _ => Fail<Error, LockTarget>(new Invalid($"I can't lock {KindOf(channel.Type)}."))
    };

    [Pure]
    private static string KindOf(DiscordChannelType type) => type switch
    {
        DiscordChannelType.News => "announcement channels",
        DiscordChannelType.NewsThread => "announcement threads",
        DiscordChannelType.GuildMedia => "media channels",
        DiscordChannelType.Private or DiscordChannelType.Group => "direct messages",
        _ => "that kind of channel"
    };
}

/// <summary>The lock bits of @everyone's overwrite from before a lock, as stored (spec 3.5, section 3.2).</summary>
public readonly record struct CapturedOverwrite(
    PreviouslyAllowedPermissions Allowed,
    PreviouslyDeniedPermissions Denied)
{
    [Pure]
    public static CapturedOverwrite Of(ChannelLock channelLock) =>
        new(channelLock.PreviouslyAllowed, channelLock.PreviouslyDenied);

    public DiscordPermissions AllowedPermissions => new(new System.Numerics.BigInteger(this.Allowed.Permissions));
    public DiscordPermissions DeniedPermissions => new(new System.Numerics.BigInteger(this.Denied.Permissions));
}

/// <summary>
///     The lock's permission rules (spec 3.5, section 3.2). Pure. A lock changes only @everyone's overwrite, and only
///     the lock set's bits in it: every other bit, before, during and after, stays as the server has it (MOD-153).
/// </summary>
public static class LockPermissions
{
    /// <summary>
    ///     What a lock denies on a channel of this type: the voice set on voice and stage channels (KI-56), both sets on
    ///     a category, whose overwrite reaches the text and voice channels synced to it, and the text set otherwise.
    /// </summary>
    [Pure]
    public static DiscordPermissions SetFor(DiscordChannelType type) => type switch
    {
        DiscordChannelType.Voice or DiscordChannelType.Stage => PermissionValues.VoiceLockPermissions,
        DiscordChannelType.Category => PermissionValues.LockPermissions | PermissionValues.VoiceLockPermissions,
        _ => PermissionValues.LockPermissions
    };

    /// <summary>The overwrite's lock bits, which the unlock puts back. Every other bit is left out: it isn't the lock's.</summary>
    [Pure]
    public static CapturedOverwrite Capture(Overwrite current, DiscordPermissions lockSet) =>
        new(new PreviouslyAllowedPermissions(ToBits(current.Allowed & lockSet)),
            new PreviouslyDeniedPermissions(ToBits(current.Denied & lockSet)));

    /// <summary>The lock set denied, and no longer allowed; every other bit as it is.</summary>
    [Pure]
    public static Overwrite Locked(Overwrite current, DiscordPermissions lockSet) =>
        new(current.Allowed & ~lockSet, current.Denied | lockSet);

    /// <summary>The lock set's bits back to what they were before the lock; every other bit as it is now.</summary>
    [Pure]
    public static Overwrite Restored(Overwrite current, CapturedOverwrite before, DiscordPermissions lockSet) =>
        new((current.Allowed & ~lockSet) | (before.AllowedPermissions & lockSet),
            (current.Denied & ~lockSet) | (before.DeniedPermissions & lockSet));

    /// <summary>Already locked: setting it again would change nothing, so no request is sent.</summary>
    [Pure]
    public static bool IsLocked(Overwrite current, DiscordPermissions lockSet) => Locked(current, lockSet) == current;

    /// <summary>Already as it was before the lock: nothing to restore.</summary>
    [Pure]
    public static bool IsRestored(Overwrite current, CapturedOverwrite before, DiscordPermissions lockSet) =>
        Restored(current, before, lockSet) == current;

    /// <summary>
    ///     Discord checks the moderator only in the channel the command is run in, so without this a moderator of one
    ///     channel could lock any other (M-4). Channel-level on purpose: channel moderators may lock their own.
    /// </summary>
    [Pure]
    public static bool ModeratorCan(DiscordPermissions inTarget) =>
        inTarget.HasPermission(DiscordPermission.Administrator)
        || inTarget.HasPermission(DiscordPermission.ManageMessages);

    /// <summary>The moderator's refusal (M-4).</summary>
    [Pure]
    public static Forbidden ModeratorRefusal(ChannelId channel) =>
        new($"You need **Manage Messages** in <#{channel.Value}> to lock or unlock it.");

    /// <summary>
    ///     The permission the bot lacks to lock or unlock the target, or None (spec 3.5, section 2.1, OQ-6). Discord:
    ///     "Only permissions your bot has in the guild or parent channel (if applicable) can be allowed/denied (unless
    ///     your bot has a MANAGE_ROLES overwrite in the channel)", and an administrator bypasses overwrites. A thread
    ///     needs Manage Messages, since its lock deletes what's posted.
    /// </summary>
    /// <param name="inTarget">The bot's permissions in the target, overwrites included.</param>
    /// <param name="inServer">The bot's permissions from its roles, with no channel's overwrites.</param>
    /// <param name="inParent">The bot's permissions in the target's category, when it has one.</param>
    /// <param name="botOverwriteAllows">What the bot's own overwrites in the target allow (its member's and roles').</param>
    [Pure]
    public static Option<DiscordPermission> BotLacks(LockTarget target, DiscordPermissions inTarget,
        DiscordPermissions inServer, Option<DiscordPermissions> inParent, DiscordPermissions botOverwriteAllows)
    {
        if (inServer.HasPermission(DiscordPermission.Administrator))
            return None;
        if (!inTarget.HasPermission(DiscordPermission.ViewChannel))
            return DiscordPermission.ViewChannel;

        return target switch
        {
            LockTarget.Thread => inTarget.HasPermission(DiscordPermission.ManageMessages)
                ? None
                : DiscordPermission.ManageMessages,
            LockTarget.Channel channel => !inTarget.HasPermission(DiscordPermission.ManageRoles)
                ? DiscordPermission.ManageRoles
                : botOverwriteAllows.HasPermission(DiscordPermission.ManageRoles)
                    ? None
                    : toSeq(channel.LockSet).Find(bit =>
                        !inServer.HasPermission(bit) && !inParent.Exists(parent => parent.HasPermission(bit))),
            _ => throw new UnreachableException($"Unhandled lock target {target}.")
        };
    }

    /// <summary>
    ///     The bot's refusal: the missing-permission reply and the guild issue (spec 1.4), naming the permission and
    ///     <c>/Mutes Refresh</c>, which gives the bot what a lock needs on every channel (spec 3.5, section 2.7).
    /// </summary>
    [Pure]
    public static Forbidden BotRefusal(GuildId guild, ChannelId channel, DiscordPermission missing)
    {
        var name = NameOf(missing);
        return new Forbidden(
            $"I can't lock or unlock <#{channel.Value}>: I need **{name}** there. "
            + "`/Mutes Refresh` gives me what locks need on every channel.",
            new BotRefusal(guild, channel, name, $"lock or unlock <#{channel.Value}>"));
    }

    /// <summary>
    ///     A permission's name as Discord's settings show it: "Manage Roles", "Send Messages in Threads". DSharpPlus's
    ///     own names are the enum's ("ViewChannel"), so the ones a lock can name are spelled out; any other is split.
    /// </summary>
    [Pure]
    public static string NameOf(DiscordPermission permission) => permission switch
    {
        DiscordPermission.ViewChannel => "View Channel",
        DiscordPermission.ManageRoles => "Manage Roles",
        DiscordPermission.ManageMessages => "Manage Messages",
        DiscordPermission.SendMessages => "Send Messages",
        DiscordPermission.SendThreadMessages => "Send Messages in Threads",
        DiscordPermission.SendTtsMessages => "Send Text-to-Speech Messages",
        DiscordPermission.AddReactions => "Add Reactions",
        DiscordPermission.Connect => "Connect",
        DiscordPermission.Speak => "Speak",
        _ => Regex.Replace(permission.ToString(), "(?<=[a-z])(?=[A-Z])", " ")
    };

    /// <summary>
    ///     The stored form of a lock's bits (MOD-14): built from the flags, not by parsing <c>ToString()</c>. Every lock
    ///     bit is below 63, so it fits a <c>bigint</c>; anything higher is left out, as it can't be a lock bit.
    /// </summary>
    [Pure]
    public static long ToBits(DiscordPermissions permissions) =>
        toSeq(permissions).Fold(0L, (bits, permission) =>
            (int)permission < 63 ? bits | (1L << (int)permission) : bits);
}

/// <summary>
///     Where a text command points (spec 3.5, section 2.1.1): a channel the shell already holds, or an id the core
///     looks up.
/// </summary>
public abstract record TargetInput
{
    private TargetInput()
    {
    }

    /// <summary>Slash's resolved channel, or the channel the command was run in.</summary>
    public sealed record Known(ChannelSnapshot Channel) : TargetInput;

    /// <summary>A text mention, link or id: not looked up yet.</summary>
    public sealed record ById(ChannelId Channel) : TargetInput;
}

/// <summary>
///     The text shapes of a channel (spec 3.5, section 2.1.1). Pure. Only the shape counts, never a name: DSharpPlus's
///     own converter matches names ignoring case, which would turn a reason starting with "spam" into a lock of #spam.
/// </summary>
public static partial class ChannelShape
{
    /// <summary>The channel's id when <paramref name="word" /> is a mention, a link to this server, or a bare id.</summary>
    [Pure]
    public static Option<ChannelId> Parse(string word, GuildId guild)
    {
        if (MentionPattern().Match(word) is { Success: true } mention)
            return Id(mention.Groups[1].Value);
        if (LinkPattern().Match(word) is { Success: true } link)
            return link.Groups[1].Value == guild.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                ? Id(link.Groups[2].Value)
                : None;
        return BarePattern().IsMatch(word) ? Id(word) : None;
    }

    private static Option<ChannelId> Id(string digits) =>
        ulong.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
            out var id)
            ? new ChannelId(id)
            : None;

    // A snowflake has 17 to 20 digits; a length has at most 6 (ModerationDuration.Parse), so the two can't be confused.
    [GeneratedRegex(@"^<#(\d{17,20})>$", RegexOptions.CultureInvariant)]
    private static partial Regex MentionPattern();

    [GeneratedRegex(@"^https?://(?:(?:ptb|canary)\.)?discord(?:app)?\.com/channels/(\d+)/(\d{17,20})/?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"^\d{17,20}$", RegexOptions.CultureInvariant)]
    private static partial Regex BarePattern();
}

/// <summary>
///     The overwrite <c>/Mutes Refresh</c> and <c>/Mutes Create</c> give the bot itself on each channel (spec 3.5,
///     section 2.7, OQ-10). Pure.
/// </summary>
public static class BotOverwrite
{
    /// <summary>
    ///     Manage Roles: Discord's exception, so the bot may deny Connect and Speak in a lock (and the mute role's
    ///     overwrite) without holding them. View Channel: it sees what it locks. Send Messages, Embed Links and Add
    ///     Reactions: a lock's @everyone deny applies to the bot too. Manage Messages: threads take their parent's
    ///     overwrites, so a thread lock can delete.
    /// </summary>
    public static DiscordPermissions Allows =>
        new(DiscordPermission.ManageRoles, DiscordPermission.ViewChannel, DiscordPermission.SendMessages,
            DiscordPermission.EmbedLinks, DiscordPermission.AddReactions, DiscordPermission.ManageMessages);

    /// <summary>The bot's overwrite with <see cref="Allows" /> added; everything else in it stays.</summary>
    [Pure]
    public static Overwrite Merge(Overwrite existing) =>
        new(existing.Allowed | Allows, existing.Denied & ~Allows);

    /// <summary>Already allows all of it: no request.</summary>
    [Pure]
    public static bool IsSet(Overwrite existing) => Merge(existing) == existing;
}
