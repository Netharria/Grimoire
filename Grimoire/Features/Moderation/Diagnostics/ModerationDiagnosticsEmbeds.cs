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
        return new DiagnosticsSection(Settings.Enums.Module.Moderation, result.Problems, result.Automatic,
            result.Setup.Map(DiagnosticsTelemetry.KindOf)
            + result.Channels.Map(finding => DiagnosticsTelemetry.KindOf(finding.Kind)),
            Summary(result, style),
            IssueSection(result, Affects.Mutes, style) + IssueSection(result, Affects.Locks, style)
            + PlanSection(result, plan, style) + BlockedSection(plan, style))
        {
            FixChanges = Changes(result, plan),
            FixChannels = plan.Channels,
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

    /// <summary>
    ///     What Fix would change, by what each change is for: "block muted members from posting in 7 channels" (and in
    ///     how many of them they already can't, when that's some but not all), "make sure I can lock 15 channels and
    ///     still reply in them once they're locked".
    /// </summary>
    [Pure]
    private static Seq<string> Changes(DiagnosticsResult result, FixPlan plan)
    {
        var mute = plan.ChannelsFor(FixPurpose.MuteRoleDeny);
        var bot = plan.ChannelsFor(FixPurpose.BotOverwrite);
        var already = plan.Preventive(result);
        var block = $"block muted members from posting in {DiagnosticsEmbeds.Count(mute, "channel")}"
                    + (already > 0 && already < mute
                        ? $" (in {already} of them they already can't, and this keeps it that way if permissions change "
                          + "later)"
                        : string.Empty);
        var which = bot == plan.Channels && bot == 2 ? "both channels"
            : bot == plan.Channels && bot > 2 ? $"all {bot} channels"
            : DiagnosticsEmbeds.Count(bot, "channel");
        var lockable = bot == 1
            ? "make sure I can lock 1 channel and still reply in it once it's locked"
            : $"make sure I can lock {which} and still reply in them once they're locked";
        return Seq(mute > 0 ? Some(block) : None, bot > 0 ? Some(lockable) : Option<string>.None).Somes();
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

    /// <summary>
    ///     The attached report's findings for one action, by issue: each kind with its channel count, then its channels
    ///     grouped by how they're fixed.
    /// </summary>
    [Pure]
    private static string IssueSection(DiagnosticsResult result, Affects affects, TextStyle style)
    {
        var findings = result.Channels.Filter(finding => finding.Affects == affects);
        if (findings.IsEmpty)
            return string.Empty;

        var text = new StringBuilder(DiagnosticsEmbeds.Heading($"{affects} may not work", '-'));
        foreach (var kind in Enum.GetValues<FindingKind>())
        {
            var ofKind = findings.Filter(finding => finding.Kind == kind);
            if (ofKind.IsEmpty)
                continue;

            var channels = ofKind.Map(finding => finding.Channel.Id).Distinct().Count;
            text.Append($"{Title(kind)} ({DiagnosticsEmbeds.Count(channels, "channel")})\n");
            foreach (var group in ofKind.GroupBy(finding => FixKey(finding.Remedy)))
            {
                var grouped = toSeq(group);
                text.Append("  ").Append(FixLine(grouped.Head.Map(finding => finding.Remedy).IfNone(new Remedy.Automatic()),
                    kind)).Append('\n');
                text.Append(Entries(grouped, style));
            }

            text.Append('\n');
        }

        return text.ToString();
    }

    /// <summary>A kind of finding as the attached report heads it.</summary>
    [Pure]
    public static string Title(FindingKind kind) => kind switch
    {
        FindingKind.MuteRoleNotDenied => "The mute role doesn't stop muted members posting",
        FindingKind.RolesLeakWhenMuted => "Roles can still post while muted",
        FindingKind.MembersLeakWhenMuted => "Members' own permissions let them post while muted",
        FindingKind.BotCannotLock => "I can't lock these channels",
        FindingKind.BotCannotLockThreads => "I can't lock threads in these channels",
        FindingKind.CannotReplyWhenLocked => "I couldn't reply in these channels once they're locked",
        FindingKind.RolesLeakWhenLocked => "Roles can still post once these channels are locked",
        FindingKind.MembersLeakWhenLocked => "Members' own permissions let them post once these channels are locked",
        _ => throw new UnreachableException($"Unhandled finding kind {kind}.")
    };

    /// <summary>What a group of findings shares in its fix: automatic, a permission to grant, or an allow to remove.</summary>
    [Pure]
    private static string FixKey(Remedy remedy) => remedy switch
    {
        Remedy.Automatic => "automatic",
        Remedy.GrantIn(_, var permission) => $"grant {permission}",
        Remedy.AllowOrIgnore => "allow",
        _ => throw new UnreachableException($"Unhandled remedy {remedy}.")
    };

    /// <summary>The fix line for a group of findings, worded for every channel listed under it.</summary>
    [Pure]
    public static string FixLine(Remedy remedy, FindingKind kind) => remedy switch
    {
        Remedy.Automatic => "Fix (automatic): run /Diagnostics Fix.",
        Remedy.GrantIn(_, var permission) => $"Fix (by hand): {Grant(permission)}.",
        Remedy.AllowOrIgnore => kind is FindingKind.MembersLeakWhenMuted or FindingKind.MembersLeakWhenLocked
            ? "Fix (by hand): remove their overwrite in the channel, or ignore them."
            : "Fix (by hand): remove the allow for those roles in the channel, or ignore the roles if that's intended.",
        _ => throw new UnreachableException($"Unhandled remedy {remedy}.")
    };

    [Pure]
    private static string Grant(DiscordPermission permission) =>
        $"give my role {LockPermissions.NameOf(permission)} in the channel's permissions, or remove the deny that takes "
        + "it away";

    /// <summary>
    ///     The channels of a group: one line each when they carry details (roles, members, a permission), otherwise
    ///     one wrapped, comma-separated list. A channel fixed at its category says so.
    /// </summary>
    [Pure]
    private static string Entries(Seq<ChannelFinding> findings, TextStyle style)
    {
        var entries = findings.Map(finding => (Name: Where(finding, style), Detail: Detail(finding, style)));
        return entries.Exists(entry => entry.Detail.Length > 0)
            ? string.Concat(entries.Map(entry => $"    {entry.Name}{entry.Detail}\n"))
            : Columns(entries.Map(entry => entry.Name), "    ");
    }

    [Pure]
    private static string Where(ChannelFinding finding, TextStyle style)
    {
        var fixedAt = finding.Remedy switch
        {
            Remedy.GrantIn(var where, _) => Some(where),
            Remedy.AllowOrIgnore(var where) => Some(where),
            _ => Option<ChannelId>.None
        };
        return Named(finding.Channel, style)
               + fixedAt.Filter(where => where != finding.Channel.Id)
                   .Match(where => $" (fixed at {style.Channel(where)})", () => string.Empty);
    }

    /// <summary>What's particular to one channel: the roles, the members, or the permission.</summary>
    [Pure]
    private static string Detail(ChannelFinding finding, TextStyle style) => finding switch
    {
        ChannelFinding.MuteRoleNotDenied => string.Empty,
        ChannelFinding.RolesLeak(_, _, var roles, _) => $": {string.Join(", ", roles.Map(style.Role))}",
        ChannelFinding.MembersLeak(_, _, var members, _) => $": {string.Join(", ", members.Map(style.Member))}",
        ChannelFinding.BotCannotLock(_, var missing, _) => $": needs {LockPermissions.NameOf(missing)}",
        ChannelFinding.BotCannotLockThreads(_, var missing, _) => $": needs {LockPermissions.NameOf(missing)}",
        ChannelFinding.CannotReplyWhenLocked(_, var missing, _) => $": would lose {LockPermissions.NameOf(missing)}",
        _ => throw new UnreachableException($"Unhandled channel finding {finding}.")
    };

    /// <summary>What Fix would change, by purpose, each with the places it would change.</summary>
    [Pure]
    private static string PlanSection(DiagnosticsResult result, FixPlan plan, TextStyle style)
    {
        if (plan.Edits.IsEmpty)
            return string.Empty;

        var text = new StringBuilder(DiagnosticsEmbeds.Heading("What /Diagnostics Fix would change", '-'));
        foreach (var purpose in Seq(FixPurpose.MuteRoleDeny, FixPurpose.BotOverwrite))
        {
            var edits = plan.Edits.Filter(edit => edit.Purpose == purpose);
            if (edits.IsEmpty)
                continue;

            text.Append($"{Purpose(purpose)} ({DiagnosticsEmbeds.Count(plan.ChannelsFor(purpose), "channel")})\n");
            text.Append(Columns(toSeq(edits.GroupBy(edit => edit.FixedAt)
                .Select(group => GroupName(toSeq(group.Select(edit => edit.Channel).DistinctBy(channel => channel.Id)),
                    style))), "  "));
            var preventive = plan.Preventive(result);
            if (purpose is FixPurpose.MuteRoleDeny && preventive > 0)
                text.Append($"  In {preventive} of these, muted members already can't post; the deny keeps it that way if "
                            + "permissions change later.\n");
            text.Append('\n');
        }

        return text.ToString();
    }

    /// <summary>Why Fix changes an overwrite, as the attached report heads it.</summary>
    [Pure]
    public static string Purpose(FixPurpose purpose) => purpose switch
    {
        FixPurpose.MuteRoleDeny => "Block muted members from posting",
        FixPurpose.BotOverwrite => "Make sure I can lock channels and still reply in them once they're locked",
        _ => throw new UnreachableException($"Unhandled fix purpose {purpose}.")
    };

    /// <summary>The places Fix can't change, by what the moderators must grant first.</summary>
    [Pure]
    private static string BlockedSection(FixPlan plan, TextStyle style)
    {
        if (plan.Blocked.IsEmpty)
            return string.Empty;

        var text = new StringBuilder(DiagnosticsEmbeds.Heading("Fix can't change these channels", '-'));
        foreach (var byRemedy in plan.Blocked.GroupBy(blocked => FixKey(blocked.Remedy)))
        {
            var blocked = toSeq(byRemedy);
            var grant = blocked.Head.Map(entry => entry.Remedy is Remedy.GrantIn(_, var permission)
                ? Grant(permission)
                : FixKey(entry.Remedy)).IfNone(string.Empty);
            text.Append(char.ToUpperInvariant(grant[0])).Append(grant[1..]).Append('\n');
            text.Append(Columns(toSeq(blocked.GroupBy(entry => entry.FixedAt)
                .Select(group => GroupName(toSeq(group.Select(entry => entry.Channel)), style))), "  "));
        }

        return text.Append('\n').ToString();
    }

    /// <summary>Names in rows of three, each column as wide as the longest name and two spaces, each row indented.</summary>
    [Pure]
    private static string Columns(Seq<string> names, string indent)
    {
        var width = names.Fold(0, (widest, name) => Math.Max(widest, name.Length)) + 2;
        return string.Concat(names.Chunk(3).Select(row =>
            indent + string.Concat(row.Select((name, index) => index < row.Length - 1 ? name.PadRight(width) : name))
                   + "\n"));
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
}
