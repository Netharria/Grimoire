// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Diagnostics.Contracts;

namespace Grimoire.Settings.Domain.Documents;

/// <summary>The channel rules of a settings document: a rule per channel, the nearest one deciding.</summary>
public static class ChannelRules
{
    extension<TDoc>(TDoc document)
        where TDoc : class, IChannelRuleDocument<TDoc>
    {
        /// <summary>The channel's own rule, if it has one.</summary>
        [Pure]
        public Option<ChannelRule> For(ChannelId channel) => document.Channels.Find(channel);

        /// <summary>
        ///     Whether the setting applies in the channel: true unless the nearest rule from the channel up through its
        ///     parents (<see cref="Nearest" />) is Never.
        /// </summary>
        [Pure]
        public bool Applies(
            ChannelId channel,
            IReadOnlyDictionary<ChannelId, ChannelId?> parents
        ) =>
            !Nearest(document.Channels, channel, parents).Exists(rule => rule is ChannelRule.Never);
    }

    /// <summary>Sets the channel's rule, or with <c>None</c> clears it.</summary>
    [Pure]
    public static Map<ChannelId, ChannelRule> With(
        Map<ChannelId, ChannelRule> rules,
        ChannelId channel,
        Option<ChannelRule> rule
    ) => rule.Match(value => rules.AddOrUpdate(channel, value), () => rules.Remove(channel));

    /// <summary>
    ///     The rule nearest the channel, walking up through its parents. It stops after as many steps as there are
    ///     channels, so a loop in the parents can't hang it.
    /// </summary>
    [Pure]
    public static Option<ChannelRule> Nearest(
        Map<ChannelId, ChannelRule> rules,
        ChannelId channel,
        IReadOnlyDictionary<ChannelId, ChannelId?> parents
    )
    {
        ChannelId? current = channel;
        for (var step = 0; current is { } id && step <= parents.Count; step++)
        {
            var found = rules.Find(id);
            if (found.IsSome)
                return found;
            current = parents.GetValueOrDefault(id);
        }

        return None;
    }
}

/// <summary>
///     A channel's rule for a setting that follows the channel hierarchy. No rule means the channel follows its parent.
///     Stored by name in the settings documents: renaming a value needs a migration.
/// </summary>
public enum ChannelRule
{
    /// <summary>The setting applies here, whatever is above.</summary>
    Always,

    /// <summary>The setting doesn't apply here, whatever is above.</summary>
    Never,
}
