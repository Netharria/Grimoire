// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.SettingsCleanup;

/// <summary>The steps the channel and role cleanups share: clean a document, skip a module that's off, tell.</summary>
public static class Cleanup<RT>
    where RT : Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IGuildIssueIO>
{
    /// <summary>
    ///     Reads the document, usually from the cache, and writes it as the bot only when the change removes
    ///     something. What the write removed, or nothing.
    /// </summary>
    public static Eff<RT, Seq<RemovedSetting>> Clean<T>(
        GuildId guild,
        ModeratorId bot,
        Func<T, (T Document, Seq<RemovedSetting> Removed)> without
    )
        where T : class, ISettingsDocument<T> =>
        Settings<RT>
            .Read<T>(guild)
            .Bind(current =>
                without(current).Removed.IsEmpty
                    ? Nothing
                    : Settings<RT>
                        .Update<T, Seq<RemovedSetting>>(guild, bot, document =>
                            Fin.Succ(without(document))
                        )
                        .Map(write => write.Match(removed => removed, () => Seq<RemovedSetting>()))
            );

    private static Eff<RT, Seq<RemovedSetting>> Nothing => Eff<RT, Seq<RemovedSetting>>.Pure([]);

    /// <summary>The cleanup of a module's document while the module is on; nothing, without a read, while it's off.</summary>
    public static Eff<RT, Seq<RemovedSetting>> WhenOn(
        ModuleStates modules,
        Module module,
        Eff<RT, Seq<RemovedSetting>> clean
    ) => modules.IsEnabled(module) ? clean : Nothing;

    /// <summary>
    ///     Every document of a module that's on (General's always) without the deleted channels and roles, each written
    ///     at most once, as the bot, in the order the moderators are told about them. A document that can't name a
    ///     channel isn't read for a deleted channel, nor one that can't name a role for a deleted role.
    /// </summary>
    public static Eff<RT, Seq<RemovedSetting>> Many(
        GuildId guild,
        ModeratorId bot,
        ModuleStates modules,
        DeletedTargets deleted
    ) =>
        All([
            Document<GeneralConfig>(
                guild,
                bot,
                modules,
                deleted,
                None,
                Cleanup.WithoutChannel,
                null
            ),
            Document<ModerationConfig>(
                guild,
                bot,
                modules,
                deleted,
                Module.Moderation,
                Cleanup.WithoutChannel,
                Cleanup.WithoutRole
            ),
            Document<DiagnosticsIgnoreList>(
                guild,
                bot,
                modules,
                deleted,
                Module.Moderation,
                null,
                Cleanup.WithoutRole
            ),
            Document<SpamFilterOverrides>(
                guild,
                bot,
                modules,
                deleted,
                Module.AntiSpam,
                Cleanup.WithoutChannel,
                null
            ),
            Document<MessageLogConfig>(
                guild,
                bot,
                modules,
                deleted,
                Module.MessageLog,
                Cleanup.WithoutChannel,
                null
            ),
            Document<MessageLogOverrides>(
                guild,
                bot,
                modules,
                deleted,
                Module.MessageLog,
                Cleanup.WithoutChannel,
                null
            ),
            Document<UserLogConfig>(
                guild,
                bot,
                modules,
                deleted,
                Module.UserLog,
                Cleanup.WithoutChannel,
                null
            ),
            Document<LevelingConfig>(
                guild,
                bot,
                modules,
                deleted,
                Module.Leveling,
                Cleanup.WithoutChannel,
                null
            ),
            Document<LevelRewards>(
                guild,
                bot,
                modules,
                deleted,
                Module.Leveling,
                null,
                Cleanup.WithoutRole
            ),
            Document<XpExclusions>(
                guild,
                bot,
                modules,
                deleted,
                Module.Leveling,
                Cleanup.WithoutChannel,
                Cleanup.WithoutRole
            ),
        ]);

    /// <summary>One document's cleanup, or nothing, without a read, when it can't name what was deleted.</summary>
    private static Eff<RT, Seq<RemovedSetting>> Document<T>(
        GuildId guild,
        ModeratorId bot,
        ModuleStates modules,
        DeletedTargets deleted,
        Option<Module> module,
        Func<T, ChannelId, (T Document, Seq<RemovedSetting> Removed)>? withoutChannel,
        Func<T, RoleId, (T Document, Seq<RemovedSetting> Removed)>? withoutRole
    )
        where T : class, ISettingsDocument<T>
    {
        var named = new DeletedTargets(
            withoutChannel is null ? [] : deleted.Channels,
            withoutRole is null ? [] : deleted.Roles
        );
        if (named.IsEmpty)
            return Nothing;
        var clean = Clean<T>(guild, bot, document =>
            Cleanup.Without(document, named, withoutChannel ?? Unchanged, withoutRole ?? Unchanged)
        );
        return module.Match(on => WhenOn(modules, on, clean), () => clean);
    }

    /// <summary>Runs the cleanups in order, keeping the writes made before one that fails.</summary>
    public static Eff<RT, Seq<RemovedSetting>> All(Seq<Eff<RT, Seq<RemovedSetting>>> cleanups) =>
        cleanups.Fold(Nothing, (done, next) =>
            done.Bind(removed => next.Map(more => removed + more))
        );

    private static (T Document, Seq<RemovedSetting> Removed) Unchanged<T, TId>(T document, TId _) =>
        (document, []);

    /// <summary>
    ///     A guild issue when something must be set again; otherwise a plain line to the moderation log. Nothing when nothing
    ///     was removed.
    /// </summary>
    public static Eff<RT, Unit> Tell(
        GuildId guild,
        Seq<RemovedSetting> removed,
        Func<GuildIssue> issue,
        Func<string> line
    ) =>
        removed.IsEmpty ? Effect.Done<RT>()
        : removed.Exists(setting => setting.NeedsSettingAgain) ? GuildIssues<RT>.Report(issue())
        : GuildLogs<RT>.Post(
            guild,
            GuildLogType.Moderation,
            Clock<RT>.UtcNow.Map(now =>
                GuildLogMessage.Text(
                    guild,
                    GuildLogType.Moderation,
                    now,
                    line(),
                    GrimoireColor.Purple
                )
            )
        );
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
    public static (T Document, Seq<RemovedSetting> Removed) Without<T>(
        T document,
        DeletedTargets deleted,
        Func<T, ChannelId, (T Document, Seq<RemovedSetting> Removed)> withoutChannel,
        Func<T, RoleId, (T Document, Seq<RemovedSetting> Removed)> withoutRole
    )
    {
        var afterChannels = deleted.Channels.Fold(
            (Document: document, Removed: Seq<RemovedSetting>()),
            (state, channel) => Joined(state.Removed, withoutChannel(state.Document, channel))
        );
        return deleted.Roles.Fold(afterChannels, (state, role) =>
            Joined(state.Removed, withoutRole(state.Document, role))
        );
    }

    [Pure]
    public static (GeneralConfig Document, Seq<RemovedSetting> Removed) WithoutChannel(
        GeneralConfig document,
        ChannelId channel
    )
    {
        var (withoutLogs, logs) = WithoutLogs(document, channel);
        return withoutLogs.UserCommandChannel == channel
            ? (
                withoutLogs with
                {
                    UserCommandChannel = null,
                },
                logs.Add(new RemovedSetting.UserCommandChannel())
            )
            : (withoutLogs, logs);
    }

    [Pure]
    public static (ModerationConfig Document, Seq<RemovedSetting> Removed) WithoutChannel(
        ModerationConfig document,
        ChannelId channel
    ) => WithoutLogs(document, channel);

    private static (T Document, Seq<RemovedSetting> Removed) WithoutLogs<T>(
        T document,
        ChannelId channel
    )
        where T : class, ILogChannelDocument<T> =>
        SettingReferences
            .LogTypes<T>()
            .Filter(type => document.LogChannel(type) == channel)
            .Fold((Document: document, Removed: Seq<RemovedSetting>()), (state, type) =>
                (
                    state.Document.WithLogChannel(type, null),
                    state.Removed.Add(new RemovedSetting.Log(type))
                )
            );

    [Pure]
    public static (MessageLogConfig Document, Seq<RemovedSetting> Removed) WithoutChannel(
        MessageLogConfig document,
        ChannelId channel
    ) => WithoutLogs(document, channel);

    [Pure]
    public static (UserLogConfig Document, Seq<RemovedSetting> Removed) WithoutChannel(
        UserLogConfig document,
        ChannelId channel
    ) => WithoutLogs(document, channel);

    [Pure]
    public static (LevelingConfig Document, Seq<RemovedSetting> Removed) WithoutChannel(
        LevelingConfig document,
        ChannelId channel
    ) => WithoutLogs(document, channel);

    [Pure]
    public static (MessageLogOverrides Document, Seq<RemovedSetting> Removed) WithoutChannel(
        MessageLogOverrides document,
        ChannelId channel
    ) =>
        document.For(channel).IsSome
            ? (
                document.With(channel, None),
                [new RemovedSetting.Entry(SettingsCollection.MessageLogOverrides)]
            )
            : (document, []);

    [Pure]
    public static (SpamFilterOverrides Document, Seq<RemovedSetting> Removed) WithoutChannel(
        SpamFilterOverrides document,
        ChannelId channel
    ) =>
        document.For(channel).IsSome
            ? (
                document.With(channel, None),
                [new RemovedSetting.Entry(SettingsCollection.SpamFilterOverrides)]
            )
            : (document, []);

    [Pure]
    public static (XpExclusions Document, Seq<RemovedSetting> Removed) WithoutChannel(
        XpExclusions document,
        ChannelId channel
    ) =>
        document.For(channel).IsSome
            ? (
                document.With(channel, None),
                [new RemovedSetting.Entry(SettingsCollection.XpExclusions)]
            )
            : (document, []);

    [Pure]
    public static (DiagnosticsIgnoreList Document, Seq<RemovedSetting> Removed) WithoutRole(
        DiagnosticsIgnoreList document,
        RoleId role
    )
    {
        var (without, removed) = document.Remove([new DiagnosticsTarget.Role(role)]);
        return (
            without,
            toSeq(removed)
                .Map(
                    RemovedSetting (_) =>
                        new RemovedSetting.Entry(SettingsCollection.DiagnosticsIgnores)
                )
        );
    }

    [Pure]
    public static (ModerationConfig Document, Seq<RemovedSetting> Removed) WithoutRole(
        ModerationConfig document,
        RoleId role
    ) =>
        document.MuteRole == role
            ? (document with { MuteRole = null }, [new RemovedSetting.MuteRole()])
            : (document, []);

    [Pure]
    public static (LevelRewards Document, Seq<RemovedSetting> Removed) WithoutRole(
        LevelRewards document,
        RoleId role
    ) =>
        document
            .Roles.Find(role)
            .Match(
                reward =>
                    (
                        document.Remove([role]).Document,
                        Seq<RemovedSetting>(new RemovedSetting.Reward(reward.Level.Value))
                    ),
                () => (document, Seq<RemovedSetting>())
            );

    private static (XpExclusions Document, Seq<RemovedSetting> Removed) Without(
        XpExclusions document,
        XpTarget target
    )
    {
        var (without, removed) = document.Remove([target]);
        return (
            without,
            toSeq(removed)
                .Map(
                    RemovedSetting (_) => new RemovedSetting.Entry(SettingsCollection.XpExclusions)
                )
        );
    }

    [Pure]
    public static (XpExclusions Document, Seq<RemovedSetting> Removed) WithoutRole(
        XpExclusions document,
        RoleId role
    ) => Without(document, new XpTarget.Role(role));

    private static (T Document, Seq<RemovedSetting> Removed) Joined<T>(
        Seq<RemovedSetting> before,
        (T Document, Seq<RemovedSetting> Removed) step
    ) => (step.Document, before + step.Removed);
}

/// <summary>A setting taken off because what it named was deleted. Wording is the renderer's.</summary>
public closed record RemovedSetting
{
    /// <summary>Whether the moderators must set something again: a log, the user command channel, the mute role.</summary>
    public bool NeedsSettingAgain => this is Log or UserCommandChannel or MuteRole;

    public sealed record Log(GuildLogType Type) : RemovedSetting;

    public sealed record UserCommandChannel : RemovedSetting;

    public sealed record MuteRole : RemovedSetting;

    public sealed record Reward(int Level) : RemovedSetting;

    public sealed record Entry(SettingsCollection Collection) : RemovedSetting;
}

/// <summary>Channels and roles confirmed deleted, whose settings are to be removed.</summary>
public sealed record DeletedTargets(Seq<ChannelId> Channels, Seq<RoleId> Roles)
{
    public bool IsEmpty => Channels.IsEmpty && Roles.IsEmpty;

    public static DeletedTargets Channel(ChannelId channel) => new([channel], []);

    public static DeletedTargets Role(RoleId role) => new([], [role]);
}
