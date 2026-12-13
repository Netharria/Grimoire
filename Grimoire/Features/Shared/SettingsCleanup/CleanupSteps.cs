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
