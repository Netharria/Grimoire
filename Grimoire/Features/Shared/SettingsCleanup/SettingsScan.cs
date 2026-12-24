// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Workers;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.SettingsCleanup;

/// <summary>
///     The settings scan's worker. Every hour, once the guild download has finished, it scans up to 25 of the bot's
///     guilds that haven't been scanned in a week, the longest ago first, each as its own item.
/// </summary>
internal sealed class SettingsScanService(GrimoireEnv env)
    : EffectBackgroundService(env, TimeSpan.FromHours(1))
{
    protected override Eff<GrimoireRuntime, Unit> Tick() =>
        from downloaded in Discord<GrimoireRuntime>.GuildsDownloaded
        from _ in Effect.When(downloaded, this.ScanDue())
        select unit;

    /// <summary>How long a scan holds before the guild is due again.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromDays(7);

    private Eff<GrimoireRuntime, Unit> ScanDue() =>
        from joined in Discord<GrimoireRuntime>.JoinedGuilds
        from now in Clock<GrimoireRuntime>.UtcNow
        from due in Db<GrimoireRuntime>.Query<SettingsScanSql.DueGuild>(
            SettingsScanSql.Due(joined, now - Every, Limit)
        )
        from _ in this.ScanEach(due.Map(row => row.GuildId))
        select unit;

    /// <summary>The most guilds one tick scans.</summary>
    public const int Limit = 25;

    private Eff<GrimoireRuntime, Unit> ScanEach(Seq<GuildId> guilds) =>
        guilds.Fold(Effect.Done<GrimoireRuntime>(), (done, guild) =>
            done.Bind(_ =>
                this.Items.Item(
                    $"settings scan {guild.Value}",
                    SettingsScan<GrimoireRuntime>.Run(guild)
                )
            )
        );
}

/// <summary>
///     One guild's scan. It looks up each channel and role the settings of its modules that are on name and the guild
///     doesn't hold, and removes only what Discord answers is deleted, written by the bot, after Discord itself, past
///     the cache, confirms the bot is in the guild. A guild that can't be read, a lookup that says the guild is out of
///     reach, or an unconfirmed membership changes nothing. The guild's scan is recorded only once it finished.
/// </summary>
public static class SettingsScan<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IGuildIssueIO>
{
    public static Eff<RT, Unit> Run(GuildId guild) =>
        from layout in Effect.OrNone(Discord<RT>.GetLayout(guild))
        from outcome in Scanned(guild, layout)
        from _ in SettingsCleanupTelemetry<RT>.Scanned(outcome)
        select unit;

    private static Eff<RT, ScanOutcome> Scanned(GuildId guild, Option<GuildLayout> layout) =>
        layout.Match(
            found => Scan(guild, found),
            () => Eff<RT, ScanOutcome>.Pure(ScanOutcome.GuildGone)
        );

    private static Eff<RT, ScanOutcome> Scan(GuildId guild, GuildLayout layout) =>
        from configured in ConfiguredSettings<RT>.Read(guild)
        let missing = ScanPlan.Of(layout, configured.Settings)
        from answers in Ask(guild, missing)
        from _ in SettingsCleanupTelemetry<RT>.Asked(missing.Count, answers)
        from outcome in Answered(
            guild,
            new ModeratorId(layout.Bot.User.Id.Value),
            configured.Modules,
            answers
        )
        select outcome;

    /// <summary>
    ///     Each target's answer, one at a time. None as soon as one says the guild is out of reach: nothing more is
    ///     asked, and nothing is removed.
    /// </summary>
    private static Eff<RT, Option<Seq<(SettingTarget, TargetExistence)>>> Ask(
        GuildId guild,
        Seq<SettingTarget> targets
    ) =>
        targets.Fold(NoAnswers, (asked, target) =>
            asked.Bind(soFar =>
                soFar.Match(
                    None: () => Eff<RT, Option<Seq<(SettingTarget, TargetExistence)>>>.Pure(None),
                    Some: answers => AskNext(guild, target, answers)
                )
            )
        );

    /// <summary>One more target's answer, or None when it says the guild is out of reach.</summary>
    private static Eff<RT, Option<Seq<(SettingTarget, TargetExistence)>>> AskNext(
        GuildId guild,
        SettingTarget target,
        Seq<(SettingTarget, TargetExistence)> answers
    ) =>
        Discord<RT>
            .Existence(guild, target)
            .Bind(answer =>
                SettingsCleanupTelemetry<RT>
                    .Existence(target, answer)
                    .Map(_ =>
                        answer is TargetExistence.GuildUnreachable
                            ? Option<Seq<(SettingTarget, TargetExistence)>>.None
                            : Some(answers.Add((target, answer)))
                    )
            );

    private static Eff<RT, Option<Seq<(SettingTarget, TargetExistence)>>> NoAnswers =>
        Eff<RT, Option<Seq<(SettingTarget, TargetExistence)>>>.Pure(
            Some(Seq<(SettingTarget, TargetExistence)>())
        );

    private static Eff<RT, ScanOutcome> Answered(
        GuildId guild,
        ModeratorId bot,
        ModuleStates modules,
        Option<Seq<(SettingTarget, TargetExistence)>> answers
    ) =>
        answers.Match(
            None: () => Eff<RT, ScanOutcome>.Pure(ScanOutcome.GuildUnreachable),
            Some: found => Remove(guild, bot, modules, ScanPlan.Deleted(found))
        );

    private static Eff<RT, ScanOutcome> Remove(
        GuildId guild,
        ModeratorId bot,
        ModuleStates modules,
        DeletedTargets deleted
    ) =>
        deleted.IsEmpty
            ? Recorded(guild, ScanOutcome.Clean)
            : Discord<RT>
                .ConfirmJoined(guild)
                .Bind(joined =>
                    joined
                        ? Cleaned(guild, bot, modules, deleted)
                        : Eff<RT, ScanOutcome>.Pure(ScanOutcome.NotJoined)
                );

    private static Eff<RT, ScanOutcome> Recorded(GuildId guild, ScanOutcome outcome) =>
        from now in Clock<RT>.UtcNow
        from _ in Db<RT>.Execute(SettingsScanSql.Record(guild, now))
        select outcome;

    private static Eff<RT, ScanOutcome> Cleaned(
        GuildId guild,
        ModeratorId bot,
        ModuleStates modules,
        DeletedTargets deleted
    ) =>
        from removed in Cleanup<RT>.Many(guild, bot, modules, deleted)
        from _ in SettingsCleanupTelemetry<RT>.Removed(removed, CleanupTrigger.Scan)
        from __ in Cleanup<RT>.Tell(
            guild,
            removed,
            () => SettingsScan.ScanIssue(guild, removed),
            () => SettingsScan.ScanLine(removed)
        )
        from outcome in Recorded(guild, removed.IsEmpty ? ScanOutcome.Clean : ScanOutcome.Removed)
        select outcome;
}

/// <summary>How one guild's scan ended.</summary>
public enum ScanOutcome
{
    /// <summary>Nothing the settings name was confirmed deleted.</summary>
    Clean,

    /// <summary>Settings naming deleted channels or roles were removed.</summary>
    Removed,

    /// <summary>The guild couldn't be read: the bot was removed from it.</summary>
    GuildGone,

    /// <summary>A lookup answered that the guild is unknown or out of reach.</summary>
    GuildUnreachable,

    /// <summary>Discord didn't confirm the bot is in the guild, so nothing was written.</summary>
    NotJoined,
}

/// <summary>What a scan looks up, and what it removes. Pure.</summary>
public static class ScanPlan
{
    /// <summary>
    ///     The distinct channels and roles the settings name that the layout doesn't hold, channels first, each in the
    ///     order the settings list them, the mute role last among the roles. A channel missing from the layout is looked
    ///     up, never taken as deleted.
    /// </summary>
    [Pure]
    public static Seq<SettingTarget> Of(GuildLayout layout, ConfiguredSettings settings)
    {
        var named =
            SettingReferences.Of(settings).Map(TargetOf)
            + settings
                .Moderation.Bind(config => Optional(config.MuteRole))
                .Map(role => new SettingTarget.Role(role).As())
                .ToSeq();
        var missing = named.Filter(target => !Holds(layout, target)).Distinct();
        return missing.Filter(target => target is SettingTarget.Channel)
            + missing.Filter(target => target is SettingTarget.Role);
    }

    /// <summary>Only what Discord answered <c>Deleted</c> for.</summary>
    [Pure]
    public static DeletedTargets Deleted(
        Seq<(SettingTarget Target, TargetExistence Answer)> answers
    )
    {
        var deleted = answers
            .Filter(answer => answer.Answer is TargetExistence.Deleted)
            .Map(answer => answer.Target);
        return new DeletedTargets(
            deleted.Choose(target =>
                target is SettingTarget.Channel channel ? Some(channel.Id) : None
            ),
            deleted.Choose(target => target is SettingTarget.Role role ? Some(role.Id) : None)
        );
    }

    private static SettingTarget TargetOf(SettingReference reference) =>
        reference switch
        {
            SettingReference.Log log => new SettingTarget.Channel(log.Channel),
            SettingReference.UserCommandChannel commands => new SettingTarget.Channel(
                commands.Channel
            ),
            SettingReference.Reward reward => new SettingTarget.Role(reward.Role),
            SettingReference.Entry { Target: EntryTarget.Channel channel } =>
                new SettingTarget.Channel(channel.Id),
            SettingReference.Entry { Target: EntryTarget.Role role } => new SettingTarget.Role(
                role.Id
            ),
        };

    private static bool Holds(GuildLayout layout, SettingTarget target) =>
        target switch
        {
            SettingTarget.Channel channel => layout.Channel(channel.Id).IsSome,
            SettingTarget.Role role => layout.Roles.Exists(held => held.Id == role.Id),
        };
}

public static class SettingsScan
{
    /// <summary>"2 XP exclusions", "1 role ignored by the diagnostics".</summary>
    private static string Counted(SettingsCollection collection, int count) =>
        collection switch
        {
            SettingsCollection.MessageLogOverrides =>
                $"{count} message log {Plural("override", count)}",
            SettingsCollection.SpamFilterOverrides =>
                $"{count} spam filter {Plural("override", count)}",
            SettingsCollection.XpExclusions => $"{count} XP {Plural("exclusion", count)}",
            SettingsCollection.DiagnosticsIgnores =>
                $"{count} {Plural("role", count)} ignored by the diagnostics",
            _ => throw new ArgumentOutOfRangeException(nameof(collection), collection, null),
        };

    private static readonly Seq<SettingsCollection> _entryOrder =
    [
        SettingsCollection.MessageLogOverrides,
        SettingsCollection.SpamFilterOverrides,
        SettingsCollection.XpExclusions,
        SettingsCollection.DiagnosticsIgnores,
    ];

    private static string Plural(string noun, int count) => count == 1 ? noun : $"{noun}s";

    /// <summary>The guild issue for what a scan removed that must be set again.</summary>
    [Pure]
    public static GuildIssue ScanIssue(GuildId guild, Seq<RemovedSetting> removed) =>
        GuildIssueCatalog.SettingsRemovedByScan(
            guild,
            ScanLine(removed),
            SettingsCleanupEmbeds.Fix(removed),
            removed
        );

    /// <summary>
    ///     What a scan removed: "Some channels and roles my settings named were deleted while I was offline or their
    ///     module was off, so I …", the logs turned off, the settings cleared, then the rewards by level and the entries
    ///     counted.
    /// </summary>
    [Pure]
    public static string ScanLine(Seq<RemovedSetting> removed)
    {
        var logs = removed.Choose(setting =>
            setting is RemovedSetting.Log log ? Some(log.Type) : None
        );
        var levels = toSeq(
            removed
                .Choose(setting =>
                    setting is RemovedSetting.Reward found ? Some(found.Level) : None
                )
                .Distinct()
                .OrderBy(level => level)
        );
        var entries = removed.Choose(setting =>
            setting is RemovedSetting.Entry entry ? Some(entry.Collection) : None
        );
        Seq<string> gone =
        [
            .. levels.IsEmpty
                ? Seq<string>()
                :
                [
                    $"the {SettingsCleanupEmbeds.And(levels.Map(level => $"level {level}"))} {(levels.Count == 1 ? "reward" : "rewards")}",
                ],
            .. _entryOrder.Choose(collection =>
                entries.Count(entry => entry == collection) is var count and > 0
                    ? Some(Counted(collection, count))
                    : None
            ),
        ];
        Seq<string> actions =
        [
            .. logs.IsEmpty
                ? Seq<string>()
                : [$"turned off {SettingsCleanupEmbeds.And(logs.Map(LogNames.Of))}"],
            .. removed.Exists(setting => setting is RemovedSetting.UserCommandChannel)
                ? Seq("cleared the user command channel")
                : [],
            .. removed.Exists(setting => setting is RemovedSetting.MuteRole)
                ? Seq("cleared the mute role")
                : [],
            .. gone.IsEmpty ? Seq<string>() : [$"removed {SettingsCleanupEmbeds.And(gone)}"],
        ];
        return "Some channels and roles my settings named were deleted while I was offline or their module was off, "
            + $"so I {SettingsCleanupEmbeds.Clauses(actions)}.";
    }
}
