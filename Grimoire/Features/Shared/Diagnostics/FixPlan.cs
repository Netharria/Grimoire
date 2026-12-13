// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.


using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>Why <c>/Diagnostics Fix</c> changes an overwrite.</summary>
public enum FixPurpose
{
    /// <summary>The mute role's overwrite, denying what a muted member mustn't do in the channel.</summary>
    MuteRoleDeny,

    /// <summary>The bot's own member overwrite, allowing what it needs to lock and to reply.</summary>
    BotOverwrite,

    /// <summary>The bot's own member overwrite, allowing what it needs to post a log there.</summary>
    LogChannel,

    /// <summary>The bot's own member overwrite, allowing what Discord refused it there.</summary>
    RefusedPermission
}

/// <summary>
///     One overwrite change a module needs in a channel: what to allow and deny for one target, and why. A module
///     reports its changes; it never writes.
/// </summary>
public sealed record ChannelChange(
    ChannelId Channel,
    OverwriteTarget Target,
    DiscordPermissions Allow,
    DiscordPermissions Deny,
    FixPurpose Purpose);

/// <summary>One overwrite Fix would write: from what the channel has now to what it should have.</summary>
/// <param name="FixedAt">Where the change is made: the channel, or the category it's synced with.</param>
/// <param name="Purposes">Why: every change merged into this edit.</param>
public sealed record PlannedEdit(
    ChannelSnapshot Channel,
    ChannelId FixedAt,
    OverwriteTarget Target,
    Overwrite Before,
    Overwrite After,
    Set<FixPurpose> Purposes);

/// <summary>A channel Fix would change but can't, and what the moderators must grant first.</summary>
public sealed record BlockedFix(ChannelSnapshot Channel, ChannelId FixedAt, Remedy Remedy);

/// <summary>A bit Fix would write in a channel but may not, so it's left out of the channel's edit.</summary>
/// <param name="FixedAt">Where the change would be made: the channel, or the category it's synced with.</param>
public sealed record TrimmedBit(ChannelSnapshot Channel, ChannelId FixedAt, DiscordPermission Permission);

/// <summary>
///     What <c>/Diagnostics Fix</c> would change, and the channels it can't. Pure: Check reports it and Fix carries it
///     out, so the two agree.
/// </summary>
public sealed record FixPlan(Seq<PlannedEdit> Edits, Seq<BlockedFix> Blocked)
{
    /// <summary>The bits left out of the edits because the bot may not write them (<c>BotNeeds.CanWrite</c>).</summary>
    public Seq<TrimmedBit> Trimmed { get; init; }

    /// <summary>Nothing to change.</summary>
    public static FixPlan Empty { get; } = new([], []);

    /// <summary>
    ///     Every module's changes, grouped: by where the fix is made (the channel, or a category with every channel
    ///     synced with it, so they stay synced), then by target, into one edit per overwrite, the merge of every change
    ///     to it, whose purposes are all of theirs. A change for a channel the layout doesn't hold is dropped. Groups
    ///     come in the layout's order, categories first, and the other channels are planned against the layout as the
    ///     category edits leave it. Each edit is trimmed to the bits the bot may write in its whole group
    ///     (<c>BotNeeds.CanWriteAll</c>), the rest kept as they are and listed in <see cref="Trimmed" />; only edits
    ///     that still change something. A group the bot can't edit all of (<c>Remedies.ForBot</c> isn't
    ///     <c>Automatic</c>) is <see cref="Blocked" /> instead.
    /// </summary>
    [Pure]
    public static FixPlan Of(GuildLayout layout, Seq<ChannelChange> changes)
    {
        var groups = layout.Groups();
        var byHead = changes
            .Choose(change => layout.Channel(change.Channel).Map(channel => (Group: groups.For(channel), Change: change)))
            .Fold(HashMap<ChannelId, (Seq<ChannelLayout> Group, Seq<ChannelChange> Changes)>(), (all, entry) =>
            {
                var head = entry.Group.Head.Map(first => first.Channel.Id).IfNone(entry.Change.Channel);
                return all.AddOrUpdate(head, all.Find(head)
                    .Map(found => (found.Group, found.Changes.Add(entry.Change)))
                    .IfNone((entry.Group, [entry.Change])));
            });
        var ordered = toSeq(layout.Channels
                .Map(groups.For)
                .DistinctBy(group => group.Head.Map(head => head.Channel.Id)))
            .Choose(group => group.Head.Bind(head => byHead.Find(head.Channel.Id)));
        var categories = ordered.Filter(entry => IsCategoryGroup(entry.Group))
            .Map(entry => Group(layout, entry.Group, entry.Changes));
        var withCategories = layout.Apply(categories.Bind(group => group.Edits)
            .Map(edit => (edit.Channel.Id, edit.Target, edit.After)));
        var planned = categories + ordered.Filter(entry => !IsCategoryGroup(entry.Group))
            .Map(entry => Group(withCategories, entry.Group, entry.Changes));
        return new FixPlan(planned.Bind(group => group.Edits), planned.Bind(group => group.Blocked))
        {
            Trimmed = planned.Bind(group => group.Trimmed)
        };
    }

    /// <summary>
    ///     The layout with the plan's category edits made: what the bot may write in a category's other channels
    ///     depends on what it holds in the category, so they're planned, and checked, against this.
    /// </summary>
    [Pure]
    public GuildLayout CategoriesApplied(GuildLayout layout)
    {
        var categories = toSet(layout.Channels.Filter(channel => channel.Channel.Type is DiscordChannelType.Category)
            .Map(channel => channel.Channel.Id));
        return layout.Apply(this.Edits.Filter(edit => categories.Contains(edit.FixedAt))
            .Map(edit => (edit.Channel.Id, edit.Target, edit.After)));
    }

    [Pure]
    private static bool IsCategoryGroup(Seq<ChannelLayout> group) =>
        group.Head.Exists(head => head.Channel.Type is DiscordChannelType.Category);

    /// <summary>The distinct channels Fix would change.</summary>
    public int Channels => this.Edits.Map(edit => edit.Channel.Id).Distinct().Count;

    /// <summary>The distinct channels where Fix would change the overwrite for <paramref name="purpose" />.</summary>
    [Pure]
    public int ChannelsFor(FixPurpose purpose) => this.ChannelIdsFor(purpose).Count;

    /// <summary>The channels <see cref="ChannelsFor" /> counts.</summary>
    [Pure]
    public Seq<ChannelId> ChannelIdsFor(FixPurpose purpose) =>
        this.Edits.Filter(edit => edit.Purposes.Contains(purpose)).Map(edit => edit.Channel.Id).Distinct();

    /// <summary>
    ///     The mute role's deny on channels a muted member could post in but where nobody muted can post today, which
    ///     Fix adds so a later change can't open them.
    /// </summary>
    [Pure]
    public int Preventive(DiagnosticsResult result) => this.PreventiveChannels(result).Count;

    /// <summary>The channels <see cref="Preventive" /> counts.</summary>
    [Pure]
    public Seq<ChannelId> PreventiveChannels(DiagnosticsResult result)
    {
        var leaking = toSet(result.Channels
            .Filter(finding => finding is ChannelFinding.MuteRoleNotDenied)
            .Map(finding => finding.Channel.Id));
        return this.Edits
            .Filter(edit => edit.Purposes.Contains(FixPurpose.MuteRoleDeny)
                            && ModerationDiagnostics.IsMuteChecked(edit.Channel.Type)
                            && !leaking.Contains(edit.Channel.Id))
            .Map(edit => edit.Channel.Id)
            .Distinct();
    }

    /// <summary>
    ///     The group's edits: the changes merged per target, then each channel's overwrite for that target with the
    ///     merge applied, trimmed to what the bot may write in the whole group; or the group blocked.
    /// </summary>
    [Pure]
    private static (Seq<PlannedEdit> Edits, Seq<BlockedFix> Blocked, Seq<TrimmedBit> Trimmed) Group(
        GuildLayout layout, Seq<ChannelLayout> group, Seq<ChannelChange> changes)
    {
        var head = group.Head.IfNone(() => throw new UnreachableException("A fix group always holds its channel."));
        var bot = new OverwriteTarget.Member(layout.Bot.User.Id);
        var merged = toSeq(changes.GroupBy(change => change.Target)
            .Select(byTarget => Merge(byTarget.Key, toSeq(byTarget)))
            .OrderBy(change => change.Target == bot ? 0 : 1));
        var edits = group.Bind(channel => merged.Map(change =>
                Edit(channel, head.Channel.Id, change.Target, change.Allow, change.Deny, change.Purposes))
            .Filter(edit => edit.After != edit.Before));
        if (edits.IsEmpty)
            return ([], [], []);

        var remedy = Remedies.ForBot(group.Map(channel =>
            (channel.Channel, ModerationDiagnostics.BotIn(layout, channel))));
        if (remedy is not Remedy.Automatic)
            return ([], group.Map(channel => new BlockedFix(channel.Channel, head.Channel.Id, remedy)), []);

        var writable = BotNeeds.CanWriteAll(layout, group);
        var trimmed = edits.Bind(edit => toSeq(BotNeeds.Changed(edit.Before, edit.After) & ~writable)
            .Map(bit => new TrimmedBit(edit.Channel, edit.FixedAt, bit)));
        return (edits.Map(edit => edit with { After = BotNeeds.Trim(edit.Before, edit.After, writable) })
                .Filter(edit => edit.After != edit.Before),
            [], trimmed.Distinct());
    }

    /// <summary>
    ///     Every change to one target as one: the allows joined, the denies joined, the purposes joined. A bit both
    ///     allowed and denied is allowed, since a deny on the bot's own overwrite would stop it working.
    /// </summary>
    [Pure]
    private static (OverwriteTarget Target, DiscordPermissions Allow, DiscordPermissions Deny, Set<FixPurpose> Purposes)
        Merge(OverwriteTarget target, Seq<ChannelChange> changes)
    {
        var allow = changes.Fold(DiscordPermissions.None, (all, change) => all | change.Allow);
        var deny = changes.Fold(DiscordPermissions.None, (all, change) => all | change.Deny) & ~allow;
        return (target, allow, deny, toSet(changes.Map(change => change.Purpose)));
    }

    [Pure]
    private static PlannedEdit Edit(ChannelLayout channel, ChannelId fixedAt, OverwriteTarget target,
        DiscordPermissions allow, DiscordPermissions deny, Set<FixPurpose> purposes)
    {
        var before = channel.Overwrites.Find(entry => entry.Target == target).Map(entry => entry.Value)
            .IfNone(Overwrite.None);
        return new PlannedEdit(channel.Channel, fixedAt, target, before,
            new Overwrite((before.Allowed & ~deny) | allow, (before.Denied & ~allow) | deny), purposes);
    }
}
