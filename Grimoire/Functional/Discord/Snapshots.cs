// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Functional.Discord;

/// <summary>A guild's name and owner.</summary>
/// <summary>A guild: its name, owner, icon and the ids of its roles.</summary>
public sealed record GuildSnapshot(
    GuildId Id,
    string Name,
    UserId Owner,
    Option<string> IconUrl = default,
    Seq<RoleId> Roles = default
)
{
    [Pure]
    public static GuildSnapshot From(DiscordGuild guild) =>
        new(
            new GuildId(guild.Id),
            guild.Name,
            new UserId(guild.OwnerId),
            Optional(guild.IconUrl),
            toSeq(guild.Roles.Keys.Select(id => new RoleId(id)).ToArray())
        );
}

public sealed record MessageSnapshot(
    MessageId Id,
    ChannelId Channel,
    Option<GuildId> Guild,
    UserId Author,
    string Content,
    DateTimeOffset CreatedAt,
    Option<DateTimeOffset> EditedAt,
    Seq<string> AttachmentUrls
)
{
    [Pure]
    public static MessageSnapshot From(DiscordMessage message) =>
        new(
            new MessageId(message.Id),
            new ChannelId(message.ChannelId),
            Optional(message.Channel?.GuildId).Map(id => new GuildId(id)),
            new UserId(message.Author?.Id ?? 0),
            message.Content,
            message.Timestamp,
            Optional(message.EditedTimestamp),
            AttachmentUrlsOf(message.Attachments.Select(attachment => attachment.Url))
        );

    /// <summary>The attachments' URLs, without the ones Discord sent empty or not at all.</summary>
    [Pure]
    public static Seq<string> AttachmentUrlsOf(IEnumerable<string?> urls) =>
        toSeq(urls.OfType<string>().Where(url => url.Length > 0).ToArray());
}

/// <summary>A ban as Discord holds it: the reason given when it was made, if any.</summary>
public sealed record BanSnapshot(UserId User, Option<string> Reason);

/// <summary>The newest audit log entry of one kind, when it's about the asked-for target.</summary>
/// <param name="Responsible">None when Discord doesn't say who did it.</param>
public sealed record AuditLogSnapshot(
    UserId Target,
    Option<UserId> Responsible,
    Option<string> Reason
);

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
    Option<string> Reason
);

/// <summary>An audit log entry's id. Never stored.</summary>
public readonly record struct AuditEntryId(ulong Value);

/// <summary>Which delete entries to read: one member's messages, or a bulk delete.</summary>
public enum DeleteAuditKind
{
    Message,
    Bulk,
}

/// <summary>The audit log entries the ban events look up.</summary>
public enum AuditLogAction
{
    Ban,
    Unban,
}

/// <summary>A channel or role a setting names.</summary>
public closed record SettingTarget
{
    public sealed record Channel(ChannelId Id) : SettingTarget;

    public sealed record Role(RoleId Id) : SettingTarget;

    /// <summary>This case as a <see cref="SettingTarget" />.</summary>
    public SettingTarget As() => this;
}

/// <summary>What Discord says about a channel or role a setting names. Only <c>Deleted</c> means it's gone.</summary>
public closed record TargetExistence
{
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

    /// <summary>This case as a <see cref="TargetExistence" />.</summary>
    public TargetExistence As() => this;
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
    Option<string> IconUrl = default
)
{
    /// <summary>The @everyone role: the one whose id is the guild's.</summary>
    public RoleSnapshot Everyone =>
        this
            .Roles.Find(role => role.Id.Value == this.Guild.Value)
            .IfNone(() =>
                new RoleSnapshot(
                    new RoleId(this.Guild.Value),
                    this.Guild,
                    "@everyone",
                    0,
                    DiscordPermissions.None,
                    false
                )
            );

    /// <summary>A copy of the guild as DSharpPlus returned it, with <paramref name="bot" /> as the bot.</summary>
    [Pure]
    public static GuildLayout From(DiscordGuild guild, DiscordMember bot)
    {
        var id = new GuildId(guild.Id);
        return Of(
            id,
            guild.Roles.Values.Select(role => RoleSnapshot.From(id, role)),
            guild
                .Channels.Values.Where(channel => !channel.IsThread)
                .Select(channel => (ChannelLayout.From(channel), channel.Position)),
            MemberSnapshot.From(bot),
            Optional(guild.IconUrl)
        );
    }

    /// <summary>
    ///     A layout of <paramref name="roles" /> and <paramref name="channels" />, each ordered as Discord lists them:
    ///     by position, then by id.
    /// </summary>
    [Pure]
    public static GuildLayout Of(
        GuildId guild,
        IEnumerable<RoleSnapshot> roles,
        IEnumerable<(ChannelLayout Layout, int Position)> channels,
        MemberSnapshot bot,
        Option<string> icon
    ) =>
        new(
            guild,
            Ordered(roles),
            toSeq(
                channels
                    .OrderBy(channel => channel.Position)
                    .ThenBy(channel => channel.Layout.Channel.Id.Value)
                    .Select(channel => channel.Layout)
                    .ToArray()
            ),
            bot,
            icon
        );

    private static Seq<RoleSnapshot> Ordered(IEnumerable<RoleSnapshot> roles) =>
        toSeq(roles.OrderBy(role => role.Position).ThenBy(role => role.Id.Value).ToArray());

    /// <summary>The layout with <paramref name="role" /> in it, replacing a role with the same id.</summary>
    [Pure]
    public GuildLayout WithRole(RoleSnapshot role) =>
        this with
        {
            Roles = Ordered(this.Roles.Filter(held => held.Id != role.Id).Add(role)),
        };

    /// <summary>
    ///     The layout with each written overwrite in place of the target's old one, or added, as Discord holds them
    ///     after the writes. A write for a channel that isn't in the layout changes nothing.
    /// </summary>
    [Pure]
    public GuildLayout Apply(
        Seq<(ChannelId Channel, OverwriteTarget Target, Overwrite Value)> written
    ) =>
        this with
        {
            Channels = this.Channels.Map(channel =>
                written
                    .Filter(write => write.Channel == channel.Channel.Id)
                    .Fold(channel, (current, write) =>
                        current with
                        {
                            Overwrites = current.Overwrites.Exists(entry =>
                                entry.Target == write.Target
                            )
                                ? current.Overwrites.Map(entry =>
                                    entry.Target == write.Target
                                        ? new OverwriteSnapshot(write.Target, write.Value)
                                        : entry
                                )
                                : current.Overwrites.Add(
                                    new OverwriteSnapshot(write.Target, write.Value)
                                ),
                        }
                    )
            ),
        };

    [Pure]
    public Option<ChannelLayout> Channel(ChannelId id) =>
        this.Channels.Find(channel => channel.Channel.Id == id);
}

public sealed record RoleSnapshot(
    RoleId Id,
    GuildId Guild,
    string Name,
    int Position,
    DiscordPermissions Permissions,
    bool IsManaged
)
{
    /// <summary>
    ///     Tagged with a bot's id: a bot integration's own role, this bot's included. Other managed roles, such as
    ///     Server Booster, aren't.
    /// </summary>
    public bool IsBotRole { get; init; }

    /// <summary>Anyone may ping it.</summary>
    public bool IsMentionable { get; init; }

    [Pure]
    public static RoleSnapshot From(GuildId guild, DiscordRole role) =>
        new(new RoleId(role.Id), guild, role.Name, role.Position, role.Permissions, role.IsManaged)
        {
            IsBotRole = role.Tags?.BotId is not null,
            IsMentionable = role.IsMentionable,
        };
}

/// <summary>A channel and its permission overwrites.</summary>
public sealed record ChannelLayout(ChannelSnapshot Channel, Seq<OverwriteSnapshot> Overwrites)
{
    [Pure]
    public static ChannelLayout From(DiscordChannel channel) =>
        new(
            ChannelSnapshot.From(channel),
            toSeq(channel.PermissionOverwrites.Select(OverwriteSnapshot.From).ToArray())
        );
}

public sealed record ChannelSnapshot(
    ChannelId Id,
    Option<GuildId> Guild,
    string Name,
    DiscordChannelType Type,
    Option<ChannelId> Parent
)
{
    [Pure]
    public static ChannelSnapshot From(DiscordChannel channel) =>
        new(
            channel.GetChannelId(),
            Optional(channel.GuildId).Map(id => new GuildId(id)),
            channel.Name ?? string.Empty,
            channel.Type,
            Optional(channel.ParentId).Map(id => new ChannelId(id))
        );
}

/// <summary>One of a channel's permission overwrites.</summary>
public sealed record OverwriteSnapshot(OverwriteTarget Target, Overwrite Value)
{
    [Pure]
    public static OverwriteSnapshot From(DiscordOverwrite overwrite) =>
        new(
            OverwriteTarget.Of(overwrite.Type, overwrite.Id),
            new Overwrite(overwrite.Allowed, overwrite.Denied)
        );
}

/// <summary>Whom a channel permission overwrite is for.</summary>
public closed record OverwriteTarget
{
    public sealed record Role(RoleId Id) : OverwriteTarget;

    public sealed record Member(UserId Id) : OverwriteTarget;

    /// <summary>A member's overwrite for <see cref="DiscordOverwriteType.Member" />, else a role's.</summary>
    [Pure]
    public static OverwriteTarget Of(DiscordOverwriteType type, ulong id) =>
        type is DiscordOverwriteType.Member
            ? new Member(new UserId(id)).As()
            : new Role(new RoleId(id)).As();

    /// <summary>This case as a <see cref="OverwriteTarget" />.</summary>
    public OverwriteTarget As() => this;
}

/// <summary>An overwrite's allows and denies, without whom it's for. None/None when a channel has none.</summary>
public readonly record struct Overwrite(DiscordPermissions Allowed, DiscordPermissions Denied)
{
    public static Overwrite None => new(DiscordPermissions.None, DiscordPermissions.None);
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
    Option<DateTimeOffset> TimedOutUntil
)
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
        this
            .Nickname.Filter(name => name.Length > 0)
            .IfNone(() => this.User.GlobalName.IfNone(this.User.Username.Value));

    /// <summary>The highest position among the member's roles other than <paramref name="ignoring" />; 0 with none.</summary>
    [Pure]
    public int Rank(Option<RoleId> ignoring) =>
        this
            .RolePositions.Filter((role, _) => !ignoring.Exists(ignored => ignored == role))
            .Values.Fold(0, Math.Max);

    /// <summary>The member as it is now, with its cached roles read once.</summary>
    [Pure]
    public static MemberSnapshot From(DiscordMember member)
    {
        var roles = member.Roles.ToArray();
        return new MemberSnapshot(
            new GuildId(member.Guild.Id),
            UserSnapshot.From(member),
            Optional(member.Nickname),
            member.GuildAvatarUrl ?? member.AvatarUrl,
            toSeq(roles.Select(role => new RoleId(role.Id)).ToArray()),
            TopPositionOf(member, roles),
            member.Permissions,
            member.JoinedAt,
            Optional(member.CommunicationDisabledUntil)
        )
        {
            RolePositions = toHashMap(roles.Select(role => (new RoleId(role.Id), role.Position))),
            Colour = member.Color.PrimaryColor,
        };
    }

    /// <summary>
    ///     <c>DiscordMember.Hierarchy</c> without its throw: the owner is top, and a role the guild cache doesn't
    ///     hold counts for nothing, so a member whose roles are all uncached is at 0, like a member with none.
    /// </summary>
    [Pure]
    private static int TopPositionOf(DiscordMember member, DiscordRole[] roles) =>
        TopPosition(member.IsOwner, roles.Select(role => role.Position));

    /// <summary>The owner is top; anyone else is at their highest role's position, or 0 with none.</summary>
    [Pure]
    public static int TopPosition(bool isOwner, IEnumerable<int> rolePositions) =>
        isOwner ? int.MaxValue : rolePositions.DefaultIfEmpty(0).Max();
}

public sealed record UserSnapshot(
    UserId Id,
    Username Username,
    Option<string> GlobalName,
    string AvatarUrl,
    bool IsBot
)
{
    [Pure]
    public static UserSnapshot From(DiscordUser user) =>
        new(
            user.GetUserId(),
            Username.FromDiscord(user.Username),
            GlobalNameOf(user.GlobalName),
            user.AvatarUrl,
            user.IsBot
        );

    /// <summary>The user's global name; None when they have none or it's empty.</summary>
    [Pure]
    public static Option<string> GlobalNameOf(string? globalName) =>
        Optional(globalName).Filter(name => name.Length > 0);
}

/// <summary>A guild's invites, and whether the guild has a vanity URL.</summary>
public sealed record InviteListing(Seq<InviteSnapshot> Invites, bool HasVanityUrl);

/// <summary>One of a guild's invites as Discord listed it.</summary>
/// <param name="Inviter">None for an invite Discord sends without one, such as an integration's.</param>
public sealed record InviteSnapshot(
    InviteCode Code,
    InviteUrl Url,
    Option<Username> Inviter,
    int Uses,
    InviteLimit Limit,
    InviteExpiry Expiry
)
{
    [Pure]
    public static InviteSnapshot From(DiscordInvite invite) =>
        new(
            InviteCode.FromDiscord(invite.Code),
            UrlOf(invite.Code),
            Optional(invite.Inviter).Map(user => Username.FromDiscord(user.Username)),
            invite.Uses,
            InviteLimit.Of(invite.MaxUses),
            InviteExpiry.Of(invite.CreatedAt, invite.MaxAge)
        );

    /// <summary>The invite's link.</summary>
    [Pure]
    public static InviteUrl UrlOf(string code) =>
        InviteUrl.FromDiscord($"https://discord.gg/{code}");
}

/// <summary>How many times an invite can be used.</summary>
public closed record InviteLimit
{
    /// <summary>Discord's <c>max_uses</c>, where 0 is unlimited.</summary>
    [Pure]
    public static InviteLimit Of(int maxUses) => maxUses > 0 ? new UpTo(maxUses) : new Unlimited();

    /// <summary>Whether <paramref name="uses" /> leaves exactly one use.</summary>
    [Pure]
    public abstract bool HasOneLeft(int uses);

    public sealed record Unlimited : InviteLimit
    {
        public override bool HasOneLeft(int uses) => false;
    }

    public sealed record UpTo(int Max) : InviteLimit
    {
        public override bool HasOneLeft(int uses) => uses + 1 == this.Max;
    }

    /// <summary>This case as a <see cref="InviteLimit" />.</summary>
    public InviteLimit As() => this;
}

/// <summary>When an invite stops working.</summary>
public closed record InviteExpiry
{
    /// <summary>Discord's <c>created_at</c> and <c>max_age</c> in seconds, where 0 never expires.</summary>
    [Pure]
    public static InviteExpiry Of(DateTimeOffset createdAt, int maxAgeSeconds) =>
        maxAgeSeconds > 0 ? new At(createdAt.AddSeconds(maxAgeSeconds)) : new Never();

    /// <summary>Whether the invite has stopped working by <paramref name="now" />.</summary>
    [Pure]
    public abstract bool HasPassed(DateTimeOffset now);

    public sealed record Never : InviteExpiry
    {
        public override bool HasPassed(DateTimeOffset now) => false;
    }

    public sealed record At(DateTimeOffset Time) : InviteExpiry
    {
        public override bool HasPassed(DateTimeOffset now) => now >= this.Time;
    }

    /// <summary>This case as a <see cref="InviteExpiry" />.</summary>
    public InviteExpiry As() => this;
}
