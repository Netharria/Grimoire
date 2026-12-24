// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;

namespace Grimoire.IntegrationTests;

/// <summary>Reads and writes settings documents through a live <see cref="ISettingsIO" />, for tests.</summary>
internal static class SettingsDocuments
{
    /// <summary>Runs <paramref name="io" /> and returns its value, or its failure.</summary>
    internal static async Task<Fin<T>> Run<T>(IO<T> io)
        where T : notnull
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        return await io.RunSafeAsync(linked.Env);
    }

    /// <summary>Stores <paramref name="change" /> to the guild's document by <paramref name="by" />, now.</summary>
    internal static Task<Fin<Write<T>>> Update<T>(
        this ISettingsIO settings,
        GuildId guild,
        ModeratorId by,
        Func<T, T> change
    )
        where T : class, ISettingsDocument<T> => settings.Change<T, T>(guild, by, document =>
        {
            var changed = change(document);
            return (changed, changed);
        });

    /// <summary>
    ///     Stores <paramref name="change" />'s document by <paramref name="by" />, now, and returns its result: Unchanged
    ///     when the document is the same.
    /// </summary>
    internal static Task<Fin<Write<R>>> Change<T, R>(
        this ISettingsIO settings,
        GuildId guild,
        ModeratorId by,
        Func<T, (T Document, R Result)> change
    )
        where T : class, ISettingsDocument<T> =>
        Run(
            settings.Update<T, R>(guild, by, DateTimeOffset.UtcNow, document =>
                Fin.Succ(change(document))
            )
        );

    /// <summary>The guild's document, through the cache.</summary>
    internal static async Task<T> ReadAsync<T>(this ISettingsIO settings, GuildId guild)
        where T : class, ISettingsDocument<T> =>
        (await Run(settings.Read<T>(guild))).ShouldSucceed();

    /// <summary>The channel of a guild log, from the document that holds it.</summary>
    internal static async Task<Option<ChannelId>> LogChannelAsync(
        this ISettingsIO settings,
        GuildLogType type,
        GuildId guild
    ) =>
        Prelude.Optional(
            type.Document() switch
            {
                SettingsDocument.General => await settings.LogChannelOf<GeneralConfig>(type, guild),
                SettingsDocument.Leveling => await settings.LogChannelOf<LevelingConfig>(
                    type,
                    guild
                ),
                SettingsDocument.MessageLog => await settings.LogChannelOf<MessageLogConfig>(
                    type,
                    guild
                ),
                SettingsDocument.Moderation => await settings.LogChannelOf<ModerationConfig>(
                    type,
                    guild
                ),
                SettingsDocument.UserLog => await settings.LogChannelOf<UserLogConfig>(type, guild),
                _ => throw new ArgumentOutOfRangeException(
                    nameof(type),
                    type,
                    "Not a log document."
                ),
            }
        );

    private static async Task<ChannelId?> LogChannelOf<T>(
        this ISettingsIO settings,
        GuildLogType type,
        GuildId guild
    )
        where T : class, ILogChannelDocument<T> =>
        (await settings.ReadAsync<T>(guild)).LogChannel(type);

    /// <summary>Sets or clears a guild log's channel in the document that holds it, by <paramref name="by" />.</summary>
    internal static Task SetLogChannelAsync(
        this ISettingsIO settings,
        GuildLogType type,
        GuildId guild,
        ModeratorId by,
        ChannelId? channel
    ) =>
        type.Document() switch
        {
            SettingsDocument.General => settings.SetLogChannel<GeneralConfig>(
                type,
                guild,
                by,
                channel
            ),
            SettingsDocument.Leveling => settings.SetLogChannel<LevelingConfig>(
                type,
                guild,
                by,
                channel
            ),
            SettingsDocument.MessageLog => settings.SetLogChannel<MessageLogConfig>(
                type,
                guild,
                by,
                channel
            ),
            SettingsDocument.Moderation => settings.SetLogChannel<ModerationConfig>(
                type,
                guild,
                by,
                channel
            ),
            SettingsDocument.UserLog => settings.SetLogChannel<UserLogConfig>(
                type,
                guild,
                by,
                channel
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Not a log document."),
        };

    private static async Task SetLogChannel<T>(
        this ISettingsIO settings,
        GuildLogType type,
        GuildId guild,
        ModeratorId by,
        ChannelId? channel
    )
        where T : class, ILogChannelDocument<T> =>
        (
            await settings.Update<T>(guild, by, document => document.WithLogChannel(type, channel))
        ).ShouldBeSetOrUnchanged();
}
