// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.RegularExpressions;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain;
using LanguageExt;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>What a lock acts on. Only <see cref="Of" /> makes one, from the channel's type.</summary>
public abstract record LockTarget
{
    private LockTarget()
    {
    }

    public abstract ChannelSnapshot Snapshot { get; init; }

    /// <summary>A text, voice, stage, forum or category channel: locked through @everyone's overwrite.</summary>
    public sealed record Channel(ChannelSnapshot Snapshot, DiscordPermissions LockSet) : LockTarget;

    /// <summary>A public or private thread: locked by deleting what's posted.</summary>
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

/// <summary>The lock bits of @everyone's overwrite from before a lock, as stored.</summary>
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
///     The lock's permission rules. Pure. A lock changes only @everyone's overwrite, and only the lock set's bits in
///     it: every other bit, before, during and after, stays as the server has it.
/// </summary>
public static class LockPermissions
{
    /// <summary>
    ///     What a lock denies on a channel of this type: the voice set on voice and stage channels, both sets on a
    ///     category, whose overwrite reaches the text and voice channels synced to it, and the text set otherwise.
    /// </summary>
    [Pure]
    public static DiscordPermissions SetFor(DiscordChannelType type) => type switch
    {
        DiscordChannelType.Voice or DiscordChannelType.Stage => PermissionValues.VoiceLockPermissions,
        DiscordChannelType.Category => PermissionValues.LockPermissions | PermissionValues.VoiceLockPermissions,
        _ => PermissionValues.LockPermissions
    };

    /// <summary>The overwrite's lock bits, which the unlock puts back. Every other bit is left out.</summary>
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

    /// <summary>Already locked: setting it again would change nothing.</summary>
    [Pure]
    public static bool IsLocked(Overwrite current, DiscordPermissions lockSet) => Locked(current, lockSet) == current;

    /// <summary>Already as it was before the lock: nothing to restore.</summary>
    [Pure]
    public static bool IsRestored(Overwrite current, CapturedOverwrite before, DiscordPermissions lockSet) =>
        Restored(current, before, lockSet) == current;

    /// <summary>
    ///     Whether the moderator may lock or unlock the target: true with Administrator or Manage Messages in the
    ///     target channel itself.
    /// </summary>
    [Pure]
    public static bool ModeratorCan(DiscordPermissions inTarget) =>
        inTarget.HasPermission(DiscordPermission.Administrator)
        || inTarget.HasPermission(DiscordPermission.ManageMessages);

    /// <summary>The moderator's refusal.</summary>
    [Pure]
    public static Forbidden ModeratorRefusal(ChannelId channel) =>
        new($"You need **Manage Messages** in <#{channel.Value}> to lock or unlock it.");

    /// <summary>
    ///     The permission the bot lacks to lock or unlock the target, or None. An administrator lacks nothing.
    ///     Otherwise the bot needs View Channel in the target, and Connect too in a voice or stage channel; a thread then
    ///     needs Manage Messages; a channel needs Manage Roles, and each lock bit in the server or the parent category
    ///     unless the bot's own overwrites in the target allow Manage Roles.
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
        if (target.Snapshot.Type is DiscordChannelType.Voice or DiscordChannelType.Stage
            && !inTarget.HasPermission(DiscordPermission.Connect))
            return DiscordPermission.Connect;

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
    ///     The bot's refusal: the missing-permission reply and the guild issue, naming the permission and what fixes
    ///     it: <c>/Diagnostics Fix</c> when it can, else what to grant by hand.
    /// </summary>
    [Pure]
    public static Forbidden BotRefusal(GuildId guild, ChannelSnapshot channel, DiscordPermission missing, Remedy remedy)
    {
        var name = NameOf(missing);
        return new Forbidden(
            $"I can't lock or unlock <#{channel.Id.Value}>: I need **{name}** there. Fix: "
            + Remedies.Text(remedy, Some(channel), TextStyle.Markdown),
            new BotRefusal(guild, channel.Id, name, $"lock or unlock <#{channel.Id.Value}>"));
    }

    /// <summary>
    ///     What fixes the bot's lack of <paramref name="missing" /> in the target: View Channel, Connect or Manage Roles
    ///     as <c>Remedies.ForBot</c> says; a lock bit only by hand, in the server or with Manage Permissions in the
    ///     target, since the bot can't deny a bit it doesn't hold.
    /// </summary>
    [Pure]
    public static Remedy RemedyFor(LockTarget target, DiscordPermission missing, DiscordPermissions inTarget) =>
        target is LockTarget.Channel channel && channel.LockSet.HasPermission(missing)
                                                && (missing is not DiscordPermission.Connect
                                                    || inTarget.HasPermission(missing))
            ? new Remedy.GrantInServer(target.Snapshot.Id, missing)
            : Remedies.ForBot([(target.Snapshot, inTarget)]);

    /// <summary>
    ///     A permission's name as Discord's settings show it: "Manage Roles", "Send Messages in Threads". The names a
    ///     lock can report are spelled out; any other enum name is split into words.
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
    ///     The stored form of a lock's bits, built from the flags. Bits from 63 up are left out, so the result fits a
    ///     <c>bigint</c>.
    /// </summary>
    [Pure]
    public static long ToBits(DiscordPermissions permissions) =>
        toSeq(permissions).Fold(0L, (bits, permission) =>
            (int)permission < 63 ? bits | (1L << (int)permission) : bits);
}

/// <summary>
///     Where a text command points: a channel the shell already holds, or an id the core looks up.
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
///     The text shapes of a channel: a mention, a link or a bare id. Pure. A channel name is never matched.
/// </summary>
public static partial class ChannelShape
{
    /// <summary>
    ///     The channel's id when <paramref name="word" /> is a mention, a link to this server, or a bare id.
    /// </summary>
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

    [GeneratedRegex(@"^<#(\d{17,20})>$", RegexOptions.CultureInvariant)]
    private static partial Regex MentionPattern();

    [GeneratedRegex(@"^https?://(?:(?:ptb|canary)\.)?discord(?:app)?\.com/channels/(\d+)/(\d{17,20})/?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"^\d{17,20}$", RegexOptions.CultureInvariant)]
    private static partial Regex BarePattern();
}

/// <summary>
///     The overwrite <c>/Diagnostics Fix</c> gives the bot itself on each channel, so it can still lock and reply
///     there. Pure.
/// </summary>
public static class BotOverwrite
{
    /// <summary>View Channel, Send Messages, Embed Links, Add Reactions and Manage Messages.</summary>
    public static DiscordPermissions Allows =>
        new(DiscordPermission.ViewChannel, DiscordPermission.SendMessages, DiscordPermission.EmbedLinks,
            DiscordPermission.AddReactions, DiscordPermission.ManageMessages);

    /// <summary>
    ///     The bot's overwrite with <see cref="Allows" /> added; everything else in it stays, a Manage Roles allow a
    ///     person gave it included.
    /// </summary>
    [Pure]
    public static Overwrite Merge(Overwrite existing) =>
        new(existing.Allowed | Allows, existing.Denied & ~Allows);

}
