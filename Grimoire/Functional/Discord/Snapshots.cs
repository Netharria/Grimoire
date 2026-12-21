// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Functional.Discord;

public sealed record ChannelSnapshot(
    ChannelId Id,
    Option<GuildId> Guild,
    string Name,
    DiscordChannelType Type,
    Option<ChannelId> Parent)
{
    [Pure]
    public static ChannelSnapshot From(DiscordChannel channel) =>
        new(channel.GetChannelId(),
            Optional(channel.GuildId).Map(id => new GuildId(id)),
            channel.Name ?? string.Empty,
            channel.Type,
            Optional(channel.ParentId).Map(id => new ChannelId(id)));
}

public sealed record UserSnapshot(
    UserId Id,
    Username Username,
    Option<string> GlobalName,
    string AvatarUrl,
    bool IsBot)
{
    [Pure]
    public static UserSnapshot From(DiscordUser user) =>
        new(user.GetUserId(),
            Username.Create(user.Username),
            Optional(user.GlobalName).Filter(name => name.Length > 0),
            user.AvatarUrl,
            user.IsBot);
}

/// <param name="AvatarUrl">The guild avatar if the member set one, else the user's.</param>
/// <param name="TopRolePosition">The highest role's position, for the hierarchy checks.</param>
public sealed record MemberSnapshot(
    GuildId Guild,
    UserSnapshot User,
    Option<string> Nickname,
    string AvatarUrl,
    Seq<RoleId> Roles,
    int TopRolePosition,
    DiscordPermissions Permissions,
    DateTimeOffset JoinedAt,
    Option<DateTimeOffset> TimedOutUntil)
{
    /// <summary>
    ///     Each role's position, for the rank check. Empty means "no roles that rank".
    /// </summary>
    public HashMap<RoleId, int> RolePositions { get; init; }

    /// <summary>
    ///     The colour of the member's top coloured role, for /UserInfo. The default (0) is Discord's "no colour".
    /// </summary>
    public DiscordColor Colour { get; init; }

    /// <summary>Server nickname, else global display name, else username.</summary>
    public string DisplayName =>
        Nickname.Filter(name => name.Length > 0)
            .IfNone(() => User.GlobalName.IfNone(User.Username.Value));

    /// <summary>The highest position among the member's roles other than <paramref name="ignoring" />; 0 with none.</summary>
    [Pure]
    public int Rank(Option<RoleId> ignoring) =>
        RolePositions
            .Filter((role, _) => !ignoring.Exists(ignored => ignored == role))
            .Values
            .Fold(0, Math.Max);

    /// <summary>
    ///     <c>DiscordMember.Hierarchy</c> without its throw: the owner is top, and a role the guild cache doesn't
    ///     hold counts for nothing, so a member whose roles are all uncached is at 0, like a member with none.
    /// </summary>
    [Pure]
    private static int TopPositionOf(DiscordMember member) =>
        member.IsOwner ? int.MaxValue : member.Roles.Select(role => role.Position).DefaultIfEmpty(0).Max();

    [Pure]
    public static MemberSnapshot From(DiscordMember member) =>
        new(new GuildId(member.Guild.Id),
            UserSnapshot.From(member),
            Optional(member.Nickname),
            member.GuildAvatarUrl ?? member.AvatarUrl,
            toSeq(member.Roles.Select(role => new RoleId(role.Id))),
            TopPositionOf(member),
            member.Permissions,
            member.JoinedAt,
            Optional(member.CommunicationDisabledUntil))
        {
            RolePositions = toHashMap(member.Roles.Select(role => (new RoleId(role.Id), role.Position))),
            Colour = member.Color.PrimaryColor
        };
}

/// <summary>A guild's name and owner.</summary>
public sealed record GuildSnapshot(GuildId Id, string Name, UserId Owner)
{
    [Pure]
    public static GuildSnapshot From(DiscordGuild guild) =>
        new(new GuildId(guild.Id), guild.Name, new UserId(guild.OwnerId));
}

public sealed record RoleSnapshot(
    RoleId Id,
    GuildId Guild,
    string Name,
    int Position,
    DiscordPermissions Permissions,
    bool IsManaged)
{
    /// <summary>
    ///     Tagged with a bot's id: a bot integration's own role, this bot's included. Other managed roles, such as
    ///     Server Booster, aren't.
    /// </summary>
    public bool IsBotRole { get; init; }

    [Pure]
    public static RoleSnapshot From(GuildId guild, DiscordRole role) =>
        new(new RoleId(role.Id), guild, role.Name, role.Position, role.Permissions, role.IsManaged)
        {
            IsBotRole = role.Tags?.BotId is not null
        };
}

public sealed record MessageSnapshot(
    MessageId Id,
    ChannelId Channel,
    Option<GuildId> Guild,
    UserId Author,
    string Content,
    DateTimeOffset CreatedAt,
    Option<DateTimeOffset> EditedAt,
    Seq<string> AttachmentUrls)
{
    [Pure]
    public static MessageSnapshot From(DiscordMessage message) =>
        new(new MessageId(message.Id),
            new ChannelId(message.ChannelId),
            Optional(message.Channel?.GuildId).Map(id => new GuildId(id)),
            new UserId(message.Author?.Id ?? 0),
            message.Content,
            message.Timestamp,
            Optional(message.EditedTimestamp),
            toSeq(message.Attachments.Select(attachment => attachment.Url ?? string.Empty)
                .Where(url => url.Length > 0)));
}

/// <summary>A ban as Discord holds it: the reason given when it was made, if any.</summary>
public sealed record BanSnapshot(UserId User, Option<string> Reason);

/// <summary>The newest audit log entry of one kind, when it's about the asked-for target.</summary>
/// <param name="Responsible">None when Discord doesn't say who did it.</param>
public sealed record AuditLogSnapshot(UserId Target, Option<UserId> Responsible, Option<string> Reason);

/// <summary>An audit log entry's id. Never stored.</summary>
public readonly record struct AuditEntryId(ulong Value);

/// <summary>Which delete entries to read: one member's messages, or a bulk delete.</summary>
public enum DeleteAuditKind
{
    Message,
    Bulk
}

/// <summary>
///     A message delete or bulk delete entry. Discord merges a moderator's deletes of one author's messages in one
///     channel into one entry and raises its <paramref name="Count" />. <paramref name="Author" /> is None for a bulk
///     delete.
/// </summary>
public sealed record DeleteAuditEntry(
    AuditEntryId Id,
    DeleteAuditKind Kind,
    ChannelId Channel,
    Option<UserId> Author,
    Option<UserId> Responsible,
    int Count,
    DateTimeOffset At,
    Option<string> Reason);

/// <summary>The audit log entries the ban events look up.</summary>
public enum AuditLogAction
{
    Ban,
    Unban
}

/// <summary>Whom a channel permission overwrite is for.</summary>
public abstract record OverwriteTarget
{
    private OverwriteTarget()
    {
    }

    public sealed record Role(RoleId Id) : OverwriteTarget;

    public sealed record Member(UserId Id) : OverwriteTarget;
}

/// <summary>A channel or role a setting names.</summary>
public abstract record SettingTarget
{
    private SettingTarget()
    {
    }

    public sealed record Channel(ChannelId Id) : SettingTarget;

    public sealed record Role(RoleId Id) : SettingTarget;
}

/// <summary>What Discord says about a channel or role a setting names. Only <c>Deleted</c> means it's gone.</summary>
public abstract record TargetExistence
{
    private TargetExistence()
    {
    }

    /// <summary>It exists in the server, from DSharpPlus's cache or from Discord.</summary>
    public sealed record Present : TargetExistence;

    /// <summary>Discord answered Unknown Channel or Unknown Role: it was deleted.</summary>
    public sealed record Deleted : TargetExistence;

    /// <summary>Discord refused to show it: it may exist.</summary>
    public sealed record Hidden : TargetExistence;

    /// <summary>A channel of another server.</summary>
    public sealed record OtherGuild : TargetExistence;

    /// <summary>Unknown Guild, or a 404 that names neither: the bot may not be in the server.</summary>
    public sealed record GuildUnreachable : TargetExistence;
}

/// <summary>An overwrite's allows and denies, without whom it's for. None/None when a channel has none.</summary>
public readonly record struct Overwrite(DiscordPermissions Allowed, DiscordPermissions Denied)
{
    public static Overwrite None => new(DiscordPermissions.None, DiscordPermissions.None);
}

/// <summary>One of a channel's permission overwrites.</summary>
public sealed record OverwriteSnapshot(OverwriteTarget Target, Overwrite Value)
{
    [Pure]
    public static OverwriteSnapshot From(DiscordOverwrite overwrite) =>
        new(overwrite.Type is DiscordOverwriteType.Member
                ? new OverwriteTarget.Member(new UserId(overwrite.Id))
                : new OverwriteTarget.Role(new RoleId(overwrite.Id)),
            new Overwrite(overwrite.Allowed, overwrite.Denied));
}

/// <summary>A channel and its permission overwrites.</summary>
public sealed record ChannelLayout(ChannelSnapshot Channel, Seq<OverwriteSnapshot> Overwrites)
{
    [Pure]
    public static ChannelLayout From(DiscordChannel channel) =>
        new(ChannelSnapshot.From(channel),
            toSeq(channel.PermissionOverwrites.Select(OverwriteSnapshot.From).ToArray()));
}

/// <summary>
///     Every role and channel of a guild, with their overwrites, and the bot as a member, as one consistent copy.
///     Threads aren't channels here. Channels are in Discord's order: by position, then by id.
/// </summary>
public sealed record GuildLayout(
    GuildId Guild,
    Seq<RoleSnapshot> Roles,
    Seq<ChannelLayout> Channels,
    MemberSnapshot Bot,
    Option<string> IconUrl = default)
{
    /// <summary>The @everyone role: the one whose id is the guild's.</summary>
    public RoleSnapshot Everyone =>
        Roles.Find(role => role.Id.Value == Guild.Value)
            .IfNone(() => new RoleSnapshot(new RoleId(Guild.Value), Guild, "@everyone", 0,
                DiscordPermissions.None, false));

    /// <summary>A copy of the guild as DSharpPlus returned it, with <paramref name="bot" /> as the bot.</summary>
    [Pure]
    public static GuildLayout From(DiscordGuild guild, DiscordMember bot)
    {
        var id = new GuildId(guild.Id);
        return new GuildLayout(id,
            toSeq(guild.Roles.Values.OrderBy(role => role.Position).ThenBy(role => role.Id)
                .Select(role => RoleSnapshot.From(id, role)).ToArray()),
            toSeq(guild.Channels.Values.Where(channel => !channel.IsThread)
                .OrderBy(channel => channel.Position).ThenBy(channel => channel.Id)
                .Select(ChannelLayout.From).ToArray()),
            MemberSnapshot.From(bot),
            Optional(guild.IconUrl));
    }

    [Pure]
    public Option<ChannelLayout> Channel(ChannelId id) => Channels.Find(channel => channel.Channel.Id == id);

    /// <summary>The layout with <paramref name="role" /> in it, replacing a role with the same id.</summary>
    [Pure]
    public GuildLayout WithRole(RoleSnapshot role) =>
        this with
        {
            Roles = toSeq(Roles.Filter(held => held.Id != role.Id).Add(role)
                .OrderBy(held => held.Position).ThenBy(held => held.Id.Value))
        };

    /// <summary>
    ///     The layout with each written overwrite in place of the target's old one, or added, as Discord holds them
    ///     after the writes. A write for a channel that isn't in the layout changes nothing.
    /// </summary>
    [Pure]
    public GuildLayout Apply(Seq<(ChannelId Channel, OverwriteTarget Target, Overwrite Value)> written) =>
        this with
        {
            Channels = Channels.Map(channel => written
                .Filter(write => write.Channel == channel.Channel.Id)
                .Fold(channel, (current, write) => current with
                {
                    Overwrites = current.Overwrites.Exists(entry => entry.Target == write.Target)
                        ? current.Overwrites.Map(entry => entry.Target == write.Target
                            ? new OverwriteSnapshot(write.Target, write.Value)
                            : entry)
                        : current.Overwrites.Add(new OverwriteSnapshot(write.Target, write.Value))
                }))
        };

    /// <summary>Which channels are synced with which category, worked out once for the whole layout.</summary>
    [Pure]
    public SyncGroups Groups() => SyncGroups.Of(this);

    /// <summary>The channel's category, when the channel is synced with it (<see cref="SyncGroups" />).</summary>
    [Pure]
    public Option<ChannelLayout> SyncedCategory(ChannelLayout channel) => Groups().CategoryOf(channel);

    /// <summary>Where a change to this channel's overwrites is made (<see cref="SyncGroups.For" />).</summary>
    [Pure]
    public Seq<ChannelLayout> FixedTogether(ChannelLayout channel) => Groups().For(channel);
}

/// <summary>
///     The channels synced with each category: those that hold exactly the category's overwrites, in any order.
///     Discord's API has no sync flag; its client shows a channel as synced by the same comparison.
/// </summary>
public sealed record SyncGroups(
    HashMap<ChannelId, ChannelLayout> Categories,
    HashMap<ChannelId, Seq<ChannelLayout>> Synced)
{
    [Pure]
    public static SyncGroups Of(GuildLayout layout)
    {
        var categories = toHashMap(layout.Channels
            .Filter(channel => channel.Channel.Type is DiscordChannelType.Category)
            .Map(category => (category.Channel.Id, category)));
        var overwrites = categories.Map(category => toHashSet(category.Overwrites));
        var synced = layout.Channels
            .Filter(channel => channel.Channel.Parent.Bind(overwrites.Find)
                .Exists(parent => parent.Equals(toHashSet(channel.Overwrites))))
            .Fold(HashMap<ChannelId, Seq<ChannelLayout>>(), (groups, channel) =>
            {
                var category = channel.Channel.Parent.IfNone(default(ChannelId));
                return groups.AddOrUpdate(category, groups.Find(category).IfNone([]).Add(channel));
            });
        return new SyncGroups(categories, synced);
    }

    /// <summary>The channel's category, when the channel is synced with it.</summary>
    [Pure]
    public Option<ChannelLayout> CategoryOf(ChannelLayout channel) =>
        channel.Channel.Parent
            .Filter(parent => Synced.Find(parent).Exists(members =>
                members.Exists(member => member.Channel.Id == channel.Channel.Id)))
            .Bind(Categories.Find);

    /// <summary>
    ///     Where a change to this channel's overwrites is made: the channel alone, or, for a category or a channel
    ///     synced with one, the category and then every channel synced with it, so that they stay synced.
    /// </summary>
    [Pure]
    public Seq<ChannelLayout> For(ChannelLayout channel) =>
        channel.Channel.Type is DiscordChannelType.Category
            ? channel.Cons(Synced.Find(channel.Channel.Id).IfNone([]))
            : CategoryOf(channel).Match(For, () => [channel]);
}

/// <summary>One of a guild's invites as Discord listed it.</summary>
/// <param name="Inviter">None for an invite Discord sends without one, such as an integration's.</param>
public sealed record InviteSnapshot(
    InviteCode Code,
    InviteUrl Url,
    Option<Username> Inviter,
    int Uses,
    InviteLimit Limit,
    InviteExpiry Expiry)
{
    [Pure]
    public static InviteSnapshot From(DiscordInvite invite) =>
        new(InviteCode.Create(invite.Code),
            InviteUrl.Create($"https://discord.gg/{invite.Code}"),
            Optional(invite.Inviter).Map(user => Username.Create(user.Username)),
            invite.Uses,
            InviteLimit.Of(invite.MaxUses),
            InviteExpiry.Of(invite.CreatedAt, invite.MaxAge));
}

/// <summary>A guild's invites, and whether the guild has a vanity URL.</summary>
public sealed record InviteListing(Seq<InviteSnapshot> Invites, bool HasVanityUrl);
