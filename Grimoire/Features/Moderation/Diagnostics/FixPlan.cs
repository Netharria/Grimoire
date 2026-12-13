// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.


using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Moderation.Diagnostics;

/// <summary>Why <c>/Diagnostics Fix</c> changes an overwrite.</summary>
public enum FixPurpose
{
    /// <summary>The mute role's overwrite, denying what a muted member mustn't do in the channel.</summary>
    MuteRoleDeny,

    /// <summary>The bot's own member overwrite, allowing what it needs to lock and to reply.</summary>
    BotOverwrite
}

/// <summary>One overwrite Fix would write: from what the channel has now to what it should have.</summary>
/// <param name="FixedAt">Where the change is made: the channel, or the category it's synced with.</param>
public sealed record PlannedEdit(
    ChannelSnapshot Channel,
    ChannelId FixedAt,
    OverwriteTarget Target,
    Overwrite Before,
    Overwrite After,
    FixPurpose Purpose);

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

    /// <summary>Nothing to change: Moderation is off.</summary>
    public static FixPlan Empty { get; } = new([], []);

    /// <summary>
    ///     Every text, category, forum, media, voice and stage channel: the bot's member overwrite with
    ///     <c>BotOverwrite.Allows</c> merged in, and, with the mute role present, the mute role's overwrite denying the
    ///     channel's set (a category's: both sets). Categories, each with its synced channels, are planned first, and
    ///     the other channels against the layout as those edits leave it. Each edit is trimmed to the bits the bot may write in its whole
    ///     group (<c>BotNeeds.CanWriteAll</c>), the rest kept as they are and listed in <see cref="Trimmed" />; only
    ///     edits that still change something. A category and the channels synced with it are planned together,
    ///     category first, with the same edits, so they stay synced; a group the bot can't edit all of
    ///     (<c>Remedies.ForBot</c> isn't <c>Automatic</c>) is <see cref="Blocked" /> instead.
    /// </summary>
    [Pure]
    public static FixPlan Of(GuildLayout layout, MuteRoleState muteRole)
    {
        var groups = layout.Groups();
        var all = toSeq(layout.Channels
            .Filter(channel => IsCovered(channel.Channel.Type))
            .Map(groups.For)
            .DistinctBy(group => group.Head.Map(head => head.Channel.Id)));
        var categories = all.Filter(IsCategoryGroup).Map(group => Group(layout, group, muteRole));
        var withCategories = layout.Apply(categories.Bind(group => group.Edits)
            .Map(edit => (edit.Channel.Id, edit.Target, edit.After)));
        var planned = categories + all.Filter(group => !IsCategoryGroup(group))
            .Map(group => Group(withCategories, group, muteRole));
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
    public int ChannelsFor(FixPurpose purpose) =>
        this.Edits.Filter(edit => edit.Purpose == purpose).Map(edit => edit.Channel.Id).Distinct().Count;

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
            .Filter(edit => edit.Purpose is FixPurpose.MuteRoleDeny
                            && ModerationDiagnostics.IsMuteChecked(edit.Channel.Type)
                            && !leaking.Contains(edit.Channel.Id))
            .Map(edit => edit.Channel.Id)
            .Distinct();
    }

    /// <summary>The channels Fix sets: every channel a mute or lock acts on.</summary>
    [Pure]
    private static bool IsCovered(DiscordChannelType type) =>
        type is DiscordChannelType.Text or DiscordChannelType.Category or DiscordChannelType.GuildForum
            or DiscordChannelType.GuildMedia or DiscordChannelType.Voice or DiscordChannelType.Stage;

    /// <summary>
    ///     The group's edits, each channel's from its own overwrites with the head's set, trimmed to what the bot may
    ///     write in the whole group; or the group blocked.
    /// </summary>
    [Pure]
    private static (Seq<PlannedEdit> Edits, Seq<BlockedFix> Blocked, Seq<TrimmedBit> Trimmed) Group(
        GuildLayout layout, Seq<ChannelLayout> group, MuteRoleState muteRole)
    {
        var head = group.Head.IfNone(() => throw new UnreachableException("A fix group always holds its channel."));
        var set = LockPermissions.SetFor(head.Channel.Type);
        var edits = group.Bind(channel => ChannelEdits(layout, channel, head.Channel.Id, set, muteRole));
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

    [Pure]
    private static Seq<PlannedEdit> ChannelEdits(GuildLayout layout, ChannelLayout channel, ChannelId fixedAt,
        DiscordPermissions set, MuteRoleState muteRole)
    {
        var bot = new OverwriteTarget.Member(layout.Bot.User.Id);
        var botBefore = Current(channel, bot);
        var botEdit = new PlannedEdit(channel.Channel, fixedAt, bot, botBefore, BotOverwrite.Merge(botBefore),
            FixPurpose.BotOverwrite);
        var muteEdit = muteRole is MuteRoleState.Present(var role)
            ? Some(MuteEdit(channel, fixedAt, new OverwriteTarget.Role(role.Id), set))
            : None;
        return (botEdit.Cons(muteEdit.ToSeq())).Filter(edit => edit.After != edit.Before);
    }

    [Pure]
    private static PlannedEdit MuteEdit(ChannelLayout channel, ChannelId fixedAt, OverwriteTarget mute,
        DiscordPermissions set)
    {
        var before = Current(channel, mute);
        return new PlannedEdit(channel.Channel, fixedAt, mute, before,
            new Overwrite(before.Allowed & ~set, before.Denied | set), FixPurpose.MuteRoleDeny);
    }

    [Pure]
    private static Overwrite Current(ChannelLayout channel, OverwriteTarget target) =>
        channel.Overwrites.Find(entry => entry.Target == target).Map(entry => entry.Value).IfNone(Overwrite.None);
}
