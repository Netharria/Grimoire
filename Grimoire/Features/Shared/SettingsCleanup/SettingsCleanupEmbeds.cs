// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Features.Shared.GuildIssues;
using LanguageExt;

namespace Grimoire.Features.Shared.SettingsCleanup;

/// <summary>
///     What the moderators are told after a cleanup: a guild issue when something must be set again, otherwise a
///     plain line for the moderation log. Pure.
/// </summary>
public static class SettingsCleanupEmbeds
{
    private static readonly Seq<SettingsCollection> EntryOrder =
    [
        SettingsCollection.MessageLogOverrides, SettingsCollection.SpamFilterOverrides,
        SettingsCollection.XpExclusions, SettingsCollection.DiagnosticsIgnores
    ];

    /// <summary>The guild issue for a deleted channel or thread.</summary>
    [Pure]
    public static GuildIssue Issue(DeletedChannel deleted, Seq<RemovedSetting> removed) =>
        GuildIssueCatalog.SettingsRemoved(deleted.Guild, deleted.Channel.Value, Line(deleted, removed),
            Fix(removed), removed);

    /// <summary>The guild issue for a deleted role.</summary>
    [Pure]
    public static GuildIssue Issue(DeletedRole deleted, Seq<RemovedSetting> removed) =>
        GuildIssueCatalog.SettingsRemoved(deleted.Guild, deleted.Role.Value, Line(deleted, removed), Fix(removed),
            removed);

    /// <summary>What the deletion removed, describing the channel or thread by what it was set up as.</summary>
    [Pure]
    public static string Line(DeletedChannel deleted, Seq<RemovedSetting> removed) =>
        Sentence(deleted.Thread ? "thread" : "channel", deleted.Name.Map(name => $"#{name}"), removed);

    /// <summary>What the deletion removed, describing the role by what it was set up as.</summary>
    [Pure]
    public static string Line(DeletedRole deleted, Seq<RemovedSetting> removed) =>
        Sentence("role", deleted.Name.Map(name => $"@{name}"), removed);

    /// <summary>
    ///     "{subject} was deleted, so I …". The subject is what the channel or role was set up as, the setting that
    ///     matters most first (the mute role, then the logs, the user command channel, a reward, the entries), with its
    ///     name in parentheses when known. Then what each removal did, grouped, with the diagnostics ignore list last as
    ///     its own clause.
    /// </summary>
    [Pure]
    public static string Sentence(string noun, Option<string> name, Seq<RemovedSetting> removed)
    {
        var named = name.Map(shown => $" ({shown})").IfNone(string.Empty);
        var logs = removed.Choose(setting => setting is RemovedSetting.Log log ? Some(log.Type) : None);
        var commands = removed.Exists(setting => setting is RemovedSetting.UserCommandChannel);
        var mute = removed.Exists(setting => setting is RemovedSetting.MuteRole);
        var reward = removed.Choose(setting => setting is RemovedSetting.Reward found ? Some(found.Level) : None)
            .Head;
        var entries = removed.Choose(setting => setting is RemovedSetting.Entry entry ? Some(entry.Collection) : None);
        var ignored = entries.Exists(collection => collection is SettingsCollection.DiagnosticsIgnores);

        var subject = mute ? $"The mute role{named}"
            : logs.Count == 1 ? $"The {LogNames.Bare(logs[0])} {noun}{named}"
            : logs.Count > 1 ? $"The {noun} for {And(logs.Map(LogNames.Of))}{named}"
            : commands ? $"The user command {noun}{named}"
            : reward.Match(level => $"The reward role for level {level}{named}",
                () => $"A {noun} {And(entries.Map(Descriptor))}{named}");

        if (removed is [RemovedSetting.MuteRole])
            return $"{subject} was deleted, so there's no mute role now.";
        if (mute || !logs.IsEmpty || commands || reward.IsSome)
        {
            var subjectIsCommands = commands && !mute && logs.IsEmpty;
            var subjectIsReward = reward.IsSome && !mute && logs.IsEmpty && !commands;
            Seq<string> gone =
            [
                .. reward.Map(level => subjectIsReward ? "the reward" : $"the level {level} reward").ToSeq(),
                .. entries.Choose(Removal)
            ];
            Seq<string> actions =
            [
                .. logs.IsEmpty ? Seq<string>() : [$"turned off {And(logs.Map(LogNames.Of))}"],
                .. commands ? Seq(subjectIsCommands ? "cleared that setting" : "cleared the user command channel") : [],
                .. mute ? Seq("cleared the mute role") : [],
                .. gone.IsEmpty ? Seq<string>() : [$"removed {And(gone)}"]
            ];
            return ignored
                ? $"{subject} was deleted, so I {Clauses(actions)}, and it's no longer ignored by the diagnostics."
                : $"{subject} was deleted, so I {Clauses(actions)}.";
        }

        if (entries.Count == 1)
            return $"{subject} was deleted, so I removed {Short(entries[0])}.";
        var removals = entries.Choose(Removal);
        return ignored
            ? $"{subject} was deleted, so I removed {And(removals)}, and it's no longer ignored by the diagnostics."
            : $"{subject} was deleted, so I removed {And(removals)}.";
    }

    /// <summary>The guild issue for what a scan removed that must be set again.</summary>
    [Pure]
    public static GuildIssue ScanIssue(GuildId guild, Seq<RemovedSetting> removed) =>
        GuildIssueCatalog.SettingsRemovedByScan(guild, ScanLine(removed), Fix(removed), removed);

    /// <summary>
    ///     What a scan removed: "Some channels and roles my settings named were deleted while I was offline or their
    ///     module was off, so I …", the logs turned off, the settings cleared, then the rewards by level and the entries
    ///     counted.
    /// </summary>
    [Pure]
    public static string ScanLine(Seq<RemovedSetting> removed)
    {
        var logs = removed.Choose(setting => setting is RemovedSetting.Log log ? Some(log.Type) : None);
        var levels = toSeq(removed.Choose(setting => setting is RemovedSetting.Reward found ? Some(found.Level) : None)
            .Distinct().OrderBy(level => level));
        var entries = removed.Choose(setting => setting is RemovedSetting.Entry entry ? Some(entry.Collection) : None);
        Seq<string> gone =
        [
            .. levels.IsEmpty
                ? Seq<string>()
                : [$"the {And(levels.Map(level => $"level {level}"))} {(levels.Count == 1 ? "reward" : "rewards")}"],
            .. EntryOrder.Choose(collection => entries.Count(entry => entry == collection) is var count and > 0
                ? Some(Counted(collection, count))
                : None)
        ];
        Seq<string> actions =
        [
            .. logs.IsEmpty ? Seq<string>() : [$"turned off {And(logs.Map(LogNames.Of))}"],
            .. removed.Exists(setting => setting is RemovedSetting.UserCommandChannel)
                ? Seq("cleared the user command channel")
                : [],
            .. removed.Exists(setting => setting is RemovedSetting.MuteRole) ? Seq("cleared the mute role") : [],
            .. gone.IsEmpty ? Seq<string>() : [$"removed {And(gone)}"]
        ];
        return "Some channels and roles my settings named were deleted while I was offline or their module was off, "
               + $"so I {Clauses(actions)}.";
    }

    /// <summary>"2 XP exclusions", "1 role ignored by the diagnostics".</summary>
    private static string Counted(SettingsCollection collection, int count) => collection switch
    {
        SettingsCollection.MessageLogOverrides => $"{count} message log {Plural("override", count)}",
        SettingsCollection.SpamFilterOverrides => $"{count} spam filter {Plural("override", count)}",
        SettingsCollection.XpExclusions => $"{count} XP {Plural("exclusion", count)}",
        SettingsCollection.DiagnosticsIgnores => $"{count} {Plural("role", count)} ignored by the diagnostics",
        _ => throw new ArgumentOutOfRangeException(nameof(collection), collection, null)
    };

    private static string Plural(string noun, int count) => count == 1 ? noun : $"{noun}s";

    /// <summary>What to set again, by the commands that set it.</summary>
    [Pure]
    public static string Fix(Seq<RemovedSetting> removed)
    {
        var commands = removed.Choose(setting => setting switch
        {
            RemovedSetting.Log log => Some(LogNames.CommandFor(log.Type)),
            RemovedSetting.UserCommandChannel => Some(LogNames.UserCommandChannelCommand),
            RemovedSetting.MuteRole or RemovedSetting.Reward or RemovedSetting.Entry => Option<string>.None
        }).Distinct();
        Seq<string> fixes =
        [
            .. commands.IsEmpty ? Seq<string>() : [$"Choose another channel with {And(commands.Map(Code))}."],
            .. removed.Exists(setting => setting is RemovedSetting.MuteRole)
                ? Seq("Run `/Mutes Create` to make a mute role, or `/Mutes Set` to choose one.")
                : []
        ];
        return string.Join(' ', fixes);
    }

    /// <summary>An entry as part of the subject: "A channel with a spam filter override".</summary>
    private static string Descriptor(SettingsCollection collection) => collection switch
    {
        SettingsCollection.MessageLogOverrides => "with a message log override",
        SettingsCollection.SpamFilterOverrides => "with a spam filter override",
        SettingsCollection.XpExclusions => "excluded from XP",
        SettingsCollection.DiagnosticsIgnores => "ignored by the diagnostics",
        _ => throw new ArgumentOutOfRangeException(nameof(collection), collection, null)
    };

    /// <summary>The one entry the subject already described.</summary>
    private static string Short(SettingsCollection collection) => collection switch
    {
        SettingsCollection.MessageLogOverrides or SettingsCollection.SpamFilterOverrides => "the override",
        SettingsCollection.XpExclusions => "the exclusion",
        SettingsCollection.DiagnosticsIgnores => "it from the list",
        _ => throw new ArgumentOutOfRangeException(nameof(collection), collection, null)
    };

    /// <summary>An entry beside other removals; the ignore list is its own clause instead.</summary>
    private static Option<string> Removal(SettingsCollection collection) => collection switch
    {
        SettingsCollection.XpExclusions => "its XP exclusion",
        SettingsCollection.MessageLogOverrides => "its message log override",
        SettingsCollection.SpamFilterOverrides => "its spam filter override",
        _ => None
    };

    private static string Code(string command) => $"`{command}`";

    /// <summary>Clauses that may hold "and" themselves: "a, and b".</summary>
    private static string Clauses(Seq<string> parts) =>
        parts.Count < 2
            ? string.Join(string.Empty, parts)
            : $"{string.Join(", ", parts.Take(parts.Count - 1))}, and {parts[parts.Count - 1]}";

    private static string And(Seq<string> parts) =>
        parts.Count < 2
            ? string.Join(string.Empty, parts)
            : $"{string.Join(", ", parts.Take(parts.Count - 1))} and {parts[parts.Count - 1]}";
}
