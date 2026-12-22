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

/// <summary>A settings collection whose entries name channels or roles.</summary>
public enum SettingsCollection
{
    MessageLogOverrides,
    SpamFilterOverrides,
    XpExclusions,
    DiagnosticsIgnores
}

/// <summary>A channel or role a collection entry names. Members aren't here: a member who left can come back.</summary>
public abstract record EntryTarget
{
    private EntryTarget() { }

    public sealed record Channel(ChannelId Id) : EntryTarget;

    public sealed record Role(RoleId Id) : EntryTarget;
}

/// <summary>One place a guild's settings point at a channel or role, and so what it needs from it.</summary>
public abstract record SettingReference
{
    private SettingReference() { }

    /// <summary>The module it belongs to, which is its report section.</summary>
    public Module Module => this switch
    {
        Log log => log.Type.GetLogTypeModule(),
        UserCommandChannel => Module.General,
        Reward => Module.Leveling,
        Entry entry => ModuleOf(entry.Collection),
        _ => throw new InvariantViolationException($"Unknown setting reference {GetType().Name}.")
    };

    /// <summary>The module whose documents hold the collection.</summary>
    [Pure]
    public static Module ModuleOf(SettingsCollection collection) => collection switch
    {
        SettingsCollection.MessageLogOverrides => Module.MessageLog,
        SettingsCollection.SpamFilterOverrides => Module.AntiSpam,
        SettingsCollection.XpExclusions => Module.Leveling,
        SettingsCollection.DiagnosticsIgnores => Module.Moderation,
        _ => throw new ArgumentOutOfRangeException(nameof(collection), collection, null)
    };

    /// <summary>A log channel: the bot posts embeds there, and files for some logs.</summary>
    public sealed record Log(GuildLogType Type, ChannelId Channel) : SettingReference;

    /// <summary>Where members may use the user commands publicly. It only has to exist.</summary>
    public sealed record UserCommandChannel(ChannelId Channel) : SettingReference;

    /// <summary>A level reward: the bot gives the role.</summary>
    public sealed record Reward(RoleId Role, int Level) : SettingReference;

    /// <summary>A collection entry. It does nothing once its channel or role is gone.</summary>
    public sealed record Entry(SettingsCollection Collection, EntryTarget Target) : SettingReference;
}

/// <summary>The documents of the modules that are on; None for one that's off.</summary>
public sealed record ConfiguredSettings(
    GeneralConfig General,
    Option<ModerationConfig> Moderation,
    Option<DiagnosticsIgnoreList> Ignores,
    Option<(MessageLogConfig Config, MessageLogOverrides Overrides)> MessageLog,
    Option<UserLogConfig> UserLog,
    Option<(LevelingConfig Config, LevelRewards Rewards, XpExclusions Exclusions)> Leveling,
    Option<SpamFilterOverrides> SpamFilter);

/// <summary>Channels and roles confirmed deleted, whose settings are to be removed.</summary>
public sealed record DeletedTargets(Seq<ChannelId> Channels, Seq<RoleId> Roles)
{
    public bool IsEmpty => Channels.IsEmpty && Roles.IsEmpty;

    public static DeletedTargets Channel(ChannelId channel) => new([channel], []);

    public static DeletedTargets Role(RoleId role) => new([], [role]);
}

/// <summary>A setting taken off because what it named was deleted. Wording is the renderer's.</summary>
public abstract record RemovedSetting
{
    private RemovedSetting() { }

    /// <summary>Whether the moderators must set something again: a log, the user command channel, the mute role.</summary>
    public bool NeedsSettingAgain => this is Log or UserCommandChannel or MuteRole;

    public sealed record Log(GuildLogType Type) : RemovedSetting;

    public sealed record UserCommandChannel : RemovedSetting;

    public sealed record MuteRole : RemovedSetting;

    public sealed record Reward(int Level) : RemovedSetting;

    public sealed record Entry(SettingsCollection Collection) : RemovedSetting;
}

public static class SettingReferences
{
    /// <summary>Every log, in the order the settings commands list them.</summary>
    public static readonly Seq<GuildLogType> LogOrder =
    [
        GuildLogType.Moderation, GuildLogType.PublicModeration,
        GuildLogType.MessageDeleted, GuildLogType.BulkMessageDeleted, GuildLogType.MessageEdited,
        GuildLogType.ReactionRemoved,
        GuildLogType.UserJoined, GuildLogType.UserLeft, GuildLogType.UsernameUpdated, GuildLogType.NicknameUpdated,
        GuildLogType.AvatarUpdated, GuildLogType.Leveling, GuildLogType.LevelRewards
    ];

    /// <summary>
    ///     Every reference, module by module in the report's order (Moderation, General, Spam filter, Message log, User
    ///     log, Leveling), each in the order its settings commands list them. A log that's off isn't one.
    /// </summary>
    [Pure]
    public static Seq<SettingReference> Of(ConfiguredSettings settings) =>
        settings.Moderation.Map(Logs).IfNone([])
        + settings.Ignores.Map(ignores => Entries(SettingsCollection.DiagnosticsIgnores, ignores.Roles)).IfNone([])
        + Logs(settings.General)
        + (settings.General.UserCommandChannel is { } commands
            ? Seq<SettingReference>(new SettingReference.UserCommandChannel(commands))
            : [])
        + settings.SpamFilter
            .Map(spam => Entries(SettingsCollection.SpamFilterOverrides, spam.Channels.Keys)).IfNone([])
        + settings.MessageLog.Map(log => Logs(log.Config)
                                         + Entries(SettingsCollection.MessageLogOverrides, log.Overrides.Channels.Keys))
            .IfNone([])
        + settings.UserLog.Map(Logs).IfNone([])
        + settings.Leveling.Map(leveling => Logs(leveling.Config)
                                            + Rewards(leveling.Rewards)
                                            + Entries(SettingsCollection.XpExclusions, leveling.Exclusions.Channels.Keys)
                                            + Entries(SettingsCollection.XpExclusions, leveling.Exclusions.Roles))
            .IfNone([]);

    /// <summary>The log types a document holds the channels of, in <see cref="LogOrder" />.</summary>
    [Pure]
    public static Seq<GuildLogType> LogTypes<T>() where T : class, ILogChannelDocument<T> =>
        LogOrder.Filter(type => type.Document() == T.Kind);

    private static Seq<SettingReference> Logs<T>(T document) where T : class, ILogChannelDocument<T> =>
        LogTypes<T>().Choose(type => Optional(document.LogChannel(type))
            .Map(SettingReference (channel) => new SettingReference.Log(type, channel)));

    private static Seq<SettingReference> Rewards(LevelRewards rewards) =>
        toSeq(rewards.Roles.Pairs
            .OrderBy(pair => pair.Value.Level).ThenBy(pair => pair.Key.Value)
            .Select(SettingReference (pair) => new SettingReference.Reward(pair.Key, pair.Value.Level.Value)));

    private static Seq<SettingReference> Entries(SettingsCollection collection, IEnumerable<ChannelId> channels) =>
        toSeq(channels.Order().Select(SettingReference (channel) =>
            new SettingReference.Entry(collection, new EntryTarget.Channel(channel))));

    private static Seq<SettingReference> Entries(SettingsCollection collection, IEnumerable<RoleId> roles) =>
        toSeq(roles.Order().Select(SettingReference (role) =>
            new SettingReference.Entry(collection, new EntryTarget.Role(role))));
}

/// <summary>
///     Each document without a deleted channel or role, and what that removed. A document that doesn't name it comes
///     back as it was, with nothing removed. Uses the documents' own methods.
/// </summary>
public static class Cleanup
{
    /// <summary>
    ///     The document without every deleted channel and role it names, one id after another through the single-id
    ///     cleanups, and everything that removed. The same document, with nothing removed, when it names none.
    /// </summary>
    [Pure]
    public static (T Document, Seq<RemovedSetting> Removed) Without<T>(T document, DeletedTargets deleted,
        Func<T, ChannelId, (T Document, Seq<RemovedSetting> Removed)> withoutChannel,
        Func<T, RoleId, (T Document, Seq<RemovedSetting> Removed)> withoutRole)
    {
        var afterChannels = deleted.Channels.Fold((Document: document, Removed: Seq<RemovedSetting>()),
            (state, channel) => Joined(state.Removed, withoutChannel(state.Document, channel)));
        return deleted.Roles.Fold(afterChannels,
            (state, role) => Joined(state.Removed, withoutRole(state.Document, role)));
    }

    [Pure]
    public static (GeneralConfig Document, Seq<RemovedSetting> Removed) WithoutChannel(GeneralConfig document,
        ChannelId channel)
    {
        var (withoutLogs, logs) = WithoutLogs(document, channel);
        return withoutLogs.UserCommandChannel == channel
            ? (withoutLogs with { UserCommandChannel = null }, logs.Add(new RemovedSetting.UserCommandChannel()))
            : (withoutLogs, logs);
    }

    [Pure]
    public static (ModerationConfig Document, Seq<RemovedSetting> Removed) WithoutChannel(ModerationConfig document,
        ChannelId channel) => WithoutLogs(document, channel);

    [Pure]
    public static (MessageLogConfig Document, Seq<RemovedSetting> Removed) WithoutChannel(MessageLogConfig document,
        ChannelId channel) => WithoutLogs(document, channel);

    [Pure]
    public static (UserLogConfig Document, Seq<RemovedSetting> Removed) WithoutChannel(UserLogConfig document,
        ChannelId channel) => WithoutLogs(document, channel);

    [Pure]
    public static (LevelingConfig Document, Seq<RemovedSetting> Removed) WithoutChannel(LevelingConfig document,
        ChannelId channel) => WithoutLogs(document, channel);

    [Pure]
    public static (MessageLogOverrides Document, Seq<RemovedSetting> Removed) WithoutChannel(
        MessageLogOverrides document, ChannelId channel) =>
        document.For(channel).IsSome
            ? (document.With(channel, None), [new RemovedSetting.Entry(SettingsCollection.MessageLogOverrides)])
            : (document, []);

    [Pure]
    public static (SpamFilterOverrides Document, Seq<RemovedSetting> Removed) WithoutChannel(
        SpamFilterOverrides document, ChannelId channel) =>
        document.For(channel).IsSome
            ? (document.With(channel, None), [new RemovedSetting.Entry(SettingsCollection.SpamFilterOverrides)])
            : (document, []);

    [Pure]
    public static (XpExclusions Document, Seq<RemovedSetting> Removed) WithoutChannel(XpExclusions document,
        ChannelId channel) =>
        document.For(channel).IsSome
            ? (document.With(channel, None), [new RemovedSetting.Entry(SettingsCollection.XpExclusions)])
            : (document, []);

    [Pure]
    public static (ModerationConfig Document, Seq<RemovedSetting> Removed) WithoutRole(ModerationConfig document,
        RoleId role) =>
        document.MuteRole == role
            ? (document with { MuteRole = null }, [new RemovedSetting.MuteRole()])
            : (document, []);

    [Pure]
    public static (DiagnosticsIgnoreList Document, Seq<RemovedSetting> Removed) WithoutRole(
        DiagnosticsIgnoreList document, RoleId role)
    {
        var (without, removed) = document.Remove([new DiagnosticsTarget.Role(role)]);
        return (without, toSeq(removed).Map(RemovedSetting (_) =>
            new RemovedSetting.Entry(SettingsCollection.DiagnosticsIgnores)));
    }

    [Pure]
    public static (LevelRewards Document, Seq<RemovedSetting> Removed) WithoutRole(LevelRewards document,
        RoleId role) =>
        document.Roles.Find(role).Match(
            reward => (document.Remove([role]).Document,
                Seq<RemovedSetting>(new RemovedSetting.Reward(reward.Level.Value))),
            () => (document, Seq<RemovedSetting>()));

    [Pure]
    public static (XpExclusions Document, Seq<RemovedSetting> Removed) WithoutRole(XpExclusions document,
        RoleId role) => Without(document, new XpTarget.Role(role));

    private static (XpExclusions Document, Seq<RemovedSetting> Removed) Without(XpExclusions document,
        XpTarget target)
    {
        var (without, removed) = document.Remove([target]);
        return (without, toSeq(removed).Map(RemovedSetting (_) =>
            new RemovedSetting.Entry(SettingsCollection.XpExclusions)));
    }

    private static (T Document, Seq<RemovedSetting> Removed) Joined<T>(Seq<RemovedSetting> before,
        (T Document, Seq<RemovedSetting> Removed) step) =>
        (step.Document, before + step.Removed);

    private static (T Document, Seq<RemovedSetting> Removed) WithoutLogs<T>(T document, ChannelId channel)
        where T : class, ILogChannelDocument<T> =>
        SettingReferences.LogTypes<T>()
            .Filter(type => document.LogChannel(type) == channel)
            .Fold((Document: document, Removed: Seq<RemovedSetting>()), (state, type) =>
                (state.Document.WithLogChannel(type, null), state.Removed.Add(new RemovedSetting.Log(type))));
}
