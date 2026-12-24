// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Clients;
using DSharpPlus.Entities.AuditLogs;
using DSharpPlus.Net;
using Grimoire.Functional.Capabilities;
using LanguageExt;
using Microsoft.Extensions.DependencyInjection;
using Unit = LanguageExt.Unit;

namespace Grimoire.Functional.Discord;

/// <summary>
///     The live Discord capability. It resolves ids with DSharpPlus's own lookups, which return the cached
///     entity when DSharpPlus has one and ask REST when it doesn't; Grimoire keeps no cache of its own. Every call runs
///     through <see cref="Attempt{A}" />, the one place its exceptions become values (<see cref="DiscordErrors" />).
/// </summary>
/// <remarks>
///     <c>DiscordClient</c> is resolved on first use, not at construction.
/// </remarks>
internal sealed class LiveDiscordIO(IServiceProvider services) : IDiscordIO
{
    public Schedule ReadRetry => DiscordRetry.Reads;

    public IO<GuildSnapshot> GetGuild(GuildId guild) => this.Guild(guild).Map(GuildSnapshot.From);

    /// <summary>
    ///     The guild, cache first. One DSharpPlus holds as unavailable (an outage, or the moment after a new session)
    ///     has no channels or roles, so it fails as an outage instead of passing for an empty server.
    /// </summary>
    private IO<DiscordGuild> Guild(GuildId guild) =>
        Call(
                new DiscordOperation(
                    "Discord.GetGuild",
                    "reach that server",
                    "that server",
                    guild,
                    IsGuildLookup: true
                ),
                _ => this.Client.GetGuildAsync(guild.Value)
            )
            .Bind(found =>
                found.IsUnavailable
                    ? IO.fail<DiscordGuild>(DiscordErrors.GuildUnavailable(guild))
                    : IO.pure(found)
            );

    private static IO<A> Call<A>(
        DiscordOperation operation,
        Func<CancellationToken, Task<A>> call
    ) => Attempt(operation, call).Bind(result => result.Match(IO.pure, IO.fail<A>));

    /// <summary>Runs the call and turns any exception into a value, through <see cref="DiscordErrors" />.</summary>
    internal static IO<Fin<A>> Attempt<A>(
        DiscordOperation operation,
        Func<CancellationToken, Task<A>> call
    ) =>
        IO.liftAsync(async env =>
        {
            try
            {
                return Fin.Succ(await call(env.Token));
            }
            catch (Exception exception)
            {
                return Fin.Fail<A>(DiscordErrors.Classify(exception, operation, env.Token));
            }
        });

    private DiscordClient Client => services.GetRequiredService<DiscordClient>();

    /// <summary>The bot's own REST client, the one <c>DiscordClient</c> uses, for calls by id.</summary>
    private DiscordRestApiClient Rest =>
        services.GetRequiredService<DiscordRestApiClientFactory>().GetCurrentApplicationClient();

    public IO<ChannelSnapshot> GetChannel(ChannelId channel) =>
        this.Channel(channel).Map(ChannelSnapshot.From);

    private IO<DiscordChannel> Channel(ChannelId channel) =>
        Call(ChannelOperation(channel), _ => this.Client.GetChannelAsync(channel.Value));

    private static DiscordOperation ChannelOperation(ChannelId channel) =>
        new("Discord.GetChannel", $"see <#{channel.Value}>", "that channel", Channel: channel);

    public IO<UserSnapshot> GetUser(UserId user) =>
        Call(new DiscordOperation("Discord.GetUser", "look up that user", "that user"), _ =>
                this.Client.GetUserAsync(user.Value)
            )
            .Map(UserSnapshot.From);

    public IO<MemberSnapshot> GetMember(GuildId guild, UserId user) =>
        from found in this.Guild(guild)
        from member in Call(
            new DiscordOperation("Discord.GetMember", "look up that member", "that member", guild),
            _ => found.GetMemberAsync(user.Value)
        )
        select MemberSnapshot.From(member);

    public IO<MemberSnapshot> GetBotMember(GuildId guild) =>
        from found in this.Guild(guild)
        from bot in this.BotMember(
            found,
            new DiscordOperation(
                "Discord.GetBotMember",
                "look up my own member",
                "my own member",
                guild
            )
        )
        select MemberSnapshot.From(bot);

    /// <summary>The bot in a guild already found, through <c>GetMemberAsync</c>: cache first.</summary>
    private IO<DiscordMember> BotMember(DiscordGuild guild, DiscordOperation operation) =>
        Call(operation, async _ => await guild.GetMemberAsync(this.Client.CurrentUser.Id));

    public IO<RoleSnapshot> GetRole(GuildId guild, RoleId role) =>
        from found in this.Guild(guild)
        from value in Call(
            new DiscordOperation("Discord.GetRole", "look up that role", "that role", guild),
            _ => found.GetRoleAsync(role.Value)
        )
        select RoleSnapshot.From(guild, value);

    public IO<MessageSnapshot> GetMessage(ChannelId channel, MessageId message) =>
        from found in this.Channel(channel)
        from value in Call(
            Operation(
                found,
                "Discord.GetMessage",
                "look up that message",
                "that message",
                "Read Message History"
            ),
            _ => found.GetMessageAsync(message.Value)
        )
        select MessageSnapshot.From(value);

    /// <summary>An operation on a channel already found, so its guild is known for the refusal.</summary>
    private static DiscordOperation Operation(
        DiscordChannel channel,
        string name,
        string action,
        string target,
        string permission
    ) =>
        new(
            name,
            action,
            target,
            Optional(channel.GuildId).Map(id => new GuildId(id)),
            channel.GetChannelId(),
            permission
        );

    /// <summary>Not retried. Upload streams are read once; nothing rewinds them.</summary>
    public IO<MessageId> SendMessage(ChannelId channel, DiscordMessageBuilder message) =>
        from found in this.Channel(channel)
        from sent in Call(
            Operation(
                found,
                "Discord.SendMessage",
                $"send a message in <#{channel.Value}>",
                $"<#{channel.Value}>",
                "Send Messages"
            ),
            _ => found.SendMessageAsync(message)
        )
        select new MessageId(sent.Id);

    public IO<Unit> EditMessage(
        ChannelId channel,
        MessageId message,
        DiscordMessageBuilder content
    ) =>
        from found in this.Channel(channel)
        from _ in Call(
            Operation(
                found,
                "Discord.EditMessage",
                "edit that message",
                "that message",
                "Send Messages"
            ),
            async _ =>
            {
                var target = await found.GetMessageAsync(message.Value);
                await target.ModifyAsync(content);
                return unit;
            }
        )
        select unit;

    public IO<Unit> SendDirectMessage(UserId user, DiscordMessageBuilder message) =>
        from found in Call(
            new DiscordOperation("Discord.GetUser", "look up that user", "that user"),
            _ => this.Client.GetUserAsync(user.Value)
        )
        from _ in Call(
            new DiscordOperation(
                "Discord.SendDirectMessage",
                "send them a direct message",
                "that user"
            ),
            async _ => await found.SendMessageAsync(message)
        )
        select unit;

    /// <summary>A message, or its channel, that's already gone counts as deleted.</summary>
    public IO<Unit> DeleteMessage(ChannelId channel, MessageId message, string reason) =>
        Attempt(ChannelOperation(channel), _ => this.Client.GetChannelAsync(channel.Value))
            .Bind(found =>
                found.Match(Fail: AlreadyGoneIsDone, Succ: value =>
                    Attempt(
                            Operation(
                                value,
                                "Discord.DeleteMessage",
                                "delete that message",
                                "that message",
                                "Manage Messages"
                            ),
                            async _ =>
                            {
                                await this.Rest.DeleteMessageAsync(
                                    channel.Value,
                                    message.Value,
                                    AuditLogReason.Fit(reason)
                                );
                                return unit;
                            }
                        )
                        .Bind(deleted => deleted.Match(IO.pure, AlreadyGoneIsDone))
                )
            );

    private static IO<Unit> AlreadyGoneIsDone(Error error) =>
        error is NotFound ? IO.pure(unit) : IO.fail<Unit>(error);

    public IO<Seq<MessageSnapshot>> GetMessages(
        ChannelId channel,
        Option<MessageId> before,
        int limit
    ) =>
        from found in this.Channel(channel)
        from page in Call(
            Operation(
                found,
                "Discord.GetMessages",
                $"read the messages in <#{channel.Value}>",
                $"<#{channel.Value}>",
                "Read Message History"
            ),
            async token =>
                await before
                    .Match(
                        message => found.GetMessagesBeforeAsync(message.Value, limit, token),
                        () => found.GetMessagesAsync(limit, token)
                    )
                    .ToArrayAsync(token)
        )
        select toSeq(page.Select(MessageSnapshot.From));

    /// <summary>By ids, through the bot's own REST client, the one <c>DiscordClient</c> uses.</summary>
    public IO<Unit> BulkDelete(ChannelId channel, Seq<MessageId> messages, string reason) =>
        from found in this.Channel(channel)
        from _ in Call(
            Operation(
                found,
                "Discord.BulkDelete",
                $"delete messages in <#{channel.Value}>",
                $"<#{channel.Value}>",
                "Manage Messages"
            ),
            async _ =>
            {
                await this.Rest.DeleteMessagesAsync(
                    channel.Value,
                    messages.Map(message => message.Value),
                    AuditLogReason.Fit(reason)
                );
                return unit;
            }
        )
        select unit;

    public IO<Unit> Unban(GuildId guild, UserId user) =>
        from found in this.Guild(guild)
        from _ in Call(
            new DiscordOperation(
                "Discord.Unban",
                "unban that user",
                "that ban",
                guild,
                BotPermission: "Ban Members"
            ),
            async _ =>
            {
                await found.UnbanMemberAsync(user.Value);
                return unit;
            }
        )
        select unit;

    public IO<Unit> Ban(GuildId guild, UserId user, Option<string> reason) =>
        from found in this.Guild(guild)
        from _ in Call(
            new DiscordOperation(
                "Discord.Ban",
                "ban that user",
                "that user",
                guild,
                BotPermission: "Ban Members",
                AboutRoleOrder: true
            ),
            async _ =>
            {
                await found.BanMemberAsync(user.Value, TimeSpan.Zero, Reason(reason));
                return unit;
            }
        )
        select unit;

    /// <summary>The reason as DSharpPlus takes it: null for None, which sends no audit-log reason header.</summary>
    private static string Reason(Option<string> reason) =>
        reason.Map(AuditLogReason.Fit).Match(text => text, () => null!);

    public IO<Unit> Kick(GuildId guild, UserId user, Option<string> reason) =>
        from found in this.Guild(guild)
        from _ in Call(
            new DiscordOperation(
                "Discord.Kick",
                "kick that member",
                "that member",
                guild,
                BotPermission: "Kick Members",
                AboutRoleOrder: true
            ),
            async _ =>
            {
                await found.RemoveMemberAsync(user.Value, Reason(reason));
                return unit;
            }
        )
        select unit;

    public IO<Unit> GrantRole(GuildId guild, UserId user, RoleId role, Option<string> reason) =>
        this.ChangeRole(
            new DiscordOperation(
                "Discord.GrantRole",
                "give that member the role",
                "that member",
                guild,
                BotPermission: "Manage Roles",
                AboutRoleOrder: true
            ),
            guild,
            user,
            role,
            (member, found) => member.GrantRoleAsync(found, Reason(reason))
        );

    /// <summary>The member and the role from DSharpPlus's cache when it has them, else REST; then the change.</summary>
    private IO<Unit> ChangeRole(
        DiscordOperation operation,
        GuildId guild,
        UserId user,
        RoleId role,
        Func<DiscordMember, DiscordRole, Task> change
    ) => from found in this.Guild(guild) from _ in Call(operation, async _ =>
        {
            var member = await found.GetMemberAsync(user.Value);
            var target = await found.GetRoleAsync(role.Value);
            await change(member, target);
            return unit;
        }) select unit;

    /// <summary>
    ///     A channel through <c>GetChannelAsync</c>, a role through its guild's <c>GetRoleAsync</c>: each answers from
    ///     DSharpPlus's cache when it holds the target, and asks Discord when it doesn't.
    /// </summary>
    public IO<TargetExistence> Existence(GuildId guild, SettingTarget target)
    {
        var operation = new DiscordOperation(
            "Discord.Existence",
            "look up a channel or role my settings name",
            "that channel or role",
            guild
        );
        return IO.liftAsync(async env =>
            {
                try
                {
                    return target switch
                    {
                        SettingTarget.Channel channel => Fin.Succ(
                            InGuild(await this.Client.GetChannelAsync(channel.Id.Value), guild)
                        ),
                        SettingTarget.Role role => await this.RoleExistence(guild, role.Id),
                    };
                }
                catch (Exception exception) when (exception is not UnreachableException)
                {
                    var failure = DiscordFailure.Read(exception);
                    return DiscordErrors
                        .ExistenceOf(failure)
                        .Match(Fin.Succ, () =>
                            Fin.Fail<TargetExistence>(
                                DiscordErrors.Classify(exception, operation, env.Token)
                            )
                        );
                }
            })
            .Bind(result => result.Match(IO.pure, IO.fail<TargetExistence>));
    }

    /// <summary>
    ///     <c>GetGuildAsync</c> with counts, which DSharpPlus never answers from its cache: the cache can still hold a
    ///     server the bot was removed from.
    /// </summary>
    public IO<bool> ConfirmJoined(GuildId guild)
    {
        var operation = new DiscordOperation(
            "Discord.ConfirmJoined",
            "reach that server",
            "that server",
            guild,
            IsGuildLookup: true
        );
        return IO.liftAsync(async env =>
            {
                try
                {
                    await this.Client.GetGuildAsync(guild.Value, true);
                    return Fin.Succ(true);
                }
                catch (Exception exception)
                {
                    return DiscordErrors
                        .JoinedOf(DiscordFailure.Read(exception))
                        .Match(Fin.Succ, () =>
                            Fin.Fail<bool>(DiscordErrors.Classify(exception, operation, env.Token))
                        );
                }
            })
            .Bind(result => result.Match(IO.pure, IO.fail<bool>));
    }

    public IO<Unit> RevokeRole(GuildId guild, UserId user, RoleId role, Option<string> reason) =>
        this.ChangeRole(
            new DiscordOperation(
                "Discord.RevokeRole",
                "take the role off that member",
                "that member",
                guild,
                BotPermission: "Manage Roles",
                AboutRoleOrder: true
            ),
            guild,
            user,
            role,
            (member, found) => member.RevokeRoleAsync(found, Reason(reason))
        );

    /// <summary>
    ///     From DSharpPlus's cached channel and member (REST when it has neither), calculated from its cache through
    ///     <c>GetPermissionsForMemberAsync</c>.
    /// </summary>
    public IO<DiscordPermissions> PermissionsIn(GuildId guild, ChannelId channel, UserId user) =>
        from found in this.Guild(guild)
        from target in this.Channel(channel)
        from permissions in Call(
            new DiscordOperation(
                "Discord.PermissionsIn",
                "look up that member",
                "that member",
                guild,
                channel
            ),
            async _ =>
                await target.GetPermissionsForMemberAsync(await found.GetMemberAsync(user.Value))
        )
        select permissions;

    public IO<Seq<OverwriteSnapshot>> GetOverwrites(ChannelId channel) =>
        this.Channel(channel)
            .Map(found =>
                toSeq(found.PermissionOverwrites.Select(OverwriteSnapshot.From).ToArray())
            );

    /// <summary>
    ///     The channel, then the target through the guild's lookups, then the overwrite. The cache sees the change only when
    ///     Discord's channel update arrives.
    /// </summary>
    public IO<Unit> SetOverwrite(
        GuildId guild,
        ChannelId channel,
        OverwriteTarget target,
        Overwrite overwrite,
        string reason
    ) =>
        from found in this.Guild(guild)
        from place in this.Channel(channel)
        from _ in Call(
            Operation(
                place,
                "Discord.SetOverwrite",
                $"change the permissions of <#{channel.Value}>",
                $"<#{channel.Value}>",
                "Manage Roles"
            ),
            async _ =>
            {
                await (
                    target switch
                    {
                        OverwriteTarget.Role(var role) => place.AddOverwriteAsync(
                            await found.GetRoleAsync(role.Value),
                            overwrite.Allowed,
                            overwrite.Denied,
                            AuditLogReason.Fit(reason)
                        ),
                        OverwriteTarget.Member(var member) => place.AddOverwriteAsync(
                            await found.GetMemberAsync(member.Value),
                            overwrite.Allowed,
                            overwrite.Denied,
                            AuditLogReason.Fit(reason)
                        ),
                    }
                );
                return unit;
            }
        )
        select unit;

    /// <summary>
    ///     The guild and the bot cache first, then the invites when the bot's server permissions include Manage Server;
    ///     without it, <c>Forbidden</c> before any invite request.
    /// </summary>
    public IO<InviteListing> GetInvites(GuildId guild)
    {
        var operation = new DiscordOperation(
            "Discord.GetInvites",
            "list this server's invites",
            "that server",
            guild,
            BotPermission: "Manage Server"
        );
        return from found in this.Guild(guild)
            from bot in this.BotMember(found, operation)
            from _ in ManagesServer(guild, bot)
            from invites in Call(operation, _ => found.GetInvitesAsync())
            select new InviteListing(
                toSeq(invites.Select(InviteSnapshot.From).ToArray()),
                !string.IsNullOrWhiteSpace(found.VanityUrlCode)
            );
    }

    /// <summary>The role as Discord answered the create; the cache sees it only when the gateway event arrives.</summary>
    public IO<RoleSnapshot> CreateRole(
        GuildId guild,
        string name,
        DiscordPermissions permissions,
        string reason
    ) =>
        from found in this.Guild(guild)
        from role in Call(
            new DiscordOperation(
                "Discord.CreateRole",
                "create a role",
                "that server",
                guild,
                BotPermission: "Manage Roles"
            ),
            _ => found.CreateRoleAsync(name, permissions, reason: AuditLogReason.Fit(reason))
        )
        select RoleSnapshot.From(guild, role);

    public IO<Unit> AddReaction(ChannelId channel, MessageId message, string emoji) =>
        from found in this.Channel(channel)
        from _ in Call(
            Operation(
                found,
                "Discord.AddReaction",
                "react to that message",
                "that message",
                "Add Reactions"
            ),
            async _ =>
            {
                await this.Rest.CreateReactionAsync(channel.Value, message.Value, emoji);
                return unit;
            }
        )
        select unit;

    /// <summary>A reaction, message or channel that's already gone counts as removed.</summary>
    public IO<Unit> DeleteReaction(
        ChannelId channel,
        MessageId message,
        ReactionEmoji emoji,
        UserId user,
        string reason
    ) =>
        Attempt(ChannelOperation(channel), _ => this.Client.GetChannelAsync(channel.Value))
            .Bind(found =>
                found.Match(Fail: AlreadyGoneIsDone, Succ: value =>
                    Attempt(
                            Operation(
                                value,
                                "Discord.DeleteReaction",
                                "remove that reaction",
                                "that reaction",
                                "Manage Messages"
                            ),
                            async _ =>
                            {
                                await this.Rest.DeleteUserReactionAsync(
                                    channel.Value,
                                    message.Value,
                                    user.Value,
                                    ReactionText(emoji),
                                    AuditLogReason.Fit(reason)
                                );
                                return unit;
                            }
                        )
                        .Bind(deleted => deleted.Match(IO.pure, AlreadyGoneIsDone))
                )
            );

    /// <summary>The reaction as Discord's routes name it: a custom emoji by its id, a standard one by its text.</summary>
    private static string ReactionText(ReactionEmoji emoji) =>
        emoji switch
        {
            ReactionEmoji.Custom custom => $"_:{custom.Id.Value}",
            ReactionEmoji.Standard standard => standard.Value,
        };

    private async Task<Fin<TargetExistence>> RoleExistence(GuildId guild, RoleId role)
    {
        var found = await this.Client.GetGuildAsync(guild.Value);
        if (found.IsUnavailable)
            return Fin.Fail<TargetExistence>(DiscordErrors.GuildUnavailable(guild));
        await found.GetRoleAsync(role.Value);
        return Fin.Succ(new TargetExistence.Present().As());
    }

    /// <summary>
    ///     The guild through DSharpPlus, which answers from its cache and asks Discord for a guild it doesn't hold
    ///     (with its roles and its channels' overwrites), then the bot as a member the same way.
    /// </summary>
    public IO<GuildLayout> GetLayout(GuildId guild) =>
        from found in this.Guild(guild)
        from bot in this.BotMember(
            found,
            new DiscordOperation(
                "Discord.GetLayout",
                "read that server's channels and roles",
                "that server",
                guild
            )
        )
        select GuildLayout.From(found, bot);

    public IO<Seq<GuildId>> JoinedGuilds =>
        IO.lift(() => toSeq(this.Client.Guilds.Keys.Select(id => new GuildId(id)).ToArray()));

    public IO<bool> GuildsDownloaded =>
        IO.lift(() => services.GetRequiredService<GuildDownload>().Completed);

    public IO<BanSnapshot> GetBan(GuildId guild, UserId user) =>
        from found in this.Guild(guild)
        from ban in Call(
            new DiscordOperation(
                "Discord.GetBan",
                "look up that ban",
                "that ban",
                guild,
                BotPermission: "Ban Members"
            ),
            _ => found.GetBanAsync(user.Value)
        )
        select new BanSnapshot(user, Optional(ban.Reason).Filter(text => text.Length > 0));

    public IO<Option<AuditLogSnapshot>> FindAuditLogEntry(
        GuildId guild,
        AuditLogAction action,
        UserId target
    ) =>
        from found in this.Guild(guild)
        from entry in Call(
            new DiscordOperation(
                "Discord.FindAuditLogEntry",
                "read the audit log",
                "that entry",
                guild,
                BotPermission: "View Audit Log"
            ),
            async _ =>
                await RecentAuditLog<DiscordAuditLogBanEntry>(
                    found,
                    action switch
                    {
                        AuditLogAction.Ban => DiscordAuditLogActionType.Ban,
                        _ => DiscordAuditLogActionType.Unban,
                    },
                    1500
                )
        )
        select Optional(entry)
            .Filter(value => value.Target.Id == target.Value)
            .Map(value => new AuditLogSnapshot(
                target,
                Optional(value.UserResponsible).Map(user => new UserId(user.Id)),
                Optional(value.Reason).Filter(text => text.Length > 0)
            ));

    /// <summary>The newest audit log entry of the type, if it was made within <paramref name="window" /> ms.</summary>
    private static ValueTask<T?> RecentAuditLog<T>(
        DiscordGuild guild,
        DiscordAuditLogActionType actionType,
        int window
    )
        where T : DiscordAuditLogEntry =>
        guild
            .GetAuditLogsAsync(1, actionType: actionType)
            .OfType<T>()
            .FirstOrDefaultAsync(entry =>
                entry.CreationTimestamp + TimeSpan.FromMilliseconds(window) > DateTime.UtcNow
            );

    public IO<Seq<DeleteAuditEntry>> RecentDeletes(GuildId guild, DeleteAuditKind kind) =>
        from found in this.Guild(guild)
        from entries in Call(
            new DiscordOperation(
                "Discord.RecentDeletes",
                "read the audit log",
                "that entry",
                guild,
                BotPermission: "View Audit Log"
            ),
            async token =>
                await found
                    .GetAuditLogsAsync(
                        10,
                        actionType: kind switch
                        {
                            DeleteAuditKind.Bulk => DiscordAuditLogActionType.MessageBulkDelete,
                            _ => DiscordAuditLogActionType.MessageDelete,
                        }
                    )
                    .OfType<DiscordAuditLogMessageEntry>()
                    .ToListAsync(token)
        )
        select toSeq(entries.DistinctBy(entry => entry.Id)).Map(entry => DeleteEntry(entry, kind));

    /// <summary>A bulk entry's target is its channel, which DSharpPlus reads as a user with the channel's id.</summary>
    private static DeleteAuditEntry DeleteEntry(
        DiscordAuditLogMessageEntry entry,
        DeleteAuditKind kind
    ) =>
        new(
            new AuditEntryId(entry.Id),
            kind,
            kind is DeleteAuditKind.Bulk
                ? new ChannelId(entry.Target.Id)
                : new ChannelId(entry.Channel.Id),
            kind is DeleteAuditKind.Bulk ? None : Some(new UserId(entry.Target.Id)),
            Optional(entry.UserResponsible).Map(user => new UserId(user.Id)),
            entry.MessageCount ?? 1,
            entry.CreationTimestamp,
            Optional(entry.Reason).Filter(text => text.Length > 0)
        );

    public IO<Unit> ShowStatus(string watching) =>
        Call(new DiscordOperation("Discord.ShowStatus", "set my status", "my status"), async _ =>
        {
            await this.Client.UpdateStatusAsync(
                new DiscordActivity(watching, DiscordActivityType.Watching)
            );
            return unit;
        });

    /// <summary>Fails <c>Forbidden</c> unless the bot's server permissions include Manage Server.</summary>
    private static IO<Unit> ManagesServer(GuildId guild, DiscordMember bot) =>
        bot.Permissions.HasPermission(DiscordPermission.ManageGuild)
            ? IO.pure(unit)
            : IO.fail<Unit>(
                new Forbidden(
                    "I need **Manage Server** to see this server's invites.",
                    new BotRefusal(guild, None, "Manage Server", "list this server's invites")
                )
            );

    private static TargetExistence InGuild(DiscordChannel channel, GuildId guild) =>
        channel.GuildId == guild.Value
            ? new TargetExistence.Present()
            : new TargetExistence.OtherGuild();
}
