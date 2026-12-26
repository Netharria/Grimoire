// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.ChannelLocks;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Moderation.Diagnostics;

/// <summary>
///     Moderation's section of the diagnostics report: the roles left out, the setup problems, a line per kind of
///     channel finding, and in the attached report every finding with its fix, what Fix would change and what it
///     can't. Pure.
/// </summary>
public static class ModerationDiagnosticsEmbeds
{
    /// <summary>A setup problem and its fix, which is always by hand.</summary>
    [Pure]
    public static (string Problem, string Fix) Describe(GuildFinding finding, TextStyle style) =>
        finding switch
        {
            GuildFinding.MuteRoleNotConfigured _ => (
                "No mute role is set.",
                $"run {style.Code("/Mutes Create")} to make one, or {style.Code("/Mutes Set")} to choose an existing role."
            ),
            GuildFinding.MuteRoleMissing _ => (
                "The mute role no longer exists.",
                $"run {style.Code("/Mutes Create")} to make a new one, or {style.Code("/Mutes Set")} to choose another role."
            ),
            GuildFinding.BotMissingManageRoles _ => (
                "I don't have Manage Roles, so I can't mute, unmute or lock.",
                $"{ManualSteps.InServer([DiscordPermission.ManageRoles], style)}."
            ),
            GuildFinding.MuteRoleAboveBot _ => (
                "The mute role is at or above my highest role, so I can't give it.",
                $"{ManualSteps.RoleOrder("the mute role", style)}."
            ),
            GuildFinding.BotMissingManageChannels _ => (
                $"I don't have Manage Channels, so {style.Code("/Lock")} refuses.",
                $"{ManualSteps.InServer([DiscordPermission.ManageChannels], style)}."
            ),
            GuildFinding.BotMissingServerPermissions(var missing) => (
                MissingProblem(missing, style),
                $"{ManualSteps.InServer(missing.Map(entry => entry.Permission), style)}, which covers every channel; "
                    + $"or {ManualSteps.Grant("each of those channels", [DiscordPermission.ManageRoles], style)}."
            ),
        };

    /// <summary>
    ///     "My role is missing **Connect** and **Speak** (4 voice channels) and **Send Text-to-Speech Messages** (30
    ///     channels), so I can't deny them to muted members or in locked channels there.": permissions that want the same
    ///     channels share their count. When one of them is never denied (Manage Messages, Embed Links), the reason is
    ///     that mutes and locks can't fully work there.
    /// </summary>
    [Pure]
    public static string MissingProblem(Seq<MissingPermission> missing, TextStyle style)
    {
        var parts = toSeq(
            missing
                .GroupBy(entry => string.Join(',', entry.Channels.Map(channel => channel.Id.Value)))
                .Select(group => toSeq(group))
                .Select(group =>
                    $"{And(group.Map(entry => style.Bold(PermissionNames.Of(entry.Permission))))} "
                    + $"({ChannelCount(group.Head.Map(entry => entry.Channels).IfNone([]))})"
                )
        );
        var them = missing.Count == 1 ? "it" : "them";
        var denied = missing.ForAll(entry =>
            LockPermissions.SetFor(DiscordChannelType.Category).HasPermission(entry.Permission)
        );
        return denied
            ? $"My role is missing {And(parts)}, so I can't deny {them} to muted members or in locked channels there."
            : $"My role is missing {And(parts)}, so mutes and locks can't fully work there.";
    }

    /// <summary>"4 voice channels" when every one is a voice or stage channel, else "30 channels".</summary>
    [Pure]
    public static string ChannelCount(Seq<ChannelSnapshot> channels) =>
        DiagnosticsEmbeds.Count(
            channels.Count,
            channels.ForAll(channel => BotWrites.IsVoice(channel.Type))
                ? "voice channel"
                : "channel"
        );

    /// <summary>"a", "a and b", "a, b and c".</summary>
    [Pure]
    private static string And(Seq<string> items) =>
        items.Count <= 1
            ? string.Concat(items)
            : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[items.Count - 1];

    /// <summary>The section's summary: the roles left out, then no problems, or the setup problems and one line per kind.</summary>
    [Pure]
    public static string Summary(DiagnosticsResult result, TextStyle style)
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
                text.Append("- ")
                    .Append(problem)
                    .Append(' ')
                    .Append(style.Italic("Fix by hand:"))
                    .Append(' ')
                    .Append(fix)
                    .Append('\n');
            }

            text.Append('\n');
        }

        foreach (var affects in Seq(Affects.Mutes, Affects.Locks))
        {
            var findings = result.Channels.Filter(finding => finding.Affects == affects);
            if (findings.IsEmpty)
                continue;

            text.Append(
                    style.Bold(
                        $"{affects} may not work in {DiagnosticsEmbeds.Count(result.ChannelsAffected(affects), "channel")}"
                    )
                )
                .Append('\n');
            foreach (var kind in Enum.GetValues<FindingKind>())
                text.Append(
                    KindLine(findings.Filter(finding => finding.Kind == kind), kind, style)
                );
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
        var automatic = findings
            .Filter(finding => finding.Remedy is Remedy.Automatic)
            .Map(finding => finding.Channel.Id)
            .Distinct()
            .Count;
        var count = DiagnosticsEmbeds.Count(channels, "channel");
        return automatic == channels
                ? $"- {count}: {Summary(kind)} {style.Italic("Fix automatically")}\n"
            : automatic == 0 ? $"- {count}: {Summary(kind)} {style.Italic("Fix by hand")}\n"
            : $"- {count}, {automatic} automatic: {Summary(kind)}\n";
    }

    [Pure]
    public static string Summary(FindingKind kind) =>
        kind switch
        {
            FindingKind.MuteRoleNotDenied => "the mute role doesn't stop muted members there.",
            FindingKind.RolesLeakWhenMuted => "roles can still post while muted.",
            FindingKind.MembersLeakWhenMuted =>
                "members' own permissions let them post while muted.",
            FindingKind.BotCannotLock => "I can't lock them.",
            FindingKind.BotCannotLockThreads => "I can't lock their threads.",
            FindingKind.CannotReplyWhenLocked => "I couldn't reply once they're locked.",
            FindingKind.RolesLeakWhenLocked => "roles can still post once they're locked.",
            FindingKind.MembersLeakWhenLocked =>
                "members' own permissions let them post once they're locked.",
            _ => throw new UnreachableException($"Unhandled finding kind {kind}."),
        };

    [Pure]
    private static string Excluded(DiagnosticsResult result, TextStyle style) =>
        string.Join(
            "  \n",
            Seq(
                    Listed(
                        "Administrator roles (excluded)",
                        result.AdministratorRoles.Map(style.Role),
                        style
                    ),
                    Listed("Bot roles (excluded)", result.BotRoles.Map(style.Role), style),
                    Listed("Ignored roles", result.IgnoredRoles.Map(style.Role), style),
                    Listed("Ignored members", result.IgnoredMembers.Map(style.Member), style),
                    Listed(
                        "Only admins and bots can see",
                        result.AdminOnlyChannels.Map(channel =>
                            DiagnosticsEmbeds.Named(channel, style)
                        ),
                        style
                    )
                )
                .Somes()
        );

    [Pure]
    private static Option<string> Listed(string label, Seq<string> names, TextStyle style) =>
        names.IsEmpty ? None : Some($"{style.Bold(label + ":")} {string.Join(", ", names)}");
}
