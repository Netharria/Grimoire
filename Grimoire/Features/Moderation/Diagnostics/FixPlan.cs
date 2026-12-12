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

/// <summary>
///     What <c>/Diagnostics Fix</c> would change, and the channels it can't. Pure: Check reports it and Fix carries it
///     out, so the two agree.
/// </summary>
public sealed record FixPlan(Seq<PlannedEdit> Edits, Seq<BlockedFix> Blocked)
{
    /// <summary>Nothing to change: Moderation is off.</summary>
    public static FixPlan Empty { get; } = new([], []);

    /// <summary>
    ///     Every text, category, forum, media, voice and stage channel: the bot's member overwrite with
    ///     <c>BotOverwrite.Allows</c> merged in, and, with the mute role present, the mute role's overwrite denying the
    ///     channel's set (a category's: both sets). Only edits that change something. A category and the channels
    ///     synced with it are planned together, category first, with the same edits, so they stay synced; a group the
    ///     bot can't edit all of (<c>Remedies.ForBot</c> isn't <c>Automatic</c>) is <see cref="Blocked" /> instead.
    /// </summary>
    [Pure]
    public static FixPlan Of(GuildLayout layout, MuteRoleState muteRole)
    {
        var groups = layout.Groups();
        var planned = toSeq(layout.Channels
                .Filter(channel => IsCovered(channel.Channel.Type))
                .Map(groups.For)
                .DistinctBy(group => group.Head.Map(head => head.Channel.Id)))
            .Map(group => Group(layout, group, muteRole));
        return new FixPlan(planned.Bind(group => group.Edits), planned.Bind(group => group.Blocked));
    }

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

    /// <summary>The channels <c>/Mutes Refresh</c> sets, and so Fix: every channel a mute or lock acts on.</summary>
    [Pure]
    private static bool IsCovered(DiscordChannelType type) =>
        type is DiscordChannelType.Text or DiscordChannelType.Category or DiscordChannelType.GuildForum
            or DiscordChannelType.GuildMedia or DiscordChannelType.Voice or DiscordChannelType.Stage;

    /// <summary>The group's edits, each channel's from its own overwrites with the head's set; or the group blocked.</summary>
    [Pure]
    private static (Seq<PlannedEdit> Edits, Seq<BlockedFix> Blocked) Group(GuildLayout layout,
        Seq<ChannelLayout> group, MuteRoleState muteRole)
    {
        var head = group.Head.IfNone(() => throw new UnreachableException("A fix group always holds its channel."));
        var set = LockPermissions.SetFor(head.Channel.Type);
        var edits = group.Bind(channel => ChannelEdits(layout, channel, head.Channel.Id, set, muteRole));
        if (edits.IsEmpty)
            return ([], []);

        var remedy = Remedies.ForBot(group.Map(channel =>
            (channel.Channel.Id, ModerationDiagnostics.BotIn(layout, channel))));
        return remedy is Remedy.Automatic
            ? (edits, [])
            : ([], group.Map(channel => new BlockedFix(channel.Channel, head.Channel.Id, remedy)));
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
