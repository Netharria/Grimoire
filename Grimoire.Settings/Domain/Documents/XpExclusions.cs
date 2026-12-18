// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Collections.Frozen;
using System.Text.Json.Serialization;
using Grimoire.Settings.Enums;

namespace Grimoire.Settings.Domain.Documents;

/// <summary>Something that can be left out of XP gain: a channel, a member or a role.</summary>
public abstract record XpTarget
{
    private XpTarget() { }

    public sealed record Channel(ChannelId Id) : XpTarget;

    public sealed record Member(UserId Id) : XpTarget;

    public sealed record Role(RoleId Id) : XpTarget;
}

/// <summary>A channel's XP rule. No rule means the channel follows its parent.</summary>
public enum XpChannelOption
{
    AlwaysEarn,
    NeverEarn
}

/// <summary>
///     The channel rules, members and roles a guild leaves out of XP gain. A channel's rule also covers its threads,
///     and a category's every channel in it without a rule of its own.
/// </summary>
public sealed record XpExclusions : IModuleDocument<XpExclusions>
{
    public Map<ChannelId, XpChannelOption> Channels { get; init; }
    public Set<UserId> Members { get; init; }
    public Set<RoleId> Roles { get; init; }

    /// <summary>Every channel with a Never earn rule, member and role, as an unordered set.</summary>
    [JsonIgnore]
    public IReadOnlySet<XpTarget> Targets
        => Enumerable.Select(NeverEarning(), XpTarget (id) => new XpTarget.Channel(id))
            .Concat(Enumerable.Select(Members, XpTarget (id) => new XpTarget.Member(id)))
            .Concat(Enumerable.Select(Roles, XpTarget (id) => new XpTarget.Role(id)))
            .ToFrozenSet();

    public static SettingsDocument Kind => SettingsDocument.XpExclusions;
    public static XpExclusions Empty { get; } = new();
    public static Module Module => Module.Leveling;

    /// <summary>The channels with a Never earn rule, in id order.</summary>
    public IEnumerable<ChannelId> NeverEarning()
        => Channels.Pairs.Where(pair => pair.Value is XpChannelOption.NeverEarn).Select(pair => pair.Key);

    public Option<XpChannelOption> For(ChannelId channel) => Channels.Find(channel);

    /// <summary>Sets the channel's rule, or with <c>None</c> clears it.</summary>
    public XpExclusions With(ChannelId channel, Option<XpChannelOption> option)
        => this with { Channels = ChannelOverrides.With(Channels, channel, option) };

    public bool Excludes(XpTarget target)
        => target switch
        {
            XpTarget.Channel channel => For(channel.Id) == XpChannelOption.NeverEarn,
            XpTarget.Member member => Members.Contains(member.Id),
            XpTarget.Role role => Roles.Contains(role.Id),
            _ => throw new InvariantViolationException($"Unknown XP target {target.GetType().Name}.")
        };

    /// <summary>Whether a member, by themselves or one of their roles, is left out. Channels don't count.</summary>
    public bool ExcludesMember(UserId member, IEnumerable<RoleId> roles)
        => Members.Contains(member) || roles.Any(Roles.Contains);

    /// <summary>
    ///     Whether the message is left out: its channel or any channel above it (a thread's channel, a channel's
    ///     category), its author, or one of their roles.
    /// </summary>
    /// <param name="parents">Each channel's parent, from the message's channel up.</param>
    public bool ExcludesMessage(UserId member, IEnumerable<RoleId> roles, ChannelId channel,
        IReadOnlyDictionary<ChannelId, ChannelId?> parents)
        => ExcludesChannel(channel, parents) || ExcludesMember(member, roles);

    /// <summary>
    ///     Whether the channel is left out: the first rule from the channel up through its parents decides, and with
    ///     none it earns. Stops as <see cref="MessageLogOverrides.ShouldLog" /> does.
    /// </summary>
    public bool ExcludesChannel(ChannelId channel, IReadOnlyDictionary<ChannelId, ChannelId?> parents)
        => ChannelOverrides.Nearest(Channels, channel, parents)
            .Exists(option => option is XpChannelOption.NeverEarn);

    /// <summary>Leaves the targets out. Returns only the ones that weren't already left out.</summary>
    public (XpExclusions Document, IReadOnlySet<XpTarget> Added) Add(IEnumerable<XpTarget> targets)
    {
        var added = targets.Where(target => !Excludes(target)).ToFrozenSet();
        return (added.Aggregate(this, (document, target) => document.With(target, true)), added);
    }

    /// <summary>Lets the targets earn XP again. Returns only the ones that were left out.</summary>
    public (XpExclusions Document, IReadOnlySet<XpTarget> Removed) Remove(IEnumerable<XpTarget> targets)
    {
        var removed = targets.Where(Excludes).ToFrozenSet();
        return (removed.Aggregate(this, (document, target) => document.With(target, false)), removed);
    }

    private XpExclusions With(XpTarget target, bool excluded)
        => target switch
        {
            XpTarget.Channel channel => With(channel.Id,
                excluded ? Some(XpChannelOption.NeverEarn) : Option<XpChannelOption>.None),
            XpTarget.Member member => this with
            {
                Members = excluded ? Members.AddOrUpdate(member.Id) : Members.Remove(member.Id)
            },
            XpTarget.Role role => this with { Roles = excluded ? Roles.AddOrUpdate(role.Id) : Roles.Remove(role.Id) },
            _ => throw new InvariantViolationException($"Unknown XP target {target.GetType().Name}.")
        };
}
