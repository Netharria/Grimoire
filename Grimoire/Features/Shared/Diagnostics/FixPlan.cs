// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>The reasons Fix's repairs change an overwrite, whatever modules are on.</summary>
public static class FixReasons
{
    /// <summary>The bot's own member overwrite, allowing what it needs to post a log there.</summary>
    public static FixReason LogChannel { get; } =
        new("log_channel", 20, "Make sure I can post the logs", "so I can post the logs here.");

    /// <summary>The bot's own member overwrite, allowing what Discord refused it there.</summary>
    public static FixReason RefusedPermission { get; } =
        new(
            "refused_permission",
            30,
            "Give myself what Discord refused me",
            "so I can do what Discord refused here."
        );
}

/// <summary>Why <c>/Diagnostics Fix</c> changes an overwrite, worded by the module that asks for it.</summary>
/// <param name="Code">The counter's tag: <c>log_channel</c>, ….</param>
/// <param name="Order">Where the reason comes in the reports and which audit log wording a write takes: lowest first.</param>
/// <param name="Heading">The attached report's heading over the channels changed for it.</param>
/// <param name="AuditReason">The audit log reason's end: "so I can post the logs here."</param>
public sealed record FixReason(string Code, int Order, string Heading, string AuditReason)
    : IComparable<FixReason>
{
    /// <summary>What a run whose every write is for this reason keeps working: "mutes and locks".</summary>
    public Option<string> KeepsWorking { get; init; }

    public int CompareTo(FixReason? other) => other is null ? 1 : this.Order.CompareTo(other.Order);
}

/// <summary>
///     What <c>/Diagnostics Fix</c> would change, and the channels it can't. Pure: Check reports it and Fix carries it
///     out, so the two agree.
/// </summary>
public sealed record FixPlan(Seq<PlannedEdit> Edits, Seq<BlockedFix> Blocked)
{
    /// <summary>The bits left out of the edits because the bot may not write them (<c>BotWrites.CanWrite</c>).</summary>
    public Seq<TrimmedBit> Trimmed { get; init; }

    /// <summary>Nothing to change.</summary>
    public static FixPlan Empty { get; } = new([], []);

    /// <summary>The distinct channels Fix would change.</summary>
    public int Channels => this.Edits.Map(edit => edit.Channel.Id).Distinct().Count;

    /// <summary>
    ///     Every module's changes, grouped: by where the fix is made (the channel, or a category with every channel
    ///     synced with it, so they stay synced), then by target, into one edit per overwrite, the merge of every change
    ///     to it, whose purposes are all of theirs. A change for a channel the layout doesn't hold is dropped. Groups
    ///     come in the layout's order, categories first, and the other channels are planned against the layout as the
    ///     category edits leave it. Each edit is trimmed to the bits the bot may write in its whole group
    ///     (<c>BotWrites.CanWriteAll</c>), the rest kept as they are and listed in <see cref="Trimmed" />; only edits
    ///     that still change something. A group the bot can't edit all of (<c>Remedies.ForBot</c> isn't
    ///     <c>Automatic</c>) is <see cref="Blocked" /> instead.
    /// </summary>
    [Pure]
    public static FixPlan Of(GuildLayout layout, Seq<ChannelChange> changes)
    {
        var groups = layout.Groups();
        var byHead = changes
            .Choose(change =>
                layout
                    .Channel(change.Channel)
                    .Map(channel => (Group: groups.For(channel), Change: change))
            )
            .Fold(
                HashMap<ChannelId, (Seq<ChannelLayout> Group, Seq<ChannelChange> Changes)>(),
                (all, entry) =>
                {
                    var head = entry
                        .Group.Head.Map(first => first.Channel.Id)
                        .IfNone(entry.Change.Channel);
                    return all.AddOrUpdate(
                        head,
                        all.Find(head)
                            .Map(found => (found.Group, found.Changes.Add(entry.Change)))
                            .IfNone((entry.Group, [entry.Change]))
                    );
                }
            );
        var ordered = toSeq(
                layout
                    .Channels.Map(groups.For)
                    .DistinctBy(group => group.Head.Map(head => head.Channel.Id))
            )
            .Choose(group => group.Head.Bind(head => byHead.Find(head.Channel.Id)));
        var categories = ordered
            .Filter(entry => IsCategoryGroup(entry.Group))
            .Map(entry => Group(layout, entry.Group, entry.Changes));
        var withCategories = layout.Apply(
            categories
                .Bind(group => group.Edits)
                .Map(edit => (edit.Channel.Id, edit.Target, edit.After))
        );
        var planned =
            categories
            + ordered
                .Filter(entry => !IsCategoryGroup(entry.Group))
                .Map(entry => Group(withCategories, entry.Group, entry.Changes));
        return new FixPlan(planned.Bind(group => group.Edits), planned.Bind(group => group.Blocked))
        {
            Trimmed = planned.Bind(group => group.Trimmed),
        };
    }

    /// <summary>
    ///     The layout with the plan's category edits made, which a category's other channels are planned, and
    ///     checked, against.
    /// </summary>
    [Pure]
    public GuildLayout CategoriesApplied(GuildLayout layout)
    {
        var categories = toSet(
            layout
                .Channels.Filter(channel => channel.Channel.Type is DiscordChannelType.Category)
                .Map(channel => channel.Channel.Id)
        );
        return layout.Apply(
            this.Edits.Filter(edit => categories.Contains(edit.FixedAt))
                .Map(edit => (edit.Channel.Id, edit.Target, edit.After))
        );
    }

    [Pure]
    private static bool IsCategoryGroup(Seq<ChannelLayout> group) =>
        group.Head.Exists(head => head.Channel.Type is DiscordChannelType.Category);

    /// <summary>The distinct channels where Fix would change the overwrite for <paramref name="purpose" />.</summary>
    [Pure]
    public int ChannelsFor(FixReason purpose) => this.ChannelIdsFor(purpose).Count;

    /// <summary>The channels <see cref="ChannelsFor" /> counts.</summary>
    [Pure]
    public Seq<ChannelId> ChannelIdsFor(FixReason purpose) =>
        this
            .Edits.Filter(edit => edit.Purposes.Contains(purpose))
            .Map(edit => edit.Channel.Id)
            .Distinct();

    /// <summary>
    ///     The group's edits: the changes merged per target, then each channel's overwrite for that target with the
    ///     merge applied, trimmed to what the bot may write in the whole group; or the group blocked.
    /// </summary>
    [Pure]
    private static (Seq<PlannedEdit> Edits, Seq<BlockedFix> Blocked, Seq<TrimmedBit> Trimmed) Group(
        GuildLayout layout,
        Seq<ChannelLayout> group,
        Seq<ChannelChange> changes
    )
    {
        var head = group.Head.IfNone(() =>
            throw new UnreachableException("A fix group always holds its channel.")
        );
        var bot = new OverwriteTarget.Member(layout.Bot.User.Id);
        var merged = toSeq(
            changes
                .GroupBy(change => change.Target)
                .Select(byTarget => Merge(byTarget.Key, toSeq(byTarget)))
                .OrderBy(change => change.Target == bot ? 0 : 1)
        );
        var edits = group.Bind(channel =>
            merged
                .Map(change =>
                    Edit(
                        channel,
                        head.Channel.Id,
                        change.Target,
                        change.Allow,
                        change.Deny,
                        change.Purposes
                    )
                )
                .Filter(edit => edit.After != edit.Before)
        );
        if (edits.IsEmpty)
            return ([], [], []);

        var remedy = Remedies.ForBot(
            group.Map(channel => (channel.Channel, EffectivePermissions.OfBot(layout, channel)))
        );
        if (remedy is not Remedy.Automatic)
            return (
                [],
                group.Map(channel => new BlockedFix(channel.Channel, head.Channel.Id, remedy)),
                []
            );

        var writable = BotWrites.CanWriteAll(layout, group);
        var trimmed = edits.Bind(edit =>
            toSeq(BotWrites.Changed(edit.Before, edit.After) & ~writable)
                .Map(bit => new TrimmedBit(edit.Channel, edit.FixedAt, bit))
        );
        return (
            edits
                .Map(edit =>
                    edit with
                    {
                        After = BotWrites.Trim(edit.Before, edit.After, writable),
                    }
                )
                .Filter(edit => edit.After != edit.Before),
            [],
            trimmed.Distinct()
        );
    }

    /// <summary>
    ///     Every change to one target as one: the allows joined, the denies joined, the purposes joined. A bit both
    ///     allowed and denied is allowed.
    /// </summary>
    [Pure]
    private static (
        OverwriteTarget Target,
        DiscordPermissions Allow,
        DiscordPermissions Deny,
        Set<FixReason> Purposes
    ) Merge(OverwriteTarget target, Seq<ChannelChange> changes)
    {
        var allow = changes.Fold(DiscordPermissions.None, (all, change) => all | change.Allow);
        var deny =
            changes.Fold(DiscordPermissions.None, (all, change) => all | change.Deny) & ~allow;
        return (target, allow, deny, toSet(changes.Map(change => change.Purpose)));
    }

    [Pure]
    private static PlannedEdit Edit(
        ChannelLayout channel,
        ChannelId fixedAt,
        OverwriteTarget target,
        DiscordPermissions allow,
        DiscordPermissions deny,
        Set<FixReason> purposes
    )
    {
        var before = channel
            .Overwrites.Find(entry => entry.Target == target)
            .Map(entry => entry.Value)
            .IfNone(Overwrite.None);
        return new PlannedEdit(
            channel.Channel,
            fixedAt,
            target,
            before,
            new Overwrite((before.Allowed & ~deny) | allow, (before.Denied & ~allow) | deny),
            purposes
        );
    }
}

/// <summary>A channel Fix would change but can't, and what the moderators must grant first.</summary>
public sealed record BlockedFix(ChannelSnapshot Channel, ChannelId FixedAt, Remedy Remedy);

/// <summary>A bit Fix would write in a channel but may not, so it's left out of the channel's edit.</summary>
/// <param name="FixedAt">Where the change would be made: the channel, or the category it's synced with.</param>
public sealed record TrimmedBit(
    ChannelSnapshot Channel,
    ChannelId FixedAt,
    DiscordPermission Permission
);

/// <summary>One overwrite Fix would write: from what the channel has now to what it should have.</summary>
/// <param name="FixedAt">Where the change is made: the channel, or the category it's synced with.</param>
/// <param name="Purposes">Why: every change merged into this edit.</param>
public sealed record PlannedEdit(
    ChannelSnapshot Channel,
    ChannelId FixedAt,
    OverwriteTarget Target,
    Overwrite Before,
    Overwrite After,
    Set<FixReason> Purposes
)
{
    /// <summary>The bits the edit allows that weren't allowed before.</summary>
    public DiscordPermissions Allowed => this.After.Allowed & ~this.Before.Allowed;

    /// <summary>The bits the edit denies that weren't denied before.</summary>
    public DiscordPermissions Denied => this.After.Denied & ~this.Before.Denied;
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
    FixReason Purpose
);
