// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.Channels.GuildLog;

/// <summary>A log's channel: set, and its module on. Each read is a settings span.</summary>
public static class LogChannels<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    /// <summary>The log's channel when its module is on and a channel is set; otherwise None.</summary>
    public static Eff<RT, Option<ChannelId>> Of(GuildId guild, GuildLogType type) =>
        Settings<RT>.IsEnabled(guild, type.GetLogTypeModule())
            .Bind(enabled => enabled ? ChannelIn(guild, type) : Eff<RT, Option<ChannelId>>.Pure(None));

    private static Eff<RT, Option<ChannelId>> ChannelIn(GuildId guild, GuildLogType type) =>
        type.Document() switch
        {
            SettingsDocument.General => Read<GeneralConfig>(guild, type),
            SettingsDocument.Leveling => Read<LevelingConfig>(guild, type),
            SettingsDocument.MessageLog => Read<MessageLogConfig>(guild, type),
            SettingsDocument.Moderation => Read<ModerationConfig>(guild, type),
            SettingsDocument.UserLog => Read<UserLogConfig>(guild, type),
            var document => Eff<RT, Option<ChannelId>>.Fail(Error.New(
                new InvariantViolationException($"The {type} log has no channel in the {document} document.")))
        };

    private static Eff<RT, Option<ChannelId>> Read<T>(GuildId guild, GuildLogType type)
        where T : class, ILogChannelDocument<T> =>
        Settings<RT>.Read<T>(guild).Map(document => Optional(document.LogChannel(type)));
}

/// <summary>A log's channel straight from <see cref="ISettingsIO" />, for the guild log queue's gate.</summary>
public static class LogChannelLookup
{
    /// <summary>The log's channel when its module is on and a channel is set; otherwise None.</summary>
    public static IO<Option<ChannelId>> Of(ISettingsIO settings, GuildId guild, GuildLogType type) =>
        IsEnabled(settings, guild, type.GetLogTypeModule())
            .Bind(enabled => enabled ? ChannelIn(settings, guild, type) : IO.pure(Option<ChannelId>.None));

    private static IO<bool> IsEnabled(ISettingsIO settings, GuildId guild, Module module) =>
        module is Module.General
            ? IO.pure(true)
            : settings.Read<ModuleStates>(guild).Map(modules => modules.IsEnabled(module));

    private static IO<Option<ChannelId>> ChannelIn(ISettingsIO settings, GuildId guild, GuildLogType type) =>
        type.Document() switch
        {
            SettingsDocument.General => Read<GeneralConfig>(settings, guild, type),
            SettingsDocument.Leveling => Read<LevelingConfig>(settings, guild, type),
            SettingsDocument.MessageLog => Read<MessageLogConfig>(settings, guild, type),
            SettingsDocument.Moderation => Read<ModerationConfig>(settings, guild, type),
            SettingsDocument.UserLog => Read<UserLogConfig>(settings, guild, type),
            var document => IO.fail<Option<ChannelId>>(Error.New(
                new InvariantViolationException($"The {type} log has no channel in the {document} document.")))
        };

    private static IO<Option<ChannelId>> Read<T>(ISettingsIO settings, GuildId guild, GuildLogType type)
        where T : class, ILogChannelDocument<T> =>
        settings.Read<T>(guild).Map(document => Optional(document.LogChannel(type)));
}
