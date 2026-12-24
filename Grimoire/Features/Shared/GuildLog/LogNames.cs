// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Enums;

namespace Grimoire.Features.Shared.GuildLog;

/// <summary>Each guild log in words, and the command that sets its channel. Pure.</summary>
public static class LogNames
{
    /// <summary>The command that sets the user command channel.</summary>
    public const string UserCommandChannelCommand = "/GeneralSettings UserCommands";

    /// <summary>The log in words, with its article: "the delete log".</summary>
    [Pure]
    public static string Of(GuildLogType type) => $"the {Bare(type)}";

    /// <summary>The log in words, without an article: "delete log".</summary>
    [Pure]
    public static string Bare(GuildLogType type) =>
        type switch
        {
            GuildLogType.Moderation => "moderation log",
            GuildLogType.PublicModeration => "public ban log",
            GuildLogType.MessageDeleted => "delete log",
            GuildLogType.BulkMessageDeleted => "bulk delete log",
            GuildLogType.MessageEdited => "edit log",
            GuildLogType.ReactionRemoved => "reaction removal log",
            GuildLogType.UserJoined => "join log",
            GuildLogType.UserLeft => "leave log",
            GuildLogType.UsernameUpdated => "username log",
            GuildLogType.NicknameUpdated => "nickname log",
            GuildLogType.AvatarUpdated => "avatar log",
            GuildLogType.Leveling => "level-up log",
            GuildLogType.LevelRewards => "reward log",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
        };

    /// <summary>The command that sets the log's channel.</summary>
    [Pure]
    public static string CommandFor(GuildLogType type) =>
        type switch
        {
            GuildLogType.Moderation => "/GeneralSettings ModLogChannel",
            GuildLogType.PublicModeration => "/ModSettings PublicBanLog",
            GuildLogType.MessageDeleted
            or GuildLogType.BulkMessageDeleted
            or GuildLogType.MessageEdited
            or GuildLogType.ReactionRemoved => "/Log Message Set",
            GuildLogType.UserJoined
            or GuildLogType.UserLeft
            or GuildLogType.UsernameUpdated
            or GuildLogType.NicknameUpdated
            or GuildLogType.AvatarUpdated => "/Log User Set",
            GuildLogType.Leveling => "/LevelSettings LogSet",
            GuildLogType.LevelRewards => "/LevelSettings RewardLogSet",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
        };
}
