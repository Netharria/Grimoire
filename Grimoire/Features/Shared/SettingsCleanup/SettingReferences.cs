// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Shared.SettingsCleanup;

public static class SettingReferences
{
    /// <summary>Every log, in the order the settings commands list them.</summary>
    public static readonly Seq<GuildLogType> LogOrder =
    [
        GuildLogType.Moderation,
        GuildLogType.PublicModeration,
        GuildLogType.MessageDeleted,
        GuildLogType.BulkMessageDeleted,
        GuildLogType.MessageEdited,
        GuildLogType.ReactionRemoved,
        GuildLogType.UserJoined,
        GuildLogType.UserLeft,
        GuildLogType.UsernameUpdated,
        GuildLogType.NicknameUpdated,
        GuildLogType.AvatarUpdated,
        GuildLogType.Leveling,
        GuildLogType.LevelRewards,
    ];

    /// <summary>
    ///     Every reference, module by module in the report's order (Moderation, General, Spam filter, Message log, User
    ///     log, Leveling), each in the order its settings commands list them. A log that's off isn't one.
    /// </summary>
    [Pure]
    public static Seq<SettingReference> Of(ConfiguredSettings settings) =>
        settings.Moderation.Map(Logs).IfNone([])
        + settings
            .Ignores.Map(ignores => Entries(SettingsCollection.DiagnosticsIgnores, ignores.Roles))
            .IfNone([])
        + Logs(settings.General)
        + (
            settings.General.UserCommandChannel is { } commands
                ? Seq<SettingReference>(new SettingReference.UserCommandChannel(commands))
                : []
        )
        + settings
            .SpamFilter.Map(spam =>
                Entries(SettingsCollection.SpamFilterOverrides, spam.Channels.Keys)
            )
            .IfNone([])
        + settings
            .MessageLog.Map(log =>
                Logs(log.Config)
                + Entries(SettingsCollection.MessageLogOverrides, log.Overrides.Channels.Keys)
            )
            .IfNone([])
        + settings.UserLog.Map(Logs).IfNone([])
        + settings
            .Leveling.Map(leveling =>
                Logs(leveling.Config)
                + Rewards(leveling.Rewards)
                + Entries(SettingsCollection.XpExclusions, leveling.Exclusions.Channels.Keys)
                + Entries(SettingsCollection.XpExclusions, leveling.Exclusions.Roles)
            )
            .IfNone([]);

    private static Seq<SettingReference> Logs<T>(T document)
        where T : class, ILogChannelDocument<T> =>
        LogTypes<T>()
            .Choose(type =>
                Optional(document.LogChannel(type))
                    .Map(channel => new SettingReference.Log(type, channel).As())
            );

    /// <summary>The log types a document holds the channels of, in <see cref="LogOrder" />.</summary>
    [Pure]
    public static Seq<GuildLogType> LogTypes<T>()
        where T : class, ILogChannelDocument<T> =>
        LogOrder.Filter(type => type.Document() == T.Kind);

    private static Seq<SettingReference> Entries(
        SettingsCollection collection,
        IEnumerable<ChannelId> channels
    ) =>
        toSeq(
            channels
                .Order()
                .Select(channel =>
                    new SettingReference.Entry(collection, new EntryTarget.Channel(channel)).As()
                )
        );

    private static Seq<SettingReference> Entries(
        SettingsCollection collection,
        IEnumerable<RoleId> roles
    ) =>
        toSeq(
            roles
                .Order()
                .Select(role =>
                    new SettingReference.Entry(collection, new EntryTarget.Role(role)).As()
                )
        );

    private static Seq<SettingReference> Rewards(LevelRewards rewards) =>
        toSeq(
            rewards
                .Roles.Pairs.OrderBy(pair => pair.Value.Level)
                .ThenBy(pair => pair.Key.Value)
                .Select(pair => new SettingReference.Reward(pair.Key, pair.Value.Level.Value).As())
        );
}

/// <summary>A settings collection whose entries name channels or roles.</summary>
public enum SettingsCollection
{
    MessageLogOverrides,
    SpamFilterOverrides,
    XpExclusions,
    DiagnosticsIgnores,
}

/// <summary>One place a guild's settings point at a channel or role, and so what it needs from it.</summary>
public closed record SettingReference
{
    /// <summary>The module it belongs to, which is its report section.</summary>
    public Module Module =>
        this switch
        {
            Log log => log.Type.GetLogTypeModule(),
            UserCommandChannel => Module.General,
            Reward => Module.Leveling,
            Entry entry => ModuleOf(entry.Collection),
        };

    /// <summary>The module whose documents hold the collection.</summary>
    [Pure]
    public static Module ModuleOf(SettingsCollection collection) =>
        collection switch
        {
            SettingsCollection.MessageLogOverrides => Module.MessageLog,
            SettingsCollection.SpamFilterOverrides => Module.AntiSpam,
            SettingsCollection.XpExclusions => Module.Leveling,
            SettingsCollection.DiagnosticsIgnores => Module.Moderation,
            _ => throw new ArgumentOutOfRangeException(nameof(collection), collection, null),
        };

    /// <summary>A log channel: the bot posts embeds there, and files for some logs.</summary>
    public sealed record Log(GuildLogType Type, ChannelId Channel) : SettingReference;

    /// <summary>Where members may use the user commands publicly. It only has to exist.</summary>
    public sealed record UserCommandChannel(ChannelId Channel) : SettingReference;

    /// <summary>A level reward: the bot gives the role.</summary>
    public sealed record Reward(RoleId Role, int Level) : SettingReference;

    /// <summary>A collection entry. It does nothing once its channel or role is gone.</summary>
    public sealed record Entry(SettingsCollection Collection, EntryTarget Target)
        : SettingReference;

    /// <summary>This case as a <see cref="SettingReference" />.</summary>
    public SettingReference As() => this;
}

/// <summary>A channel or role a collection entry names. Members aren't here: a member who left can come back.</summary>
public closed record EntryTarget
{
    public sealed record Channel(ChannelId Id) : EntryTarget;

    public sealed record Role(RoleId Id) : EntryTarget;

    /// <summary>This case as a <see cref="EntryTarget" />.</summary>
    public EntryTarget As() => this;
}
