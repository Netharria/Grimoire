// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Functional.Discord;

// Copies of what Discord said at the time of a lookup (spec 1.4, section 3.2). DSharpPlus's entities can't be built in
// a test (plan C5), so IDiscordIO returns these instead, and pipelines that call Discord run against a fake. A
// snapshot isn't a domain entity and isn't stored. Each From is the one place its entity is read; a section that needs
// another field adds it there.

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

/// <param name="AvatarUrl">The guild avatar if the member set one, else the user's (SH-4: one lookup, not two).</param>
/// <param name="TopRolePosition">The highest role's position, for the hierarchy checks of sections 3.3–3.5.</param>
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
    ///     Each role's position, for the rank check (spec 3.3). An init property, not a parameter, so a test that doesn't
    ///     rank anyone needn't build it; empty means "no roles that rank".
    /// </summary>
    public HashMap<RoleId, int> RolePositions { get; init; }

    /// <summary>
    ///     The colour of the member's top coloured role, for /UserInfo (spec 3.6). An init property like
    ///     <see cref="RolePositions" />; the default (0) is Discord's "no colour".
    /// </summary>
    public DiscordColor Colour { get; init; }

    /// <summary>The highest position among the member's roles other than <paramref name="ignoring" />; 0 with none.</summary>
    [Pure]
    public int Rank(Option<RoleId> ignoring) =>
        this.RolePositions
            .Filter((role, _) => !ignoring.Exists(ignored => ignored == role))
            .Values
            .Fold(0, Math.Max);

    /// <summary>Server nickname, else global display name, else username: TD-9's display name.</summary>
    public string DisplayName =>
        this.Nickname.Filter(name => name.Length > 0)
            .IfNone(() => this.User.GlobalName.IfNone(this.User.Username.Value));

    /// <summary>
    ///     <c>DiscordMember.Hierarchy</c> without its throw (DSP-10): the owner is top, and a role the guild cache doesn't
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

/// <summary>A guild's name and owner (spec 3.4: the mute expiry's DM names the server).</summary>
public sealed record GuildSnapshot(GuildId Id, string Name, UserId Owner)
{
    [Pure]
    public static GuildSnapshot From(DiscordGuild guild) => new(new GuildId(guild.Id), guild.Name, new UserId(guild.OwnerId));
}

public sealed record RoleSnapshot(
    RoleId Id,
    GuildId Guild,
    string Name,
    int Position,
    DiscordPermissions Permissions,
    bool IsManaged)
{
    [Pure]
    public static RoleSnapshot From(GuildId guild, DiscordRole role) =>
        new(new RoleId(role.Id), guild, role.Name, role.Position, role.Permissions, role.IsManaged);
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

/// <summary>A ban as Discord holds it (spec 3.3): the reason given when it was made, if any.</summary>
public sealed record BanSnapshot(UserId User, Option<string> Reason);

/// <summary>The newest audit log entry of one kind, when it's about the asked-for target (spec 3.3).</summary>
/// <param name="Responsible">None when Discord doesn't say who did it.</param>
public sealed record AuditLogSnapshot(UserId Target, Option<UserId> Responsible, Option<string> Reason);

/// <summary>The audit log entries the ban events look up (spec 3.3).</summary>
public enum AuditLogAction
{
    Ban,
    Unban
}

/// <summary>Whom a channel permission overwrite is for (spec 3.5).</summary>
public abstract record OverwriteTarget
{
    private OverwriteTarget()
    {
    }

    public sealed record Role(RoleId Id) : OverwriteTarget;

    public sealed record Member(UserId Id) : OverwriteTarget;
}

/// <summary>An overwrite's allows and denies, without whom it's for. None/None when a channel has none.</summary>
public readonly record struct Overwrite(DiscordPermissions Allowed, DiscordPermissions Denied)
{
    public static Overwrite None => new(DiscordPermissions.None, DiscordPermissions.None);
}

/// <summary>One of a channel's permission overwrites (spec 3.5).</summary>
public sealed record OverwriteSnapshot(OverwriteTarget Target, Overwrite Value)
{
    [Pure]
    public static OverwriteSnapshot From(DiscordOverwrite overwrite) =>
        new(overwrite.Type is DiscordOverwriteType.Member
                ? new OverwriteTarget.Member(new UserId(overwrite.Id))
                : new OverwriteTarget.Role(new RoleId(overwrite.Id)),
            new Overwrite(overwrite.Allowed, overwrite.Denied));
}
