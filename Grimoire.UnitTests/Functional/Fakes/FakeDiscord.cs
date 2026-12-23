// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Diagnostics;
using DSharpPlus.Entities;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using LanguageExt;
using Unit = LanguageExt.Unit;

namespace Grimoire.UnitTests.Functional.Fakes;

/// <summary>
///     Discord as a small in-memory guild. A lookup of something it doesn't hold is <c>NotFound</c>, as Discord would
///     answer. Every call is recorded, in order, in the shared <see cref="Journal" /> as <c>discord Name</c>, and any
///     operation can be told to fail by its name ("Discord.GetMember"). Its retry has no delay.
/// </summary>
public sealed class FakeDiscord(Journal journal) : IDiscordIO
{
    private readonly Atom<Seq<FakeModerationAction>> _actions = Atom(Seq<FakeModerationAction>());

    private readonly Atom<HashMap<(GuildId, AuditLogAction), AuditLogSnapshot>> _auditLog = Atom(
        HashMap<(GuildId, AuditLogAction), AuditLogSnapshot>()
    );

    private readonly Atom<HashMap<(GuildId, UserId), BanSnapshot>> _bans = Atom(
        HashMap<(GuildId, UserId), BanSnapshot>()
    );

    private readonly Atom<HashMap<GuildId, UserId>> _bots = Atom(HashMap<GuildId, UserId>());

    private readonly Atom<Seq<FakeBulkDelete>> _bulkDeletes = Atom(Seq<FakeBulkDelete>());
    private readonly Atom<HashMap<ChannelId, Error>> _channelFailures = Atom(
        HashMap<ChannelId, Error>()
    );
    private readonly Atom<HashMap<ChannelId, ChannelSnapshot>> _channels = Atom(
        HashMap<ChannelId, ChannelSnapshot>()
    );

    private readonly Atom<Seq<(RoleSnapshot Role, string Reason)>> _createdRoles = Atom(
        Seq<(RoleSnapshot, string)>()
    );

    private readonly Atom<Seq<(ChannelId Channel, MessageId Message)>> _deleted = Atom(
        Seq<(ChannelId, MessageId)>()
    );

    private readonly Atom<HashMap<(GuildId, DeleteAuditKind), Seq<DeleteAuditEntry>>> _deletes =
        Atom(HashMap<(GuildId, DeleteAuditKind), Seq<DeleteAuditEntry>>());

    private readonly Atom<Seq<(UserId User, DiscordMessageBuilder Message)>> _directMessages = Atom(
        Seq<(UserId, DiscordMessageBuilder)>()
    );

    private readonly Atom<
        Seq<(ChannelId Channel, MessageId Message, DiscordMessageBuilder Content)>
    > _edited = Atom(Seq<(ChannelId, MessageId, DiscordMessageBuilder)>());

    private readonly Atom<HashMap<SettingTarget, TargetExistence>> _existence = Atom(
        HashMap<SettingTarget, TargetExistence>()
    );

    private readonly Atom<HashMap<string, (Error Error, int Remaining)>> _failures = Atom(
        HashMap<string, (Error, int)>()
    );

    private readonly Atom<HashMap<string, (Error Error, int Successes)>> _failuresAfter = Atom(
        HashMap<string, (Error, int)>()
    );

    private readonly Atom<HashMap<GuildId, GuildSnapshot>> _guilds = Atom(
        HashMap<GuildId, GuildSnapshot>()
    );

    private readonly Atom<HashMap<GuildId, InviteListing>> _invites = Atom(
        HashMap<GuildId, InviteListing>()
    );

    private readonly Atom<HashMap<(GuildId, UserId), MemberSnapshot>> _members = Atom(
        HashMap<(GuildId, UserId), MemberSnapshot>()
    );

    private readonly Atom<HashMap<(ChannelId, MessageId), MessageSnapshot>> _messages = Atom(
        HashMap<(ChannelId, MessageId), MessageSnapshot>()
    );

    private readonly Atom<ulong> _nextMessageId = Atom(9_000UL);

    private readonly Atom<LanguageExt.HashSet<GuildId>> _notJoined = Atom(
        LanguageExt.HashSet<GuildId>.Empty
    );

    private readonly Atom<Seq<FakeOverwriteChange>> _overwriteChanges = Atom(
        Seq<FakeOverwriteChange>()
    );

    private readonly Atom<HashMap<ChannelId, Seq<OverwriteSnapshot>>> _overwrites = Atom(
        HashMap<ChannelId, Seq<OverwriteSnapshot>>()
    );

    private readonly Atom<HashMap<(ChannelId, UserId), DiscordPermissions>> _permissions = Atom(
        HashMap<(ChannelId, UserId), DiscordPermissions>()
    );

    private readonly Atom<Seq<FakeReactionRemoval>> _reactionRemovals = Atom(
        Seq<FakeReactionRemoval>()
    );

    private readonly Atom<Seq<(ChannelId Channel, MessageId Message, string Emoji)>> _reactions =
        Atom(Seq<(ChannelId, MessageId, string)>());

    private readonly Atom<Seq<FakeRoleChange>> _roleChanges = Atom(Seq<FakeRoleChange>());

    private readonly Atom<HashMap<(GuildId, RoleId), RoleSnapshot>> _roles = Atom(
        HashMap<(GuildId, RoleId), RoleSnapshot>()
    );

    private readonly Atom<Seq<(ChannelId Channel, DiscordMessageBuilder Message)>> _sent = Atom(
        Seq<(ChannelId, DiscordMessageBuilder)>()
    );

    private readonly Atom<Seq<string>> _statuses = Atom(Seq<string>());

    private readonly Atom<HashMap<UserId, UserSnapshot>> _users = Atom(
        HashMap<UserId, UserSnapshot>()
    );

    public Seq<(ChannelId Channel, DiscordMessageBuilder Message)> Sent => this._sent.Value;
    public Seq<(UserId User, DiscordMessageBuilder Message)> DirectMessages =>
        this._directMessages.Value;
    public Seq<(ChannelId Channel, MessageId Message)> Deleted => this._deleted.Value;

    /// <summary>The bulk deletes the code asked for, in order.</summary>
    public Seq<FakeBulkDelete> BulkDeletes => this._bulkDeletes.Value;

    /// <summary>Every edit, in order.</summary>
    public Seq<(ChannelId Channel, MessageId Message, DiscordMessageBuilder Content)> Edited =>
        this._edited.Value;

    /// <summary>The roles the code created, with the audit log reason, in order.</summary>
    public Seq<(RoleSnapshot Role, string Reason)> CreatedRoles => this._createdRoles.Value;

    /// <summary>
    ///     A created role isn't held, as before the gateway's role event: <see cref="GetLayout" /> doesn't list it.
    /// </summary>
    public bool HidesCreatedRoles { get; set; }

    /// <summary>The overwrites the code set, in order.</summary>
    public Seq<FakeOverwriteChange> OverwriteChanges => this._overwriteChanges.Value;

    /// <summary>The reactions the code removed, in order.</summary>
    public Seq<FakeReactionRemoval> ReactionRemovals => this._reactionRemovals.Value;

    /// <summary>Sets the guilds <see cref="JoinedGuilds" /> returns: an empty list is "before the guild download".</summary>
    public Option<Seq<GuildId>> Guilds { get; set; }

    /// <summary>Whether the guild download has finished. True unless a test says otherwise.</summary>
    public bool Downloaded { get; set; } = true;

    /// <summary>The role grants and revokes the code asked for, in order.</summary>
    public Seq<FakeRoleChange> RoleChanges => this._roleChanges.Value;

    /// <summary>The bans, unbans and kicks the code asked for, in order.</summary>
    public Seq<FakeModerationAction> Actions => this._actions.Value;

    /// <summary>The bot's reactions, in the order they were added.</summary>
    public Seq<(ChannelId Channel, MessageId Message, string Emoji)> Reactions =>
        this._reactions.Value;

    /// <summary>Every "Watching …" text shown, in order.</summary>
    public Seq<string> Statuses => this._statuses.Value;

    public Schedule ReadRetry => Schedule.recurs(3);

    public IO<GuildSnapshot> GetGuild(GuildId guild) =>
        Call("Discord.GetGuild", () => this._guilds.Value.Find(guild), "That server");

    public IO<ChannelSnapshot> GetChannel(ChannelId channel) =>
        Call("Discord.GetChannel", () => this._channels.Value.Find(channel), "That channel");

    public IO<UserSnapshot> GetUser(UserId user) =>
        Call("Discord.GetUser", () => this._users.Value.Find(user), "That user");

    public IO<MemberSnapshot> GetMember(GuildId guild, UserId user) =>
        Call("Discord.GetMember", () => this._members.Value.Find((guild, user)), "That member");

    /// <summary>The member set by <see cref="HasBot" />; <c>NotFound</c> without one.</summary>
    public IO<MemberSnapshot> GetBotMember(GuildId guild) =>
        Call(
            "Discord.GetBotMember",
            () => this._bots.Value.Find(guild).Bind(bot => this._members.Value.Find((guild, bot))),
            "My own member"
        );

    public IO<RoleSnapshot> GetRole(GuildId guild, RoleId role) =>
        Call("Discord.GetRole", () => this._roles.Value.Find((guild, role)), "That role");

    public IO<MessageSnapshot> GetMessage(ChannelId channel, MessageId message) =>
        Call(
            "Discord.GetMessage",
            () => this._messages.Value.Find((channel, message)),
            "That message"
        );

    public IO<MessageId> SendMessage(ChannelId channel, DiscordMessageBuilder message) =>
        Call(
            "Discord.SendMessage",
            () =>
            {
                this._sent.Swap(sent => sent.Add((channel, message)));
                return Some(new MessageId(this._nextMessageId.Swap(id => id + 1)));
            },
            "That channel"
        );

    /// <summary>Edits a message the fake <c>Has</c> (or sent); any other is <c>NotFound</c>.</summary>
    public IO<Unit> EditMessage(
        ChannelId channel,
        MessageId message,
        DiscordMessageBuilder content
    ) =>
        Call(
            "Discord.EditMessage",
            () =>
                this
                    ._messages.Value.Find((channel, message))
                    .Map(_ =>
                    {
                        this._edited.Swap(edited => edited.Add((channel, message, content)));
                        return unit;
                    }),
            "That message"
        );

    public IO<Unit> SendDirectMessage(UserId user, DiscordMessageBuilder message) =>
        Call(
            "Discord.SendDirectMessage",
            () =>
            {
                this._directMessages.Swap(sent => sent.Add((user, message)));
                return Some(unit);
            },
            "That user"
        );

    /// <summary>Like the live one: a message that's already gone counts as deleted.</summary>
    public IO<Unit> DeleteMessage(ChannelId channel, MessageId message, string reason) =>
        Call(
            "Discord.DeleteMessage",
            () =>
            {
                this._messages.Swap(messages => messages.Remove((channel, message)));
                this._deleted.Swap(deleted => deleted.Add((channel, message)));
                return Some(unit);
            },
            "That message"
        );

    /// <summary>The channel's messages the fake <c>Has</c>, newest (highest id) first, before the given one.</summary>
    public IO<Seq<MessageSnapshot>> GetMessages(
        ChannelId channel,
        Option<MessageId> before,
        int limit
    ) =>
        Call(
            "Discord.GetMessages",
            () =>
                this
                    ._channels.Value.Find(channel)
                    .Map(_ =>
                        toSeq(
                            this._messages.Value.Values.Where(message =>
                                    message.Channel == channel
                                    && before.ForAll(id => message.Id.Value < id.Value)
                                )
                                .OrderByDescending(message => message.Id.Value)
                                .Take(limit)
                        )
                    ),
            "That channel"
        );

    /// <summary>Removes the messages and records the request; refuses fewer than 2 or more than 100, as Discord.</summary>
    public IO<Unit> BulkDelete(ChannelId channel, Seq<MessageId> messages, string reason) =>
        Call(
            "Discord.BulkDelete",
            () =>
                this
                    ._channels.Value.Find(channel)
                    .Map(_ =>
                    {
                        if (messages.Count is < 2 or > 100)
                            throw new InvalidOperationException(
                                $"A bulk delete takes 2 to 100 messages, not {messages.Count}."
                            );
                        this._messages.Swap(held =>
                            messages.Fold(held, (kept, message) => kept.Remove((channel, message)))
                        );
                        this._bulkDeletes.Swap(deletes =>
                            deletes.Add(new FakeBulkDelete(channel, messages, reason))
                        );
                        return unit;
                    }),
            "That channel"
        );

    /// <summary>Like Discord: anyone can be banned, member or not; a banned member leaves the guild.</summary>
    public IO<Unit> Ban(GuildId guild, UserId user, Option<string> reason) =>
        Call(
            "Discord.Ban",
            () =>
            {
                this._bans.Swap(bans =>
                    bans.AddOrUpdate((guild, user), new BanSnapshot(user, reason))
                );
                this._members.Swap(members => members.Remove((guild, user)));
                this._actions.Swap(actions =>
                    actions.Add(new FakeModerationAction("ban", guild, user, reason))
                );
                return Some(unit);
            },
            "That user"
        );

    /// <summary><c>NotFound</c> for someone who isn't banned, as Discord's 404.</summary>
    public IO<Unit> Unban(GuildId guild, UserId user) =>
        Call(
            "Discord.Unban",
            () =>
                this
                    ._bans.Value.Find((guild, user))
                    .Map(_ =>
                    {
                        this._bans.Swap(bans => bans.Remove((guild, user)));
                        this._actions.Swap(actions =>
                            actions.Add(new FakeModerationAction("unban", guild, user, None))
                        );
                        return unit;
                    }),
            "That ban"
        );

    public IO<Unit> Kick(GuildId guild, UserId user, Option<string> reason) =>
        Call(
            "Discord.Kick",
            () =>
                this
                    ._members.Value.Find((guild, user))
                    .Map(_ =>
                    {
                        this._members.Swap(members => members.Remove((guild, user)));
                        this._actions.Swap(actions =>
                            actions.Add(new FakeModerationAction("kick", guild, user, reason))
                        );
                        return unit;
                    }),
            "That member"
        );

    /// <summary>Like Discord: <c>NotFound</c> for a member or role it doesn't hold; giving a held role is a no-op.</summary>
    public IO<Unit> GrantRole(GuildId guild, UserId user, RoleId role, Option<string> reason) =>
        Call(
            "Discord.GrantRole",
            () =>
                ChangeRole(guild, user, role, reason, "grant", roles =>
                    roles.Exists(held => held == role) ? roles : roles.Add(role)
                ),
            "That member or role"
        );

    public IO<Unit> RevokeRole(GuildId guild, UserId user, RoleId role, Option<string> reason) =>
        Call(
            "Discord.RevokeRole",
            () =>
                ChangeRole(guild, user, role, reason, "revoke", roles =>
                    roles.Filter(held => held != role)
                ),
            "That member or role"
        );

    /// <summary>What a test gave the member in the channel; <c>NotFound</c> for a channel or member it doesn't hold.</summary>
    public IO<DiscordPermissions> PermissionsIn(GuildId guild, ChannelId channel, UserId user) =>
        Call(
            "Discord.PermissionsIn",
            () =>
                this
                    ._channels.Value.Find(channel)
                    .Bind(_ => this._members.Value.Find((guild, user)))
                    .Map(member =>
                        this._permissions.Value.Find((channel, user)).IfNone(member.Permissions)
                    ),
            "That channel or member"
        );

    public IO<Seq<OverwriteSnapshot>> GetOverwrites(ChannelId channel) =>
        Call(
            "Discord.GetOverwrites",
            () => this._channels.Value.Find(channel).Map(_ => OverwritesOf(channel)),
            "That channel"
        );

    /// <summary>
    ///     Replaces the target's overwrite, as Discord's PUT does; <c>NotFound</c> for a channel it doesn't hold. A
    ///     channel told to fail (<see cref="FailsIn" />) fails with its error.
    /// </summary>
    public IO<Unit> SetOverwrite(
        GuildId guild,
        ChannelId channel,
        OverwriteTarget target,
        Overwrite overwrite,
        string reason
    ) =>
        Call(
            "Discord.SetOverwrite",
            () =>
                this
                    ._channels.Value.Find(channel)
                    .Map(_ =>
                    {
                        this._overwrites.Swap(all =>
                            all.AddOrUpdate(
                                channel,
                                OverwritesOf(channel)
                                    .Filter(entry => entry.Target != target)
                                    .Add(new OverwriteSnapshot(target, overwrite))
                            )
                        );
                        this._overwriteChanges.Swap(changes =>
                            changes.Add(new FakeOverwriteChange(channel, overwrite, reason, target))
                        );
                        return unit;
                    }),
            "That channel",
            this._channelFailures.Value.Find(channel)
        );

    /// <summary>A new role at position 1, with the next id; it's held, as Discord's answer would be.</summary>
    public IO<RoleSnapshot> CreateRole(
        GuildId guild,
        string name,
        DiscordPermissions permissions,
        string reason
    ) =>
        Call(
            "Discord.CreateRole",
            () =>
            {
                var role = new RoleSnapshot(
                    new RoleId(this._nextMessageId.Swap(id => id + 1)),
                    guild,
                    name,
                    1,
                    permissions,
                    false
                );
                this._createdRoles.Swap(created => created.Add((role, reason)));
                if (!HidesCreatedRoles)
                    Has(role);
                return Some(role);
            },
            "That server"
        );

    /// <summary>Records the reaction; reacting twice keeps one.</summary>
    public IO<Unit> AddReaction(ChannelId channel, MessageId message, string emoji) =>
        Call(
            "Discord.AddReaction",
            () =>
            {
                this._reactions.Swap(added =>
                    added.Exists(known => known == (channel, message, emoji))
                        ? added
                        : added.Add((channel, message, emoji))
                );
                return Some(unit);
            },
            "That message"
        );

    /// <summary>Like the live one: a reaction that's already gone counts as removed.</summary>
    public IO<Unit> DeleteReaction(
        ChannelId channel,
        MessageId message,
        ReactionEmoji emoji,
        UserId user,
        string reason
    ) =>
        Call(
            "Discord.DeleteReaction",
            () =>
            {
                this._reactionRemovals.Swap(removed =>
                    removed.Add(new FakeReactionRemoval(channel, message, emoji, user, reason))
                );
                return Some(unit);
            },
            "That reaction"
        );

    /// <summary>The guilds the bot is in. Every guild a test gave it a member, role or channel in, unless set.</summary>
    /// <summary>
    ///     The guild as the fake holds it: its roles by position, its channels by id with their overwrites, and the
    ///     member set by <see cref="HasBot" />. <c>NotFound</c> without one.
    /// </summary>
    public IO<GuildLayout> GetLayout(GuildId guild) =>
        Call(
            "Discord.GetLayout",
            () =>
                this
                    ._bots.Value.Find(guild)
                    .Bind(bot => this._members.Value.Find((guild, bot)))
                    .Map(bot => new GuildLayout(
                        guild,
                        toSeq(
                            this._roles.Value.Values.Where(role => role.Guild == guild)
                                .OrderBy(role => role.Position)
                                .ThenBy(role => role.Id.Value)
                        ),
                        toSeq(
                            this._channels.Value.Values.Where(channel =>
                                    channel.Guild == Some(guild)
                                )
                                .OrderBy(channel => channel.Id.Value)
                                .Select(channel => new ChannelLayout(
                                    channel,
                                    OverwritesOf(channel.Id)
                                ))
                        ),
                        bot
                    )),
            "That server"
        );

    public IO<Seq<GuildId>> JoinedGuilds =>
        IO.lift(() =>
            Guilds.IfNone(() =>
                toSeq(
                    this._members.Value.Keys.Select(key => key.Item1)
                        .Concat(this._roles.Value.Keys.Select(key => key.Item1))
                        .Distinct()
                )
            )
        );

    public IO<bool> GuildsDownloaded => IO.lift(() => Downloaded);

    /// <summary>
    ///     The answer set by <see cref="Answers" />; otherwise <c>Present</c> for a channel or role the fake holds (a
    ///     channel of another guild is <c>OtherGuild</c>) and <c>Deleted</c> for one it doesn't.
    /// </summary>
    public IO<TargetExistence> Existence(GuildId guild, SettingTarget target) =>
        Call(
            "Discord.Existence",
            () =>
                Some(
                    this._existence.Value.Find(target)
                        .IfNone(() =>
                            target switch
                            {
                                SettingTarget.Channel channel => this
                                    ._channels.Value.Find(channel.Id)
                                    .Match(
                                        TargetExistence (found) =>
                                            found.Guild == Some(guild)
                                                ? new TargetExistence.Present()
                                                : new TargetExistence.OtherGuild(),
                                        () => new TargetExistence.Deleted()
                                    ),
                                SettingTarget.Role role => this
                                    ._roles.Value.Find((guild, role.Id))
                                    .IsSome
                                    ? new TargetExistence.Present()
                                    : new TargetExistence.Deleted(),
                                _ => throw new UnreachableException(
                                    $"Unhandled setting target {target}."
                                ),
                            }
                        )
                ),
            "That channel or role"
        );

    /// <summary>True unless <see cref="NotJoined" /> named the guild.</summary>
    public IO<bool> ConfirmJoined(GuildId guild) =>
        Call(
            "Discord.ConfirmJoined",
            () => Some(!this._notJoined.Value.Contains(guild)),
            "That server"
        );

    public IO<BanSnapshot> GetBan(GuildId guild, UserId user) =>
        Call("Discord.GetBan", () => this._bans.Value.Find((guild, user)), "That ban");

    public IO<Option<AuditLogSnapshot>> FindAuditLogEntry(
        GuildId guild,
        AuditLogAction action,
        UserId target
    ) =>
        Call(
            "Discord.FindAuditLogEntry",
            () =>
                Some(
                    this._auditLog.Value.Find((guild, action))
                        .Filter(entry => entry.Target == target)
                ),
            "That entry"
        );

    public IO<Seq<DeleteAuditEntry>> RecentDeletes(GuildId guild, DeleteAuditKind kind) =>
        Call(
            "Discord.RecentDeletes",
            () => Some(this._deletes.Value.Find((guild, kind)).IfNone(Seq<DeleteAuditEntry>())),
            "That entry"
        );

    /// <summary>The listing set by <see cref="HasInvites" />; <c>NotFound</c> without one.</summary>
    public IO<InviteListing> GetInvites(GuildId guild) =>
        Call("Discord.GetInvites", () => this._invites.Value.Find(guild), "That server");

    public IO<Unit> ShowStatus(string watching) =>
        Call(
            "Discord.ShowStatus",
            () =>
            {
                this._statuses.Swap(statuses => statuses.Add(watching));
                return Some(unit);
            },
            "My status"
        );

    /// <summary>The guild's invites as <c>GetInvites</c> lists them, replacing any set before.</summary>
    public FakeDiscord HasInvites(GuildId guild, InviteListing listing)
    {
        this._invites.Swap(invites => invites.AddOrUpdate(guild, listing));
        return this;
    }

    /// <summary>Every overwrite write in the channel fails with <paramref name="error" />.</summary>
    public FakeDiscord FailsIn(ChannelId channel, Error error)
    {
        this._channelFailures.Swap(failures => failures.AddOrUpdate(channel, error));
        return this;
    }

    /// <summary>The channel's overwrites as a test set them, then as the code changed them.</summary>
    public Seq<OverwriteSnapshot> OverwritesOf(ChannelId channel) =>
        this._overwrites.Value.Find(channel).IfNone(Seq<OverwriteSnapshot>());

    /// <summary>@everyone's overwrite on the channel; None/None when it has none.</summary>
    public Overwrite EveryoneOverwrite(GuildId guild, ChannelId channel) =>
        OverwritesOf(channel)
            .Find(entry => entry.Target == new OverwriteTarget.Role(new RoleId(guild.Value)))
            .Map(entry => entry.Value)
            .IfNone(Overwrite.None);

    /// <summary>What <paramref name="user" /> may do in the channel. Without this, their member snapshot's permissions.</summary>
    public FakeDiscord HasPermissions(
        ChannelId channel,
        UserId user,
        DiscordPermissions permissions
    )
    {
        this._permissions.Swap(all => all.AddOrUpdate((channel, user), permissions));
        return this;
    }

    public FakeDiscord HasOverwrite(ChannelId channel, OverwriteSnapshot overwrite)
    {
        this._overwrites.Swap(all =>
            all.AddOrUpdate(
                channel,
                OverwritesOf(channel)
                    .Filter(entry => entry.Target != overwrite.Target)
                    .Add(overwrite)
            )
        );
        return this;
    }

    /// <summary>The bot in its guild, for <see cref="GetLayout" />; it is held as a member too.</summary>
    public FakeDiscord HasBot(MemberSnapshot bot)
    {
        Has(bot);
        this._bots.Swap(bots => bots.AddOrUpdate(bot.Guild, bot.User.Id));
        return this;
    }

    /// <summary>What <see cref="Existence" /> answers for the target.</summary>
    public FakeDiscord Answers(SettingTarget target, TargetExistence answer)
    {
        this._existence.Swap(answers => answers.AddOrUpdate(target, answer));
        return this;
    }

    /// <summary>Discord says the bot isn't in the guild, whatever the fake otherwise holds.</summary>
    public FakeDiscord NotJoined(GuildId guild)
    {
        this._notJoined.Swap(guilds => guilds.TryAdd(guild));
        return this;
    }

    private Option<Unit> ChangeRole(
        GuildId guild,
        UserId user,
        RoleId role,
        Option<string> reason,
        string kind,
        Func<Seq<RoleId>, Seq<RoleId>> change
    )
    {
        if (
            this._members.Value.Find((guild, user)).Case is not MemberSnapshot member
            || this._roles.Value.Find((guild, role)).IsNone
        )
            return None;

        var roles = change(member.Roles);
        this._members.Swap(members =>
            members.SetItem(
                (guild, user),
                member with
                {
                    Roles = roles,
                    RolePositions =
                        kind == "grant"
                            ? member.RolePositions.AddOrUpdate(
                                role,
                                this._roles.Value[(guild, role)].Position
                            )
                            : member.RolePositions.Remove(role),
                }
            )
        );
        this._roleChanges.Swap(changes =>
            changes.Add(new FakeRoleChange(kind, guild, user, role, reason))
        );
        return Some(unit);
    }

    /// <summary>Adds a delete entry to the guild's audit log, newest first.</summary>
    public FakeDiscord HasDeleteEntry(GuildId guild, DeleteAuditEntry entry)
    {
        this._deletes.Swap(log =>
            log.AddOrUpdate(
                (guild, entry.Kind),
                toSeq(
                    log.Find((guild, entry.Kind))
                        .IfNone(Seq<DeleteAuditEntry>())
                        .Add(entry)
                        .OrderByDescending(found => found.At)
                )
            )
        );
        return this;
    }

    public FakeDiscord Has(BanSnapshot ban, GuildId guild)
    {
        this._bans.Swap(bans => bans.AddOrUpdate((guild, ban.User), ban));
        return this;
    }

    /// <summary>The newest audit log entry of <paramref name="action" /> in the guild.</summary>
    public FakeDiscord HasAuditLog(GuildId guild, AuditLogAction action, AuditLogSnapshot entry)
    {
        this._auditLog.Swap(log => log.AddOrUpdate((guild, action), entry));
        return this;
    }

    public FakeDiscord Has(GuildSnapshot guild)
    {
        this._guilds.Swap(guilds => guilds.AddOrUpdate(guild.Id, guild));
        return this;
    }

    public FakeDiscord Has(ChannelSnapshot channel)
    {
        this._channels.Swap(channels => channels.AddOrUpdate(channel.Id, channel));
        return this;
    }

    public FakeDiscord Has(UserSnapshot user)
    {
        this._users.Swap(users => users.AddOrUpdate(user.Id, user));
        return this;
    }

    public FakeDiscord Has(MemberSnapshot member)
    {
        this._members.Swap(members => members.AddOrUpdate((member.Guild, member.User.Id), member));
        return Has(member.User);
    }

    public FakeDiscord Has(RoleSnapshot role)
    {
        this._roles.Swap(roles => roles.AddOrUpdate((role.Guild, role.Id), role));
        return this;
    }

    public FakeDiscord Has(MessageSnapshot message)
    {
        this._messages.Swap(messages =>
            messages.AddOrUpdate((message.Channel, message.Id), message)
        );
        return this;
    }

    /// <summary>The next <paramref name="times" /> calls of the operation fail with <paramref name="error" />.</summary>
    public FakeDiscord Fails(string operation, Error error, int times = int.MaxValue)
    {
        this._failures.Swap(failures => failures.AddOrUpdate(operation, (error, times)));
        return this;
    }

    /// <summary>The operation succeeds <paramref name="successes" /> times, then fails with <paramref name="error" />.</summary>
    public FakeDiscord FailsAfter(string operation, int successes, Error error)
    {
        this._failuresAfter.Swap(failures => failures.AddOrUpdate(operation, (error, successes)));
        return this;
    }

    /// <summary>A 5xx or a timeout, as the live edge reports it: transient, so a read is retried.</summary>
    public static Unavailable Outage(string operation = "Discord.Fake") =>
        Unavailable.From(
            "Discord could not be reached.",
            new DiscordCallException(
                $"Discord call {operation} failed: 503",
                true,
                new HttpRequestException("503 Service Unavailable")
            )
        );

    /// <summary>A 403 with code 50013, as the live edge reports it, with its refusal.</summary>
    public static Forbidden MissingPermission(
        GuildId guild,
        string permission,
        Option<ChannelId> channel = default,
        string action = "do that"
    ) =>
        new(
            $"I don't have permission to {action}. I need **{permission}**.",
            new BotRefusal(guild, channel, permission, action)
        );

    private IO<A> Call<A>(
        string operation,
        Func<Option<A>> answer,
        string target,
        Option<Error> failure = default
    ) =>
        IO.lift<Fin<A>>(() =>
            {
                journal.Add($"discord {operation}");
                if (TakeFailure(operation).Case is Error error)
                    return Fin.Fail<A>(error);
                if (failure.Case is Error inTarget)
                    return Fin.Fail<A>(inTarget);

                return answer()
                    .Match(Fin.Succ, () =>
                        Fin.Fail<A>(new NotFound($"{target} no longer exists."))
                    );
            })
            .Bind(result => result.Match(IO.pure, IO.fail<A>));

    private Option<Error> TakeFailure(string operation)
    {
        if (this._failuresAfter.Value.Find(operation).Case is (Error later, int successes))
        {
            if (successes == 0)
                return later;
            this._failuresAfter.Swap(failures =>
                failures.SetItem(operation, (later, successes - 1))
            );
        }

        if (this._failures.Value.Find(operation).Case is not (Error error, int remaining and > 0))
            return None;

        this._failures.Swap(failures => failures.SetItem(operation, (error, remaining - 1)));
        return error;
    }
}

/// <summary>A bulk delete the fake was asked for.</summary>
public sealed record FakeBulkDelete(ChannelId Channel, Seq<MessageId> Messages, string Reason);

/// <summary>A ban, unban or kick the fake was asked for.</summary>
public sealed record FakeModerationAction(
    string Kind,
    GuildId Guild,
    UserId User,
    Option<string> Reason
);

/// <summary>A role grant or revoke the fake was asked for.</summary>
public sealed record FakeRoleChange(
    string Kind,
    GuildId Guild,
    UserId User,
    RoleId Role,
    Option<string> Reason
);

/// <summary>An overwrite the fake was asked to set.</summary>
public sealed record FakeOverwriteChange(
    ChannelId Channel,
    Overwrite Overwrite,
    string Reason,
    OverwriteTarget Target
);

/// <summary>A reaction the fake was asked to remove.</summary>
public sealed record FakeReactionRemoval(
    ChannelId Channel,
    MessageId Message,
    ReactionEmoji Emoji,
    UserId User,
    string Reason
);
