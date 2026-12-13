// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>One module's part of the report, rendered in one style.</summary>
/// <param name="Problems">The module's problems: its setup problems and its findings.</param>
/// <param name="Automatic">The problems <c>/Diagnostics Fix</c> can resolve.</param>
/// <param name="Kinds">Each problem's kind, for the findings counter: <c>mute_role_not_denied</c>, ….</param>
/// <param name="Summary">The section's part of the summary: no problems, or one line per kind.</param>
/// <param name="Details">The section's part of the attached report, after every summary.</param>
public sealed record DiagnosticsSection(Module Module, int Problems, int Automatic, Seq<string> Kinds, string Summary,
    string Details)
{
    /// <summary>What <c>/Diagnostics Fix</c> would do for the module, by purpose: "block muted members from posting in 7 channels".</summary>
    public Seq<string> FixChanges { get; init; }

    /// <summary>The module's own tags for the command's root span.</summary>
    public Tags Tags { get; init; } = Tags.Empty;

    /// <summary>
    ///     This section with <paramref name="more" /> added: the counts and kinds joined, the summaries one after the
    ///     other, the details too. Fix's changes and the tags stay this section's.
    /// </summary>
    [Pure]
    public DiagnosticsSection Append(DiagnosticsSection more) =>
        this with
        {
            Problems = this.Problems + more.Problems,
            Automatic = this.Automatic + more.Automatic,
            Kinds = this.Kinds + more.Kinds,
            Summary = more.Summary.Length == 0 ? this.Summary : $"{this.Summary}\n\n{more.Summary}",
            Details = this.Details + more.Details
        };
}

/// <summary>One module's section, for the embed and for the attached file.</summary>
public sealed record ModuleDiagnosis(DiagnosticsSection Embed, DiagnosticsSection File);

/// <summary>A recorded issue that still holds or can't be checked, and whether Fix's plan would clear it.</summary>
public sealed record RecentProblem(RecordedIssue Issue, IssueStatus Status, bool Automatic);

/// <summary>The guild's recorded issues checked again: those shown, and those cleared because they're fixed.</summary>
public sealed record RecentProblems(Seq<RecentProblem> Shown, Seq<RecordedIssue> Cleared)
{
    public static RecentProblems None { get; } = new([], []);
}

/// <summary>
///     What <c>/Diagnostics Check</c> found in a guild: a section per module that's on, the modules skipped, what
///     <c>/Diagnostics Fix</c> would change, and the recent problems.
/// </summary>
public sealed record Diagnosis(GuildLayout Layout, Seq<ModuleDiagnosis> Modules, Seq<Module> Skipped, FixPlan Plan)
{
    /// <summary>The recorded issues checked again.</summary>
    public RecentProblems Recent { get; init; } = RecentProblems.None;

    /// <summary>What Fix would do outside Moderation's edits: "make sure I can post the delete log in 1 channel".</summary>
    public Seq<string> RepairChanges { get; init; }

    /// <summary>The settings check, for the telemetry.</summary>
    public SettingsResult Settings { get; init; } = SettingsResult.Empty;

    /// <summary>Every problem: each section's, and each recent problem still shown, which only people can clear.</summary>
    public int Problems => this.Modules.Sum(module => module.Embed.Problems) + this.Recent.Shown.Count;

    public int Automatic => this.Modules.Sum(module => module.Embed.Automatic);

    /// <summary>The distinct channels Fix would change.</summary>
    public int FixChannels => this.Plan.Channels;
}

/// <summary>
///     What Check and Fix read of a guild: the layout, the documents of the modules that are on, what those settings
///     point at, the lookups of configured channels the layout lacks, and the recent issues.
/// </summary>
public sealed record GuildState(
    GuildLayout Layout,
    ConfiguredSettings Settings,
    Seq<SettingReference> References,
    HashMap<ChannelId, ChannelLookup> Lookups,
    Seq<RecordedIssue> Recent)
{
    /// <summary>What Moderation's part of Fix needs, while Moderation is on.</summary>
    public Option<ModerationFix> Moderation =>
        this.Settings.Moderation.Map(config => new ModerationFix(Optional(config.MuteRole),
            this.Settings.Ignores.IfNone(DiagnosticsIgnoreList.Empty)));

    /// <summary>Each logged log that's on, with the channel whose overwrites it uses: a thread's parent.</summary>
    public Seq<(GuildLogType Type, ChannelId At)> Logs =>
        this.References.Choose(reference => reference is SettingReference.Log log
            ? Some((log.Type, SettingsDiagnostics.Resolve(this.Layout, log.Channel, this.Lookups)
                .Map(channel => LogChannelRules.IsThread(channel.Type)
                    ? channel.Parent.IfNone(channel.Id)
                    : channel.Id)
                .IfNone(log.Channel)))
            : None);

    /// <summary>Each recorded issue checked again over <paramref name="layout" />.</summary>
    [Pure]
    public Seq<(RecordedIssue Issue, IssueStatus Status)> Rechecked(GuildLayout layout) =>
        this.Recent.Map(issue => (issue, IssueChecks.StillHolds(issue.Check, layout, this.Settings)));

    /// <summary>The repairs Fix makes over <paramref name="layout" />: the logs, and the issues that still hold there.</summary>
    [Pure]
    public Seq<ChannelChange> RepairChanges(GuildLayout layout) =>
        Repairs.Changes(layout, Repairs.Of(layout, this.References, this.Lookups,
            this.Rechecked(layout).Filter(entry => entry.Status is IssueStatus.Holds).Map(entry => entry.Issue)));

    /// <summary>Everything Fix would change over <paramref name="layout" />: Moderation's while it's on, and the repairs.</summary>
    [Pure]
    public FixPlan Plan(GuildLayout layout) =>
        FixPlan.Of(layout, FixChanges.Of(layout, this.Moderation, this.RepairChanges));

    /// <summary>The settings check over <paramref name="layout" />, with Fix's plan over it for the automatic findings.</summary>
    [Pure]
    public SettingsResult Check(GuildLayout layout) =>
        SettingsDiagnostics.Check(layout, Applied(layout, this.Plan(layout)), this.References, this.Lookups);

    /// <summary>
    ///     The recorded issues checked again over <paramref name="layout" />: those still holding or unknown are shown,
    ///     each automatic when Fix's plan over that layout would resolve it; the rest are cleared.
    /// </summary>
    [Pure]
    public RecentProblems Problems(GuildLayout layout)
    {
        var afterFix = Applied(layout, this.Plan(layout));
        var rechecked = this.Rechecked(layout);
        return new RecentProblems(
            rechecked.Filter(entry => entry.Status is not IssueStatus.Resolved)
                .Map(entry => new RecentProblem(entry.Issue, entry.Status,
                    entry.Status is IssueStatus.Holds
                    && IssueChecks.StillHolds(entry.Issue.Check, afterFix, this.Settings) is IssueStatus.Resolved)),
            rechecked.Filter(entry => entry.Status is IssueStatus.Resolved).Map(entry => entry.Issue));
    }

    /// <summary>The layout with the plan's edits made.</summary>
    [Pure]
    public static GuildLayout Applied(GuildLayout layout, FixPlan plan) =>
        layout.Apply(plan.Edits.Map(edit => (edit.Channel.Id, edit.Target, edit.After)));

    /// <summary>Whether the module is on. General always is.</summary>
    [Pure]
    public bool IsOn(Module module) => module switch
    {
        Module.General => true,
        Module.Moderation => this.Settings.Moderation.IsSome,
        Module.AntiSpam => this.Settings.SpamFilter.IsSome,
        Module.MessageLog => this.Settings.MessageLog.IsSome,
        Module.UserLog => this.Settings.UserLog.IsSome,
        Module.Leveling => this.Settings.Leveling.IsSome,
        _ => false
    };
}

/// <summary>
///     The diagnostics as an effect: the guild's state, then Moderation's checks while it's on, with the command's
///     progress between the steps, then the settings check, the recent issues checked again (the fixed ones
///     cleared), Fix's plan and the telemetry. <c>/Diagnostics Check</c> reports it; <c>/Diagnostics Fix</c> reads the
///     same state.
/// </summary>
public static class GuildDiagnostics<RT>
    where RT : Has<Eff<RT>, ICommandIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, ILogIO>, Has<Eff<RT>, ITelemetryIO>,
    Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IDatabaseIO>
{
    private const string Category = "Grimoire.Diagnostics";

    public static Eff<RT, Diagnosis> Report(GuildId guild) =>
        from _ in Command<RT>.Progress(DiagnosticsEmbeds.Title, DiagnosticsEmbeds.Reading)
        from state in Read(guild)
        from __ in Command<RT>.Progress(DiagnosticsEmbeds.Title,
            DiagnosticsEmbeds.Checking(state.Layout.Channels.Count, state.Layout.Roles.Count - 1))
        from result in Moderation(state)
        from ___ in Command<RT>.Progress(DiagnosticsEmbeds.Title, DiagnosticsEmbeds.Planning)
        let diagnosis = Diagnosed(state, result)
        from ____ in Resolve(guild, diagnosis.Recent.Cleared)
        from _____ in DiagnosticsTelemetry<RT>.Diagnosed(state, diagnosis)
        select diagnosis;

    /// <summary>
    ///     The guild as Check and Fix see it: the layout, the documents of the modules that are on (General's always),
    ///     what they point at, a lookup of each configured channel the layout lacks, and the recent issues. Any failure
    ///     fails the whole.
    /// </summary>
    public static Eff<RT, GuildState> Read(GuildId guild) =>
        from layout in Discord<RT>.GetLayout(guild)
        from settings in Configured(guild)
        let references = SettingReferences.Of(settings)
        from lookups in SettingsDiagnostics<RT>.Lookups(layout, references)
        from recent in RecordedIssues<RT>.Recent(guild)
        select new GuildState(layout, settings, references, lookups, recent);

    /// <summary>Deletes the cleared issues. A failed delete is logged: the reply is right either way.</summary>
    public static Eff<RT, Unit> Resolve(GuildId guild, Seq<RecordedIssue> cleared) =>
        RecordedIssues<RT>.Resolve(guild, cleared)
            .Match(Succ: _ => Fin.Succ(Option<Error>.None), Fail: error => Fin.Succ(Some(error)))
            .Bind(result => result.Match(
                Succ: failed => failed.Match(
                    Some: error => Log<RT>.Warning(Category, Boundary<RT>.ExceptionOf(error),
                        "Could not clear {Count} fixed issues for guild {GuildId}: {Reason}", cleared.Count, guild,
                        error.Message),
                    None: Effect.Done<RT>),
                Fail: Eff<RT, Unit>.Fail));

    private static Eff<RT, ConfiguredSettings> Configured(GuildId guild) =>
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
        select new ConfiguredSettings(general, moderation, ignores,
            messageLog.Bind(config => overrides.Map(channels => (config, channels))),
            userLog,
            leveling.Bind(config => rewards.Bind(roles => exclusions.Map(excluded => (config, roles, excluded)))),
            spam);

    /// <summary>The module's document when its module is on; None, without reading it, when it's off.</summary>
    private static Eff<RT, Option<T>> When<T>(GuildId guild, ModuleStates modules)
        where T : class, IModuleDocument<T> =>
        modules.IsEnabled(T.Module)
            ? Settings<RT>.Read<T>(guild).Map(Optional)
            : Eff<RT, Option<T>>.Pure(None);

    private static Eff<RT, Option<DiagnosticsResult>> Moderation(GuildState state) =>
        state.Moderation.Match(
            Some: on => ModerationDiagnostics<RT>.Check(state.Layout, on.MuteRole, on.Ignores, DiagnosticsEmbeds.Title)
                .Map(Some),
            None: () => Eff<RT, Option<DiagnosticsResult>>.Pure(None));

    /// <summary>The sections, in the report's order, from the state, Moderation's result and Fix's plan.</summary>
    [Pure]
    public static Diagnosis Diagnosed(GuildState state, Option<DiagnosticsResult> moderation)
    {
        var layout = state.Layout;
        var plan = state.Plan(layout);
        var settings = state.Check(layout);
        var recent = state.Problems(layout);
        var sections = DiagnosticsEmbeds.Order.Filter(state.IsOn).Bind(module => module is Module.Moderation
            ? moderation.Map(result => SettingsDiagnosticsEmbeds.WithModeration(
                ModerationDiagnosticsEmbeds.Module(layout, result, plan), state, settings)).ToSeq()
            : Seq(SettingsDiagnosticsEmbeds.Module(module, state, settings)));
        return new Diagnosis(layout, sections, DiagnosticsEmbeds.Order.Filter(module => !state.IsOn(module)), plan)
        {
            Recent = recent,
            RepairChanges = FixEmbeds.Repaired(state.Logs, plan.ChannelIdsFor(FixPurpose.LogChannel),
                plan.ChannelsFor(FixPurpose.RefusedPermission), "make sure I can post", "give myself"),
            Settings = settings
        };
    }
}
