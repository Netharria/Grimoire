// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.SettingsCleanup;

/// <summary>The steps the channel and role cleanups share: clean a document, skip a module that's off, tell.</summary>
public static class Cleanup<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>,
    Has<Eff<RT>, IGuildLogIO>, Has<Eff<RT>, IGuildIssueIO>
{
    private static Eff<RT, Seq<RemovedSetting>> Nothing => Eff<RT, Seq<RemovedSetting>>.Pure([]);

    /// <summary>
    ///     Reads the document, usually from the cache, and writes it as the bot only when the change removes
    ///     something. What the write removed, or nothing.
    /// </summary>
    public static Eff<RT, Seq<RemovedSetting>> Clean<T>(GuildId guild, ModeratorId bot,
        Func<T, (T Document, Seq<RemovedSetting> Removed)> without)
        where T : class, ISettingsDocument<T> =>
        Settings<RT>.Read<T>(guild).Bind(current => without(current).Removed.IsEmpty
            ? Nothing
            : Settings<RT>.Update<T, Seq<RemovedSetting>>(guild, bot, document => Fin.Succ(without(document)))
                .Map(write => write.Match(saved: removed => removed, unchanged: () => Seq<RemovedSetting>())));

    /// <summary>The cleanup of a module's document while the module is on; nothing, without a read, while it's off.</summary>
    public static Eff<RT, Seq<RemovedSetting>> WhenOn(ModuleStates modules, Module module,
        Eff<RT, Seq<RemovedSetting>> clean) =>
        modules.IsEnabled(module) ? clean : Nothing;

    /// <summary>
    ///     Every document of a module that's on (General's always) without the deleted channels and roles, each written
    ///     at most once, as the bot, in the order the moderators are told about them. A document that can't name a
    ///     channel isn't read for a deleted channel, nor one that can't name a role for a deleted role.
    /// </summary>
    public static Eff<RT, Seq<RemovedSetting>> Many(GuildId guild, ModeratorId bot, ModuleStates modules,
        DeletedTargets deleted) =>
        All(
        [
            Document<GeneralConfig>(guild, bot, modules, deleted, None, Cleanup.WithoutChannel, null),
            Document<ModerationConfig>(guild, bot, modules, deleted, Module.Moderation, Cleanup.WithoutChannel,
                Cleanup.WithoutRole),
            Document<DiagnosticsIgnoreList>(guild, bot, modules, deleted, Module.Moderation, null,
                Cleanup.WithoutRole),
            Document<SpamFilterOverrides>(guild, bot, modules, deleted, Module.AntiSpam, Cleanup.WithoutChannel, null),
            Document<MessageLogConfig>(guild, bot, modules, deleted, Module.MessageLog, Cleanup.WithoutChannel, null),
            Document<MessageLogOverrides>(guild, bot, modules, deleted, Module.MessageLog, Cleanup.WithoutChannel,
                null),
            Document<UserLogConfig>(guild, bot, modules, deleted, Module.UserLog, Cleanup.WithoutChannel, null),
            Document<LevelingConfig>(guild, bot, modules, deleted, Module.Leveling, Cleanup.WithoutChannel, null),
            Document<LevelRewards>(guild, bot, modules, deleted, Module.Leveling, null, Cleanup.WithoutRole),
            Document<XpExclusions>(guild, bot, modules, deleted, Module.Leveling, Cleanup.WithoutChannel,
                Cleanup.WithoutRole)
        ]);

    /// <summary>One document's cleanup, or nothing, without a read, when it can't name what was deleted.</summary>
    private static Eff<RT, Seq<RemovedSetting>> Document<T>(GuildId guild, ModeratorId bot, ModuleStates modules,
        DeletedTargets deleted, Option<Module> module,
        Func<T, ChannelId, (T Document, Seq<RemovedSetting> Removed)>? withoutChannel,
        Func<T, RoleId, (T Document, Seq<RemovedSetting> Removed)>? withoutRole)
        where T : class, ISettingsDocument<T>
    {
        var named = new DeletedTargets(withoutChannel is null ? [] : deleted.Channels,
            withoutRole is null ? [] : deleted.Roles);
        if (named.IsEmpty)
            return Nothing;
        var clean = Clean<T>(guild, bot, document => Cleanup.Without(document, named,
            withoutChannel ?? Unchanged<T, ChannelId>, withoutRole ?? Unchanged<T, RoleId>));
        return module.Match(Some: on => WhenOn(modules, on, clean), None: () => clean);
    }

    private static (T Document, Seq<RemovedSetting> Removed) Unchanged<T, TId>(T document, TId _) => (document, []);

    /// <summary>Runs the cleanups in order, keeping the writes made before one that fails.</summary>
    public static Eff<RT, Seq<RemovedSetting>> All(Seq<Eff<RT, Seq<RemovedSetting>>> cleanups) =>
        cleanups.Fold(Nothing, (done, next) => done.Bind(removed => next.Map(more => removed + more)));

    /// <summary>
    ///     A guild issue when something must be set again, so it's recorded even when the moderation log itself went;
    ///     otherwise a plain line to the moderation log. Nothing when nothing was removed.
    /// </summary>
    public static Eff<RT, Unit> Tell(GuildId guild, Seq<RemovedSetting> removed, Func<GuildIssue> issue,
        Func<string> line) =>
        removed.IsEmpty ? Effect.Done<RT>()
        : removed.Exists(setting => setting.NeedsSettingAgain) ? GuildIssues<RT>.Report(issue())
        : GuildLogs<RT>.Post(guild, GuildLogType.Moderation, Clock<RT>.UtcNow.Map(now =>
            GuildLogMessage.Text(guild, GuildLogType.Moderation, now, line(), GrimoireColor.Purple)));
}

/// <summary>Reads the documents of a guild's modules that are on, as Check, Fix and the settings scan see them.</summary>
public static class ConfiguredSettings<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    /// <summary>The module states and General's document always; each other module's documents only while it's on.</summary>
    public static Eff<RT, (ModuleStates Modules, ConfiguredSettings Settings)> Read(GuildId guild) =>
        from modules in Settings<RT>.Read<ModuleStates>(guild)
        from general in Settings<RT>.Read<GeneralConfig>(guild)
        from moderation in When<ModerationConfig>(guild, modules)
        from ignores in When<DiagnosticsIgnoreList>(guild, modules)
        from spam in When<SpamFilterOverrides>(guild, modules)
        from messageLog in When<MessageLogConfig>(guild, modules)
        from overrides in When<MessageLogOverrides>(guild, modules)
        from userLog in When<UserLogConfig>(guild, modules)
        from leveling in When<LevelingConfig>(guild, modules)
        from rewards in When<LevelRewards>(guild, modules)
        from exclusions in When<XpExclusions>(guild, modules)
        select (modules, new ConfiguredSettings(general, moderation, ignores,
            messageLog.Bind(config => overrides.Map(channels => (config, channels))),
            userLog,
            leveling.Bind(config => rewards.Bind(roles => exclusions.Map(excluded => (config, roles, excluded)))),
            spam));

    /// <summary>The module's document when its module is on; None, without reading it, when it's off.</summary>
    private static Eff<RT, Option<T>> When<T>(GuildId guild, ModuleStates modules)
        where T : class, IModuleDocument<T> =>
        modules.IsEnabled(T.Module)
            ? Settings<RT>.Read<T>(guild).Map(Optional)
            : Eff<RT, Option<T>>.Pure(None);
}
