// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Enums;

namespace Grimoire.Settings.Domain.Documents;

/// <summary>
///     A document that belongs to a module: <c>Settings&lt;RT&gt;.WhenEnabled</c> reads it only while that module is
///     on. <c>ModuleStates</c> and <c>GeneralConfig</c> belong to no module.
/// </summary>
public interface IModuleDocument<TSelf> : ISettingsDocument<TSelf>
    where TSelf : class, IModuleDocument<TSelf>
{
    static abstract Module Module { get; }
}

/// <summary>
///     A guild settings document. Every field is optional: a missing document or field means the default, so
///     <see cref="Empty" /> is what a guild that never changed anything has.
/// </summary>
public interface ISettingsDocument<TSelf>
    where TSelf : class, ISettingsDocument<TSelf>
{
    static abstract SettingsDocument Kind { get; }

    static abstract TSelf Empty { get; }
}

/// <summary>
///     The kinds of guild settings document, one of each per guild. Stored by name in
///     <c>Settings."GuildSettings"."Document"</c>: renaming a value needs a migration.
///     <see cref="SettingsDocument.Rewards" /> and the kinds after it are the settings collections.
/// </summary>
public enum SettingsDocument
{
    Modules,
    General,
    Leveling,
    MessageLog,
    Moderation,
    UserLog,
    Rewards,
    XpExclusions,
    MessageLogOverrides,
    SpamFilterOverrides,
    DiagnosticsIgnores,
}

/// <summary>A document that holds the channels of some guild logs. A null channel means the log is off.</summary>
public interface ILogChannelDocument<TSelf> : ISettingsDocument<TSelf>
    where TSelf : class, ILogChannelDocument<TSelf>
{
    ChannelId? LogChannel(GuildLogType type);

    TSelf WithLogChannel(GuildLogType type, ChannelId? channel);
}

/// <summary>A module document holding a rule per channel, the nearest one deciding (<see cref="ChannelRules" />).</summary>
public interface IChannelRuleDocument<TSelf> : IModuleDocument<TSelf>
    where TSelf : class, IChannelRuleDocument<TSelf>
{
    Map<ChannelId, ChannelRule> Channels { get; }

    /// <summary>Sets the channel's rule, or with <c>None</c> clears it.</summary>
    TSelf With(ChannelId channel, Option<ChannelRule> rule);
}

public static class SettingsDocumentExtensions
{
    extension(GuildLogType guildLogType)
    {
        /// <summary>The document that holds this log's channel.</summary>
        public SettingsDocument Document() =>
            guildLogType switch
            {
                GuildLogType.Moderation => SettingsDocument.General,
                GuildLogType.Leveling or GuildLogType.LevelRewards => SettingsDocument.Leveling,
                GuildLogType.MessageEdited
                or GuildLogType.MessageDeleted
                or GuildLogType.BulkMessageDeleted
                or GuildLogType.ReactionRemoved => SettingsDocument.MessageLog,
                GuildLogType.UserJoined
                or GuildLogType.UserLeft
                or GuildLogType.AvatarUpdated
                or GuildLogType.NicknameUpdated
                or GuildLogType.UsernameUpdated => SettingsDocument.UserLog,
                GuildLogType.PublicModeration => SettingsDocument.Moderation,
                _ => throw new ArgumentOutOfRangeException(
                    nameof(guildLogType),
                    guildLogType,
                    null
                ),
            };
    }

    /// <summary>A log type that the document doesn't hold: a bug in the caller's dispatch.</summary>
    internal static InvariantViolationException NotIn(
        GuildLogType type,
        SettingsDocument document
    ) => new($"The {document} document holds no channel for the {type} log.");
}
