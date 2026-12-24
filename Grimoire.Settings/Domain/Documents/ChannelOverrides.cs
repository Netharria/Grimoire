// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Enums;

namespace Grimoire.Settings.Domain.Documents;

/// <summary>The channels whose messages are always or never logged.</summary>
public sealed record MessageLogOverrides : IChannelRuleDocument<MessageLogOverrides>
{
    public Map<ChannelId, ChannelRule> Channels { get; init; }

    public static SettingsDocument Kind => SettingsDocument.MessageLogOverrides;
    public static MessageLogOverrides Empty { get; } = new();
    public static Module Module => Module.MessageLog;

    /// <summary>Sets the channel's rule, or with <c>None</c> clears it.</summary>
    public MessageLogOverrides With(ChannelId channel, Option<ChannelRule> rule) =>
        this with
        {
            Channels = ChannelRules.With(this.Channels, channel, rule),
        };

    /// <summary>
    ///     The nearest rule from the channel up through its parents decides (<see cref="ChannelRules.Nearest" />), and
    ///     with none the message is logged.
    /// </summary>
    public bool ShouldLog(ChannelId channel, IReadOnlyDictionary<ChannelId, ChannelId?> parents) =>
        this.Applies(channel, parents);
}

/// <summary>The channels whose messages are always or never checked for spam.</summary>
public sealed record SpamFilterOverrides : IChannelRuleDocument<SpamFilterOverrides>
{
    public Map<ChannelId, ChannelRule> Channels { get; init; }

    public static SettingsDocument Kind => SettingsDocument.SpamFilterOverrides;
    public static SpamFilterOverrides Empty { get; } = new();
    public static Module Module => Module.AntiSpam;

    /// <summary>Sets the channel's rule, or with <c>None</c> clears it.</summary>
    public SpamFilterOverrides With(ChannelId channel, Option<ChannelRule> rule) =>
        this with
        {
            Channels = ChannelRules.With(this.Channels, channel, rule),
        };

    /// <summary>
    ///     The nearest rule from the channel up through its parents decides (<see cref="ChannelRules.Nearest" />), and
    ///     with none the message is filtered.
    /// </summary>
    public bool Filters(ChannelId channel, IReadOnlyDictionary<ChannelId, ChannelId?> parents) =>
        this.Applies(channel, parents);
}
