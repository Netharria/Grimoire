// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Documents;

namespace Grimoire.UnitTests.SettingsLayer.Domain;

/// <summary>The channel rules the three hierarchical settings share: setting a rule and finding the nearest one.</summary>
public sealed class ChannelRulesTests
{
    private static readonly ChannelId _category = new(1);
    private static readonly ChannelId _channel = new(2);
    private static readonly ChannelId _thread = new(3);

    private static readonly Dictionary<ChannelId, ChannelId?> _parents = new()
    {
        [_thread] = _channel,
        [_channel] = _category,
        [_category] = null,
    };

    [Fact]
    public void With_SetsReplacesAndClears()
    {
        var set = ChannelRules.With([], _channel, ChannelRule.Never);
        set.Find(_channel).ShouldBe(Some(ChannelRule.Never));

        ChannelRules
            .With(set, _channel, ChannelRule.Always)
            .Find(_channel)
            .ShouldBe(Some(ChannelRule.Always));
        ChannelRules.With(set, _channel, None).IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void TheNearestRule_Wins()
    {
        var rules = Map((_category, ChannelRule.Never), (_channel, ChannelRule.Always));

        ChannelRules.Nearest(rules, _thread, _parents).ShouldBe(Some(ChannelRule.Always));
        ChannelRules.Nearest(rules, _category, _parents).ShouldBe(Some(ChannelRule.Never));
    }

    [Fact]
    public void WithNoRuleAbove_ItIsNone() =>
        ChannelRules
            .Nearest(Map((_thread, ChannelRule.Never)), _channel, _parents)
            .IsNone.ShouldBeTrue();

    [Fact]
    public void AChannelMissingFromTheParents_IsCheckedAlone() =>
        ChannelRules
            .Nearest(Map((new ChannelId(9), ChannelRule.Never)), new ChannelId(9), _parents)
            .ShouldBe(Some(ChannelRule.Never));

    /// <summary>Discord can't make a loop, but the walk is total: it stops after as many steps as there are channels.</summary>
    [Fact]
    public void ALoopInTheParents_Stops()
    {
        var loop = new Dictionary<ChannelId, ChannelId?>
        {
            [_channel] = _thread,
            [_thread] = _channel,
        };

        ChannelRules
            .Nearest(Map((_category, ChannelRule.Never)), _channel, loop)
            .IsNone.ShouldBeTrue();
    }
}
