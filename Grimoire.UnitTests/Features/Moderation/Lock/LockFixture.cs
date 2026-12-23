// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Extensions;
using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Shared.ChannelLocks;
using Grimoire.Features.Shared.Messages;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Lock;

/// <summary>
///     The lock tests' guild: ModerationFixture's, with a text channel in a category, a voice channel, a thread and
///     an announcement channel, an administrator bot, and a moderator with Manage Messages everywhere.
/// </summary>
internal static class LockFixture
{
    public const string PermissionsIn = "discord Discord.PermissionsIn";
    public const string GetOverwrites = "discord Discord.GetOverwrites";
    public const string SetOverwrite = "discord Discord.SetOverwrite";
    public const string GetChannel = "discord Discord.GetChannel";

    public static readonly ChannelId CategoryId = new(500);
    public static readonly ChannelId TextId = new(501);
    public static readonly ChannelId VoiceId = new(502);
    public static readonly ChannelId ThreadId = new(503);
    public static readonly ChannelId NewsId = new(504);

    public static readonly ChannelSnapshot Category = new(
        CategoryId,
        Some(Guild),
        "category",
        DiscordChannelType.Category,
        None
    );

    public static readonly ChannelSnapshot Text = new(
        TextId,
        Some(Guild),
        "general",
        DiscordChannelType.Text,
        Some(CategoryId)
    );

    public static readonly ChannelSnapshot Voice = new(
        VoiceId,
        Some(Guild),
        "voice",
        DiscordChannelType.Voice,
        None
    );

    public static readonly ChannelSnapshot ThreadChannel = new(
        ThreadId,
        Some(Guild),
        "thread",
        DiscordChannelType.PublicThread,
        Some(TextId)
    );

    public static readonly ChannelSnapshot News = new(
        NewsId,
        Some(Guild),
        "news",
        DiscordChannelType.News,
        None
    );

    public static readonly DiscordPermissions TextSet = LockPermissions.TextSet;
    public static readonly DiscordPermissions VoiceSet = LockPermissions.VoiceSet;

    public static readonly ModerationDuration TwoHours = ModerationDuration
        .From(DurationType.Hours, 2)
        .ShouldSucceed();

    /// <summary>The bot as an administrator: every check passes unless a test narrows it.</summary>
    public static MemberSnapshot AdminBot =>
        TheBot with
        {
            Permissions = new DiscordPermissions(DiscordPermission.Administrator),
        };

    /// <summary>A member's post: <paramref name="user" />'s, ranked 5, a bot's if <paramref name="bot" />.</summary>
    public static Poster.Member PosterOf(UserId user, bool bot = false) =>
        new(Member(user, 5, bot), false);

    public static ActingMembers ActingWith(MemberSnapshot bot) => new(TheModerator, bot, Owner);

    public static ModeratorCallInput CallWith(MemberSnapshot bot) =>
        new(ActingWith(bot), GuildName);

    /// <summary>A test env with the channels, the members, Moderation on, and every lock statement answered.</summary>
    public static TestEnv Env()
    {
        var env = new TestEnv();
        env.Settings.Has(Guild, new ModuleStates { Moderation = true });
        env.Discord.Has(new GuildSnapshot(Guild, GuildName, Owner));
        foreach (var channel in new[] { Category, Text, Voice, ThreadChannel, News })
            env.Discord.Has(channel);
        env.Discord.Has(TheModerator).Has(AdminBot);
        foreach (var channel in new[] { CategoryId, TextId, VoiceId, ThreadId, NewsId })
            env.Discord.HasPermissions(
                channel,
                Moderator,
                new DiscordPermissions(DiscordPermission.ManageMessages)
            );
        env.Database.Returns<LockSql.CapturedRecord>(LockSql.ChannelReplaceName)
            .Affects(LockSql.ChannelInsertName, 1)
            .Affects(LockSql.ThreadReplaceName, 0)
            .Affects(LockSql.ThreadInsertName, 1)
            .Affects(LockSql.ChannelActivateName, 1)
            .Affects(LockSql.ChannelExpireName, 1)
            .Affects(LockSql.ThreadExpireName, 1)
            .Affects(LockSql.ChannelRemoveName, 1)
            .Affects(LockSql.ThreadRemoveName, 1)
            .Affects(LockSql.ChannelFailedName, 1)
            .Returns<LockSql.ChannelLockRecord>(LockSql.ChannelInForceName)
            .Returns<LockSql.ChannelLockRecord>(LockSql.ChannelLatestName)
            .Returns<LockSql.ThreadLockRecord>(LockSql.ThreadInForceName)
            .Returns<LockSql.LockedThreadRecord>(LockSql.ThreadsInForceName);
        return env;
    }

    public static OverwriteSnapshot Everyone(
        DiscordPermissions allowed,
        DiscordPermissions denied
    ) => new(new OverwriteTarget.Role(new RoleId(Guild.Value)), new Overwrite(allowed, denied));

    public static ChannelLock AChannelLock(
        ItemState state,
        DateTimeOffset end,
        long allowed = 0,
        long denied = 0,
        int attempts = 0,
        ChannelId? channel = null,
        Option<ItemFailure> failure = default
    ) =>
        new(
            Guild,
            channel ?? TextId,
            None,
            new ModeratorId(Moderator.Value),
            At,
            end,
            new PreviouslyAllowedPermissions(allowed),
            new PreviouslyDeniedPermissions(denied),
            state
        )
        {
            Retry = new OutboxRetry(attempts, None, failure),
        };

    public static ThreadLock AThreadLock(DateTimeOffset end) =>
        new(
            Guild,
            ThreadId,
            None,
            new ModeratorId(Moderator.Value),
            At,
            end,
            new ItemState.Active(At)
        );

    /// <summary>The Dapper record of <paramref name="channelLock" />, for the fake database to return.</summary>
    public static LockSql.ChannelLockRecord RecordOf(ChannelLock channelLock) =>
        new(
            (long)channelLock.Guild.Value,
            (long)channelLock.Channel.Value,
            channelLock.SetAt,
            null,
            (long)channelLock.SetBy.Value,
            channelLock.EndTime,
            ItemRecords.StateName(channelLock.State),
            channelLock.State is ItemState.Active(var at) ? at : null,
            channelLock.State switch
            {
                ItemState.Expired(var ended) => ended,
                ItemState.Removed(var removed, _, _) => removed,
                _ => null,
            },
            channelLock.State is ItemState.Removed(_, var by, _) ? (long)by.Value : null,
            null,
            channelLock.Retry.Attempts,
            null,
            channelLock.Retry.LastFailure.Map(failure => failure.ToString()).OrNull(),
            channelLock.PreviouslyAllowed.Permissions,
            channelLock.PreviouslyDenied.Permissions
        );

    public static LockSql.ThreadLockRecord RecordOf(ThreadLock threadLock) =>
        new(
            (long)threadLock.Guild.Value,
            (long)threadLock.Channel.Value,
            threadLock.SetAt,
            null,
            (long)threadLock.SetBy.Value,
            threadLock.EndTime,
            ItemRecords.StateName(threadLock.State),
            threadLock.State is ItemState.Active(var at) ? at : null,
            null,
            null,
            null,
            0,
            null,
            null
        );
}
