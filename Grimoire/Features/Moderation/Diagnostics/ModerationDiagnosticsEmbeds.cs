// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Moderation.Diagnostics;

/// <summary>
///     Moderation's section of the diagnostics report: the roles left out, the setup problems, a line per kind of
///     channel finding, and in the attached report every finding with its fix, what Fix would change and what it
///     can't. Pure.
/// </summary>
public static class ModerationDiagnosticsEmbeds
{
    /// <summary>The section for the embed and for the file.</summary>
    [Pure]
    public static ModuleDiagnosis Module(GuildLayout layout, DiagnosticsResult result, FixPlan plan) =>
        new(Section(result, plan, TextStyle.Markdown), Section(result, plan, TextStyle.Plain(layout)));

    [Pure]
    public static DiagnosticsSection Section(DiagnosticsResult result, FixPlan plan, TextStyle style)
    {
        var preventive = plan.Preventive(result);
        return new DiagnosticsSection(Settings.Enums.Module.Moderation, result.Problems, result.Automatic,
            result.Setup.Map(DiagnosticsTelemetry.KindOf)
            + result.Channels.Map(finding => DiagnosticsTelemetry.KindOf(finding.Kind)),
            Summary(result, style),
            ChannelSection(result, Affects.Mutes, style) + ChannelSection(result, Affects.Locks, style)
            + PlanSection(result, plan, style) + BlockedSection(plan, style))
        {
            FixChanges = Changes(plan),
            FixChannels = plan.Channels,
            Also = preventive > 0
                ? $"It would also add the mute role's deny on {DiagnosticsEmbeds.Count(preventive, "channel")} where "
                  + "nobody muted can post yet, so a later change can't open them."
                : string.Empty,
            Tags = ModerationDiagnostics.Tags(result)
        };
    }

    /// <summary>A setup problem and its fix, which is always by hand.</summary>
    [Pure]
    public static (string Problem, string Fix) Describe(GuildFinding finding, TextStyle style) => finding switch
    {
        GuildFinding.MuteRoleNotConfigured => ("No mute role is set.",
            $"run {style.Code("/Mutes Create")} to make one, or {style.Code("/Mutes Set")} to choose an existing role."),
        GuildFinding.MuteRoleMissing => ("The mute role no longer exists.",
            $"run {style.Code("/Mutes Create")} to make a new one, or {style.Code("/Mutes Set")} to choose another role."),
        GuildFinding.BotMissingManageRoles => ("I don't have Manage Roles, so I can't mute, unmute or lock.",
            "give my role Manage Roles."),
        GuildFinding.MuteRoleAboveBot => ("The mute role is at or above my highest role, so I can't give it.",
            "in Server Settings > Roles, drag my role above it."),
        GuildFinding.BotMissingManageChannels => ($"I don't have Manage Channels, so {style.Code("/Lock")} refuses.",
            "give my role Manage Channels."),
        _ => throw new UnreachableException($"Unhandled setup finding {finding}.")
    };

    /// <summary>What a channel finding means, for the attached report.</summary>
    [Pure]
    public static string Describe(ChannelFinding finding, TextStyle style) => finding switch
    {
        ChannelFinding.MuteRoleNotDenied =>
            "The mute role doesn't deny the needed permissions here, so muted members can still post or speak.",
        ChannelFinding.RolesLeak(_, var affects, var roles, _) =>
            $"Members with these roles can still post or speak {While(affects)}: {string.Join(", ", roles.Map(style.Role))}.",
        ChannelFinding.MembersLeak(_, var affects, var members, _) =>
            $"These members' own permission overwrites let them post or speak {While(affects)} (user IDs): "
            + $"{string.Join(", ", members.Map(style.Member))}.",
        ChannelFinding.BotCannotLock(_, var missing, _) =>
            $"I can't lock this channel: I need {style.Bold(LockPermissions.NameOf(missing))} here.",
        ChannelFinding.BotCannotLockThreads(_, var missing, _) =>
            $"I can't lock threads in this channel: I need {style.Bold(LockPermissions.NameOf(missing))} here.",
        ChannelFinding.CannotReplyWhenLocked(_, var missing, _) =>
            $"Once it's locked, I can't reply here: I'd lose {style.Bold(LockPermissions.NameOf(missing))}.",
        _ => throw new UnreachableException($"Unhandled channel finding {finding}.")
    };

    /// <summary>A finding's fix line in the report: automatic, or by hand and how.</summary>
    [Pure]
    public static string FixLine(ChannelFinding finding, TextStyle style) =>
        (finding.Remedy is Remedy.Automatic ? "Fix (automatic): " : "Fix (by hand): ")
        + Remedies.Text(finding.Remedy, Some(finding.Channel), style,
            finding is ChannelFinding.MembersLeak ? LeakOf.Members : LeakOf.Roles);

    /// <summary>The section's summary: the roles left out, then no problems, or the setup problems and one line per kind.</summary>
    [Pure]
    private static string Summary(DiagnosticsResult result, TextStyle style)
    {
        var text = new StringBuilder();
        var excluded = Excluded(result, style);
        if (excluded.Length > 0)
            text.Append(excluded).Append("\n\n");

        if (!result.HasFindings)
            return text.Append("No problems found.").ToString();

        if (!result.Setup.IsEmpty)
        {
            text.Append(style.Bold("Setup problems")).Append('\n');
            foreach (var finding in result.Setup)
            {
                var (problem, fix) = Describe(finding, style);
                text.Append("- ").Append(problem).Append(' ').Append(style.Italic("By hand:")).Append(' ').Append(fix)
                    .Append('\n');
            }

            text.Append('\n');
        }

        foreach (var affects in Seq(Affects.Mutes, Affects.Locks))
        {
            var findings = result.Channels.Filter(finding => finding.Affects == affects);
            if (findings.IsEmpty)
                continue;

            text.Append(style.Bold(
                    $"{affects} may not work in {DiagnosticsEmbeds.Count(result.ChannelsAffected(affects), "channel")}"))
                .Append('\n');
            foreach (var kind in Enum.GetValues<FindingKind>())
                text.Append(KindLine(findings.Filter(finding => finding.Kind == kind), kind, style));
            text.Append('\n');
        }

        return text.ToString().TrimEnd('\n');
    }

    /// <summary>One line for a kind of finding: its channels, and how many Fix can resolve. Empty for none.</summary>
    [Pure]
    private static string KindLine(Seq<ChannelFinding> findings, FindingKind kind, TextStyle style)
    {
        if (findings.IsEmpty)
            return string.Empty;

        var channels = findings.Map(finding => finding.Channel.Id).Distinct().Count;
        var automatic = findings.Filter(finding => finding.Remedy is Remedy.Automatic)
            .Map(finding => finding.Channel.Id).Distinct().Count;
        var count = DiagnosticsEmbeds.Count(channels, "channel");
        return automatic == channels
            ? $"- {count}: {Summary(kind)} {style.Italic("Automatic")}\n"
            : automatic == 0
                ? $"- {count}: {Summary(kind)} {style.Italic("By hand")}\n"
                : $"- {count}, {automatic} automatic: {Summary(kind)}\n";
    }

    [Pure]
    private static string Summary(FindingKind kind) => kind switch
    {
        FindingKind.MuteRoleNotDenied => "the mute role doesn't stop muted members there.",
        FindingKind.RolesLeakWhenMuted => "roles can still post while muted.",
        FindingKind.MembersLeakWhenMuted => "members' own permissions let them post while muted.",
        FindingKind.BotCannotLock => "I can't lock them.",
        FindingKind.BotCannotLockThreads => "I can't lock their threads.",
        FindingKind.CannotReplyWhenLocked => "I couldn't reply once they're locked.",
        FindingKind.RolesLeakWhenLocked => "roles can still post once they're locked.",
        FindingKind.MembersLeakWhenLocked => "members' own permissions let them post once they're locked.",
        _ => throw new UnreachableException($"Unhandled finding kind {kind}.")
    };

    /// <summary>What Fix would change, as phrases: the mute role's deny, then the bot's own permissions.</summary>
    [Pure]
    private static Seq<string> Changes(FixPlan plan)
    {
        var mute = plan.ChannelsFor(FixPurpose.MuteRoleDeny);
        var bot = plan.ChannelsFor(FixPurpose.BotOverwrite);
        return Seq(
                mute > 0 ? Some($"the mute role's deny on {DiagnosticsEmbeds.Count(mute, "channel")}") : None,
                bot > 0 ? Some($"my own permissions on {DiagnosticsEmbeds.Count(bot, "channel")}") : Option<string>.None)
            .Somes();
    }

    [Pure]
    private static string Excluded(DiagnosticsResult result, TextStyle style) =>
        string.Join(" · ", Seq(
                Listed("Administrator roles (excluded)", result.AdministratorRoles.Map(style.Role)),
                Listed("Bot roles (excluded)", result.BotRoles.Map(style.Role)),
                Listed("Ignored roles", result.IgnoredRoles.Map(style.Role)),
                Listed("Ignored members", result.IgnoredMembers.Map(style.Member)))
            .Somes());

    [Pure]
    private static Option<string> Listed(string label, Seq<string> names) =>
        names.IsEmpty ? None : Some($"{label}: {string.Join(", ", names)}");

    [Pure]
    private static string ChannelSection(DiagnosticsResult result, Affects affects, TextStyle style)
    {
        var findings = result.Channels.Filter(finding => finding.Affects == affects);
        if (findings.IsEmpty)
            return string.Empty;

        var text = new StringBuilder(DiagnosticsEmbeds.Heading($"{affects} may not work in these channels", '-'));
        foreach (var channel in findings.GroupBy(finding => finding.Channel.Id))
        {
            text.Append(Named(channel.First().Channel, style)).Append('\n');
            foreach (var finding in channel)
                text.Append("  - ").Append(Describe(finding, style)).Append("\n    ").Append(FixLine(finding, style))
                    .Append('\n');
        }

        return text.Append('\n').ToString();
    }

    /// <summary>Each place Fix would change, with why; a category with its synced channels on one line.</summary>
    [Pure]
    private static string PlanSection(DiagnosticsResult result, FixPlan plan, TextStyle style)
    {
        if (plan.Edits.IsEmpty)
            return string.Empty;

        var preventive = toSet(plan.PreventiveChannels(result));
        var leaking = toSet(result.Channels.Filter(finding => finding is ChannelFinding.MuteRoleNotDenied)
            .Map(finding => finding.Channel.Id));
        var text = new StringBuilder(DiagnosticsEmbeds.Heading("What /Diagnostics Fix would change", '-'));
        foreach (var group in plan.Edits.GroupBy(edit => edit.FixedAt))
        {
            var edits = toSeq(group);
            var channels = toSeq(edits.Map(edit => edit.Channel).DistinctBy(channel => channel.Id));
            var purposes = string.Join(", ", toSeq(edits.Map(edit => edit.Purpose).Distinct().Order())
                .Map(purpose => purpose is FixPurpose.MuteRoleDeny ? "mute role deny" : "my permissions"));
            var prevents = channels.Exists(channel => preventive.Contains(channel.Id))
                           && !channels.Exists(channel => leaking.Contains(channel.Id));
            text.Append("- ").Append(GroupName(channels, style)).Append(": ").Append(purposes)
                .Append(prevents ? " (prevents a later leak)" : string.Empty).Append('\n');
        }

        return text.Append('\n').ToString();
    }

    [Pure]
    private static string BlockedSection(FixPlan plan, TextStyle style)
    {
        if (plan.Blocked.IsEmpty)
            return string.Empty;

        var text = new StringBuilder(DiagnosticsEmbeds.Heading("Fix can't change these channels", '-'));
        foreach (var group in plan.Blocked.GroupBy(blocked => blocked.FixedAt))
        {
            var blocked = toSeq(group);
            text.Append("- ").Append(GroupName(blocked.Map(entry => entry.Channel), style)).Append(": ")
                .Append(blocked.Head.Map(entry => Remedies.Text(entry.Remedy, None, style)).IfNone(string.Empty))
                .Append('\n');
        }

        return text.Append('\n').ToString();
    }

    [Pure]
    private static string GroupName(Seq<ChannelSnapshot> channels, TextStyle style) =>
        channels.Head.Map(head => channels.Count > 1
                ? $"{Named(head, style)} and its {DiagnosticsEmbeds.Count(channels.Count - 1, "synced channel")}"
                : Named(head, style))
            .IfNone(string.Empty);

    [Pure]
    private static string Named(ChannelSnapshot channel, TextStyle style) =>
        style.Channel(channel.Id) + (channel.Type is DiscordChannelType.Category ? " (category)" : string.Empty);

    [Pure]
    private static string While(Affects affects) => affects is Affects.Mutes ? "while muted" : "while it's locked";
}
