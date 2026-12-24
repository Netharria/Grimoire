// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>What <c>/Diagnostics Fix</c> gives the bot outside Moderation's edits. Pure.</summary>
public static class Repairs
{
    /// <summary>
    ///     Each log channel's <c>LogChannelRules.Needs</c> (the references hold only modules that are on), and each
    ///     recorded issue that still holds and is about a channel: <c>PermissionsIn</c>'s bits, <c>CanLock</c>'s missing
    ///     bit. A <c>LogPostable</c> issue's log is among the log channels already. Only what the bot lacks there, in
    ///     the channel whose overwrites apply: a thread's parent. A channel the layout doesn't hold gets none.
    /// </summary>
    [Pure]
    public static Seq<Repair> Of(
        GuildLayout layout,
        Seq<SettingReference> references,
        HashMap<ChannelId, ChannelLookup> lookups,
        Seq<RecordedIssue> stillHolding
    )
    {
        var logs = references.Choose(reference =>
            reference is SettingReference.Log log ? Some(log) : None
        );
        var fromLogs = logs.Bind(log => Log(layout, log, lookups).ToSeq());
        var fromIssues = stillHolding.Bind(issue =>
            issue.Check switch
            {
                IssueCheck.PermissionsIn(var channel, var permissions) => Lacking(
                        layout,
                        channel,
                        permissions,
                        FixReasons.RefusedPermission
                    )
                    .ToSeq(),
                IssueCheck.CanLock(var channel) => layout
                    .Channel(channel)
                    .Bind(found => IssueChecks.LockLacks(layout, found))
                    .Bind(missing =>
                        Lacking(layout, channel, [missing], FixReasons.RefusedPermission)
                    )
                    .ToSeq(),
                IssueCheck.LogPostable
                or IssueCheck.PermissionInServer
                or IssueCheck.MuteRoleUsable
                or IssueCheck.RewardsGiveable
                or IssueCheck.SetAgain
                or IssueCheck.None => [],
            }
        );
        return (fromLogs + fromIssues).Distinct();
    }

    /// <summary>The repairs as changes to the bot's own member overwrite, which <c>FixPlan.Of</c> groups.</summary>
    [Pure]
    public static Seq<ChannelChange> Changes(GuildLayout layout, Seq<Repair> repairs)
    {
        var bot = new OverwriteTarget.Member(layout.Bot.User.Id);
        return repairs.Map(repair => new ChannelChange(
            repair.Channel,
            bot,
            repair.Needs.Fold(DiscordPermissions.None, (all, bit) =>
                all | new DiscordPermissions(bit)
            ),
            DiscordPermissions.None,
            repair.Purpose
        ));
    }

    [Pure]
    private static Option<Repair> Log(
        GuildLayout layout,
        SettingReference.Log log,
        HashMap<ChannelId, ChannelLookup> lookups
    ) =>
        SettingsDiagnostics
            .Resolve(layout, log.Channel, lookups)
            .Filter(channel => LogChannelRules.HoldsMessages(channel.Type))
            .Bind(channel =>
                Lacking(
                    layout,
                    LogChannelRules.IsThread(channel.Type)
                        ? channel.Parent.IfNone(channel.Id)
                        : channel.Id,
                    LogChannelRules.Needs(log.Type, channel.Type),
                    FixReasons.LogChannel
                )
            );

    [Pure]
    private static Option<Repair> Lacking(
        GuildLayout layout,
        ChannelId channel,
        Seq<DiscordPermission> needs,
        FixReason purpose
    ) =>
        layout
            .Channel(channel)
            .Map(found => EffectivePermissions.OfBot(layout, found))
            .Filter(held => !held.HasPermission(DiscordPermission.Administrator))
            .Map(held => needs.Filter(bit => !held.HasPermission(bit)).Distinct())
            .Filter(missing => !missing.IsEmpty)
            .Map(missing => new Repair(channel, missing, purpose));
}

/// <summary>Bits the bot needs in a channel, and why: a change to the bot's own member overwrite there.</summary>
public sealed record Repair(ChannelId Channel, Seq<DiscordPermission> Needs, FixReason Purpose);
