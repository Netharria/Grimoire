// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Serialization;
using Grimoire.Settings.Domain.Values;
using Grimoire.Settings.Enums;

namespace Grimoire.Settings.Domain.Documents;

/// <summary>
///     Which modules are on: one document for all six. A missing flag is off. General has no flag: it is always on.
/// </summary>
public sealed record ModuleStates : ISettingsDocument<ModuleStates>
{
    public bool Leveling { get; init; }
    public bool UserLog { get; init; }
    public bool Moderation { get; init; }
    public bool MessageLog { get; init; }
    public bool Commands { get; init; }
    public bool AntiSpam { get; init; }

    public static SettingsDocument Kind => SettingsDocument.Modules;
    public static ModuleStates Empty { get; } = new();

    public bool IsEnabled(Module module) =>
        module switch
        {
            Module.General => true,
            Module.Leveling => this.Leveling,
            Module.UserLog => this.UserLog,
            Module.Moderation => this.Moderation,
            Module.MessageLog => this.MessageLog,
            Module.Commands => this.Commands,
            Module.AntiSpam => this.AntiSpam,
            _ => throw new ArgumentOutOfRangeException(nameof(module), module, null),
        };

    /// <summary>The flags with <paramref name="module" /> turned on or off.</summary>
    public ModuleStates With(ToggleableModule module, bool enabled) =>
        module switch
        {
            ToggleableModule.Leveling => this with { Leveling = enabled },
            ToggleableModule.UserLog => this with { UserLog = enabled },
            ToggleableModule.Moderation => this with { Moderation = enabled },
            ToggleableModule.MessageLog => this with { MessageLog = enabled },
            ToggleableModule.Commands => this with { Commands = enabled },
            ToggleableModule.AntiSpam => this with { AntiSpam = enabled },
            _ => throw new ArgumentOutOfRangeException(nameof(module), module, null),
        };
}

/// <summary>The settings that belong to no module: the moderation log and the user command channel.</summary>
public sealed record GeneralConfig : ILogChannelDocument<GeneralConfig>
{
    public ChannelId? ModerationLogChannel { get; init; }
    public ChannelId? UserCommandChannel { get; init; }

    public static SettingsDocument Kind => SettingsDocument.General;
    public static GeneralConfig Empty { get; } = new();

    public ChannelId? LogChannel(GuildLogType type) =>
        type is GuildLogType.Moderation
            ? this.ModerationLogChannel
            : throw SettingsDocumentExtensions.NotIn(type, Kind);

    public GeneralConfig WithLogChannel(GuildLogType type, ChannelId? channel) =>
        type is GuildLogType.Moderation
            ? this with
            {
                ModerationLogChannel = channel,
            }
            : throw SettingsDocumentExtensions.NotIn(type, Kind);
}

public sealed record LevelingConfig
    : ILogChannelDocument<LevelingConfig>,
        IModuleDocument<LevelingConfig>
{
    public XpGainAmount? XpGainAmount { get; init; }
    public LevelScalingBase? LevelScalingBase { get; init; }
    public LevelScalingModifier? LevelScalingModifier { get; init; }

    [JsonPropertyName("XpTimeoutSeconds")]
    public XpTimeoutPeriod? XpTimeout { get; init; }

    /// <summary>Where level-ups are posted; none when the level-up log is off.</summary>
    public ChannelId? LogChannel { get; init; }

    /// <summary>Where granted rewards are posted; none when the reward log is off.</summary>
    public ChannelId? RewardLogChannel { get; init; }

    public static SettingsDocument Kind => SettingsDocument.Leveling;
    public static LevelingConfig Empty { get; } = new();

    ChannelId? ILogChannelDocument<LevelingConfig>.LogChannel(GuildLogType type) =>
        type switch
        {
            GuildLogType.Leveling => this.LogChannel,
            GuildLogType.LevelRewards => this.RewardLogChannel,
            _ => throw SettingsDocumentExtensions.NotIn(type, Kind),
        };

    public LevelingConfig WithLogChannel(GuildLogType type, ChannelId? channel) =>
        type switch
        {
            GuildLogType.Leveling => this with { LogChannel = channel },
            GuildLogType.LevelRewards => this with { RewardLogChannel = channel },
            _ => throw SettingsDocumentExtensions.NotIn(type, Kind),
        };

    public static Module Module => Module.Leveling;

    /// <summary>The settings with each missing one filled in with its default.</summary>
    public LevelingSettingEntry Resolve() =>
        new(
            this.XpTimeout ?? XpTimeoutPeriod.Default,
            this.LevelScalingModifier ?? Values.LevelScalingModifier.Default,
            this.LevelScalingBase ?? Values.LevelScalingBase.Default,
            this.XpGainAmount ?? Values.XpGainAmount.Default
        );
}

public sealed record MessageLogConfig
    : ILogChannelDocument<MessageLogConfig>,
        IModuleDocument<MessageLogConfig>
{
    public ChannelId? DeleteLogChannel { get; init; }
    public ChannelId? BulkDeleteLogChannel { get; init; }
    public ChannelId? EditLogChannel { get; init; }

    /// <summary>Where quick reaction removals are posted; none when the reaction removal log is off.</summary>
    public ChannelId? ReactionLogChannel { get; init; }

    /// <summary>How soon after it was added a removal is posted; none for the default.</summary>
    [JsonPropertyName("QuickRemovalSeconds")]
    public QuickRemovalWindow? QuickRemoval { get; init; }

    /// <summary>The window, with the default for no setting.</summary>
    [JsonIgnore]
    public QuickRemovalWindow Window => this.QuickRemoval ?? QuickRemovalWindow.Default;

    public static SettingsDocument Kind => SettingsDocument.MessageLog;
    public static MessageLogConfig Empty { get; } = new();

    public ChannelId? LogChannel(GuildLogType type) =>
        type switch
        {
            GuildLogType.MessageDeleted => this.DeleteLogChannel,
            GuildLogType.BulkMessageDeleted => this.BulkDeleteLogChannel,
            GuildLogType.MessageEdited => this.EditLogChannel,
            GuildLogType.ReactionRemoved => this.ReactionLogChannel,
            _ => throw SettingsDocumentExtensions.NotIn(type, Kind),
        };

    public MessageLogConfig WithLogChannel(GuildLogType type, ChannelId? channel) =>
        type switch
        {
            GuildLogType.MessageDeleted => this with { DeleteLogChannel = channel },
            GuildLogType.BulkMessageDeleted => this with { BulkDeleteLogChannel = channel },
            GuildLogType.MessageEdited => this with { EditLogChannel = channel },
            GuildLogType.ReactionRemoved => this with { ReactionLogChannel = channel },
            _ => throw SettingsDocumentExtensions.NotIn(type, Kind),
        };

    public static Module Module => Module.MessageLog;
}

public sealed record ModerationConfig
    : ILogChannelDocument<ModerationConfig>,
        IModuleDocument<ModerationConfig>
{
    public ChannelId? PublicModerationLogChannel { get; init; }

    /// <summary>How long a sin counts; none for the default.</summary>
    [JsonPropertyName("AutoPardonAfterSeconds")]
    public AutoPardonWindow? AutoPardonAfter { get; init; }

    /// <summary>The window a sin counts for, with the default for no setting.</summary>
    [JsonIgnore]
    public AutoPardonWindow AutoPardon => this.AutoPardonAfter ?? AutoPardonWindow.Default;

    public RoleId? MuteRole { get; init; }

    public static SettingsDocument Kind => SettingsDocument.Moderation;
    public static ModerationConfig Empty { get; } = new();

    public ChannelId? LogChannel(GuildLogType type) =>
        type is GuildLogType.PublicModeration
            ? this.PublicModerationLogChannel
            : throw SettingsDocumentExtensions.NotIn(type, Kind);

    public ModerationConfig WithLogChannel(GuildLogType type, ChannelId? channel) =>
        type is GuildLogType.PublicModeration
            ? this with
            {
                PublicModerationLogChannel = channel,
            }
            : throw SettingsDocumentExtensions.NotIn(type, Kind);

    public static Module Module => Module.Moderation;
}

public sealed record UserLogConfig
    : ILogChannelDocument<UserLogConfig>,
        IModuleDocument<UserLogConfig>
{
    public ChannelId? JoinLogChannel { get; init; }
    public ChannelId? LeaveLogChannel { get; init; }
    public ChannelId? UsernameLogChannel { get; init; }
    public ChannelId? NicknameLogChannel { get; init; }
    public ChannelId? AvatarLogChannel { get; init; }

    public static SettingsDocument Kind => SettingsDocument.UserLog;
    public static UserLogConfig Empty { get; } = new();

    public ChannelId? LogChannel(GuildLogType type) =>
        type switch
        {
            GuildLogType.UserJoined => this.JoinLogChannel,
            GuildLogType.UserLeft => this.LeaveLogChannel,
            GuildLogType.UsernameUpdated => this.UsernameLogChannel,
            GuildLogType.NicknameUpdated => this.NicknameLogChannel,
            GuildLogType.AvatarUpdated => this.AvatarLogChannel,
            _ => throw SettingsDocumentExtensions.NotIn(type, Kind),
        };

    public UserLogConfig WithLogChannel(GuildLogType type, ChannelId? channel) =>
        type switch
        {
            GuildLogType.UserJoined => this with { JoinLogChannel = channel },
            GuildLogType.UserLeft => this with { LeaveLogChannel = channel },
            GuildLogType.UsernameUpdated => this with { UsernameLogChannel = channel },
            GuildLogType.NicknameUpdated => this with { NicknameLogChannel = channel },
            GuildLogType.AvatarUpdated => this with { AvatarLogChannel = channel },
            _ => throw SettingsDocumentExtensions.NotIn(type, Kind),
        };

    public static Module Module => Module.UserLog;
}
