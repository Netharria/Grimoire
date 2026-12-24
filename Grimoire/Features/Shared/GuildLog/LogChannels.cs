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
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.GuildLog;

/// <summary>A log's channel: set, and its module on. Each read is a settings span.</summary>
public static class LogChannels<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    /// <summary>The log's channel when its module is on and a channel is set; otherwise None.</summary>
    public static Eff<RT, Option<ChannelId>> Of(GuildId guild, GuildLogType type) =>
        Settings<RT>
            .IsEnabled(guild, type.GetLogTypeModule())
            .Bind(enabled =>
                enabled ? ChannelIn(guild, type) : Eff<RT, Option<ChannelId>>.Pure(None)
            );

    private static Eff<RT, Option<ChannelId>> ChannelIn(GuildId guild, GuildLogType type) =>
        LogChannelDocument.Read(type, new SettingsReader(guild));

    private readonly struct SettingsReader(GuildId guild)
        : ILogChannelReader<Eff<RT, Option<ChannelId>>>
    {
        public Eff<RT, Option<ChannelId>> Read<T>(GuildLogType type)
            where T : class, ILogChannelDocument<T> =>
            Settings<RT>.Read<T>(guild).Map(document => Optional(document.LogChannel(type)));

        public Eff<RT, Option<ChannelId>> Fail(Error error) =>
            Eff<RT, Option<ChannelId>>.Fail(error);
    }
}

/// <summary>Which settings document holds each log's channel.</summary>
public static class LogChannelDocument
{
    /// <summary>The log's channel, read by <paramref name="reader" /> from the document that holds it.</summary>
    [Pure]
    public static R Read<R>(GuildLogType type, ILogChannelReader<R> reader) =>
        type.Document() switch
        {
            SettingsDocument.General => reader.Read<GeneralConfig>(type),
            SettingsDocument.Leveling => reader.Read<LevelingConfig>(type),
            SettingsDocument.MessageLog => reader.Read<MessageLogConfig>(type),
            SettingsDocument.Moderation => reader.Read<ModerationConfig>(type),
            SettingsDocument.UserLog => reader.Read<UserLogConfig>(type),
            var document => reader.Fail(
                Error.New(
                    new InvariantViolationException(
                        $"The {type} log has no channel in the {document} document."
                    )
                )
            ),
        };
}

/// <summary>Reads a log's channel from one settings document type, in some effect.</summary>
public interface ILogChannelReader<out R>
{
    R Read<T>(GuildLogType type)
        where T : class, ILogChannelDocument<T>;

    R Fail(Error error);
}
