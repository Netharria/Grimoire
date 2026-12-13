// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Shared.SettingsCleanup;

/// <summary>
///     What the moderators are told after a cleanup: a guild issue when something must be set again, otherwise a
///     plain line for the moderation log. Pure.
/// </summary>
public static class SettingsCleanupEmbeds
{
    /// <summary>
    ///     The guild issue for a deleted channel or thread. It names the channel by id: an issue holds no names.
    /// </summary>
    [Pure]
    public static GuildIssue Issue(DeletedChannel deleted, Seq<RemovedSetting> removed) =>
        GuildIssueCatalog.SettingsRemoved(deleted.Guild, deleted.Channel.Value,
            Sentence(deleted.Thread ? $"A thread (`{deleted.Channel.Value}`)" : $"The channel `{deleted.Channel.Value}`",
                removed),
            Fix(removed));

    /// <summary>The guild issue for a deleted role. It names the role by id: an issue holds no names.</summary>
    [Pure]
    public static GuildIssue Issue(DeletedRole deleted, Seq<RemovedSetting> removed) =>
        GuildIssueCatalog.SettingsRemoved(deleted.Guild, deleted.Role.Value,
            removed is [RemovedSetting.MuteRole]
                ? $"The mute role (`{deleted.Role.Value}`) was deleted, so there's no mute role now."
                : Sentence($"The role `{deleted.Role.Value}`", removed),
            Fix(removed));

    /// <summary>The moderation log line when only collection entries went.</summary>
    [Pure]
    public static string Line(DeletedChannel deleted, Seq<RemovedSetting> removed) =>
        Sentence(deleted switch
        {
            { Thread: true } => deleted.Name.Match(name => $"The thread **{name}**",
                () => $"A thread (`{deleted.Channel.Value}`)"),
            _ => deleted.Name.Match(name => $"**#{name}**", () => $"The channel `{deleted.Channel.Value}`")
        }, removed);

    /// <summary>The moderation log line when only collection entries went.</summary>
    [Pure]
    public static string Line(DeletedRole deleted, Seq<RemovedSetting> removed) =>
        Sentence($"The role **{deleted.Name}**", removed);

    /// <summary>
    ///     "{subject} was deleted, so I …": what each removal did, grouped, with the diagnostics ignore list last as its
    ///     own clause.
    /// </summary>
    [Pure]
    public static string Sentence(string subject, Seq<RemovedSetting> removed)
    {
        var logs = removed.Choose(setting => setting is RemovedSetting.Log log ? Some(LogNames.Of(log.Type)) : None);
        var gone = removed.Choose(Removal);
        Seq<string> actions =
        [
            .. logs.IsEmpty ? Seq<string>() : [$"turned off {And(logs)}"],
            .. removed.Exists(setting => setting is RemovedSetting.UserCommandChannel)
                ? Seq("cleared the user command channel")
                : [],
            .. removed.Exists(setting => setting is RemovedSetting.MuteRole) ? Seq("cleared the mute role") : [],
            .. gone.IsEmpty ? Seq<string>() : [$"removed {And(gone)}"]
        ];
        var ignored = removed.Exists(setting =>
            setting is RemovedSetting.Entry { Collection: SettingsCollection.DiagnosticsIgnores });
        return (actions.IsEmpty, ignored) switch
        {
            (true, _) => $"{subject} was deleted, so it's no longer ignored by the diagnostics.",
            (false, true) => $"{subject} was deleted, so I {Clauses(actions)}, and it's no longer ignored by the diagnostics.",
            (false, false) => $"{subject} was deleted, so I {Clauses(actions)}."
        };
    }

    /// <summary>What to set again, by the commands that set it.</summary>
    [Pure]
    public static string Fix(Seq<RemovedSetting> removed)
    {
        var commands = removed.Choose(setting => setting switch
        {
            RemovedSetting.Log log => Some(LogNames.CommandFor(log.Type)),
            RemovedSetting.UserCommandChannel => Some(LogNames.UserCommandChannelCommand),
            _ => Option<string>.None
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

    private static Option<string> Removal(RemovedSetting setting) => setting switch
    {
        RemovedSetting.Reward reward => $"the level {reward.Level} reward",
        RemovedSetting.Entry { Collection: SettingsCollection.XpExclusions } => "its XP exclusion",
        RemovedSetting.Entry { Collection: SettingsCollection.MessageLogOverrides } => "its message log override",
        RemovedSetting.Entry { Collection: SettingsCollection.SpamFilterOverrides } => "its spam filter override",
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
