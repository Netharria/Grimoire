// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;

namespace Grimoire.UnitTests.SettingsLayer.Domain;

/// <summary>
///     What each collection change does and reports.
/// </summary>
public sealed class CollectionChangeTests
{
    private static readonly RoleId _role = new(1);
    private static readonly RewardMessage _message = RewardMessage.FromDatabase("Well done");

    private static readonly UserId _member = new(20);
    private static readonly RoleId _excludedRole = new(30);
    private static readonly ChannelId _channel = new(10);

    private static readonly ChannelId _category = new(1);
    private static readonly ChannelId _text = new(2);
    private static readonly ChannelId _thread = new(3);

    private static readonly Dictionary<ChannelId, ChannelId?> _parents = new()
    {
        [_category] = null,
        [_text] = _category,
        [_thread] = _text,
    };

    [Fact]
    public void ARewardForANewRole_IsAdded()
    {
        var (rewards, change) = LevelRewards.Empty.Set(
            new RewardEntry(_role, Level.FromDatabase(5), None)
        );

        change.ShouldBeOfType<RewardChange.Added>();
        rewards.Entries.ShouldBe([new RewardEntry(_role, Level.FromDatabase(5), None)]);
    }

    [Fact]
    public void ARewardAtAnotherLevel_IsMoved_AndSaysFromWhere()
    {
        var start = LevelRewards
            .Empty.Set(new RewardEntry(_role, Level.FromDatabase(3), None))
            .Document;

        var (rewards, change) = start.Set(new RewardEntry(_role, Level.FromDatabase(5), _message));

        change.ShouldBe(new RewardChange.Moved(Level.FromDatabase(3)));
        rewards.Entries.ShouldBe([new RewardEntry(_role, Level.FromDatabase(5), _message)]);
    }

    [Fact]
    public void ARewardWithANewMessage_AtTheSameLevel_IsAMessageChange()
    {
        var start = LevelRewards
            .Empty.Set(new RewardEntry(_role, Level.FromDatabase(5), None))
            .Document;

        var (rewards, change) = start.Set(new RewardEntry(_role, Level.FromDatabase(5), _message));

        change.ShouldBeOfType<RewardChange.MessageChanged>();
        rewards.Roles.Find(_role).ShouldBe(Some(new Reward(Level.FromDatabase(5), _message)));
    }

    [Fact]
    public void TheRewardAlreadySet_IsUnchanged()
    {
        var start = LevelRewards
            .Empty.Set(new RewardEntry(_role, Level.FromDatabase(5), _message))
            .Document;

        var (rewards, change) = start.Set(new RewardEntry(_role, Level.FromDatabase(5), _message));

        change.ShouldBeOfType<RewardChange.Unchanged>();
        rewards.ShouldBe(start);
    }

    [Fact]
    public void RemovingRewards_ReturnsOnlyTheRolesThatHadOne()
    {
        var start = LevelRewards
            .Empty.Set(new RewardEntry(_role, Level.FromDatabase(5), None))
            .Document;

        var (rewards, removed) = start.Remove([_role, new RoleId(2)]);

        removed.ShouldBe(toSet([_role]));
        rewards.ShouldBe(LevelRewards.Empty);
        start.Remove([new RoleId(2)]).Removed.ShouldBeEmpty();
    }

    private static XpExclusions Excluding(params XpTarget[] targets) =>
        XpExclusions.Empty.Add(targets).Document;

    private static IReadOnlySet<RoleId> Roles(params RoleId[] roles) => new HashSet<RoleId>(roles);

    [Fact]
    public void AddingExclusions_ReturnsOnlyTheNewOnes()
    {
        var start = Excluding(new XpTarget.Member(_member));

        var (exclusions, added) = start.Add([
            new XpTarget.Member(_member),
            new XpTarget.Channel(_channel),
        ]);

        added.ShouldBe([new XpTarget.Channel(_channel)]);
        exclusions.Targets.ShouldBe(
            [new XpTarget.Member(_member), new XpTarget.Channel(_channel)],
            true
        );
    }

    [Fact]
    public void RemovingExclusions_ReturnsOnlyTheOnesThatWereExcluded()
    {
        var start = Excluding(new XpTarget.Member(_member), new XpTarget.Role(_excludedRole));

        var (exclusions, removed) = start.Remove([
            new XpTarget.Member(_member),
            new XpTarget.Channel(_channel),
        ]);

        removed.ShouldBe([new XpTarget.Member(_member)]);
        exclusions.Targets.ShouldBe([new XpTarget.Role(_excludedRole)]);
    }

    [Fact]
    public void AMessage_IsExcludedByItsChannel_ItsParent_ItsMember_OrARole()
    {
        var exclusions = Excluding(
            new XpTarget.Channel(_channel),
            new XpTarget.Member(_member),
            new XpTarget.Role(_excludedRole)
        );
        IReadOnlySet<RoleId> noRoles = new HashSet<RoleId>();
        var other = new UserId(99);
        var none = new Dictionary<ChannelId, ChannelId?>();
        var inThread = new Dictionary<ChannelId, ChannelId?>
        {
            [new ChannelId(11)] = _channel,
            [_channel] = null,
        };

        exclusions.ExcludesMessage(other, noRoles, _channel, none).ShouldBeTrue();
        exclusions.ExcludesMessage(other, noRoles, new ChannelId(11), inThread).ShouldBeTrue();
        exclusions.ExcludesMessage(_member, noRoles, new ChannelId(11), none).ShouldBeTrue();
        exclusions
            .ExcludesMessage(other, Roles(_excludedRole), new ChannelId(11), none)
            .ShouldBeTrue();
        exclusions
            .ExcludesMessage(
                other,
                Roles(new RoleId(31)),
                new ChannelId(11),
                new Dictionary<ChannelId, ChannelId?> { [new ChannelId(11)] = new ChannelId(12) }
            )
            .ShouldBeFalse();
    }

    [Fact]
    public void AnExcludedCategory_CoversItsChannels_AndTheirThreads()
    {
        var exclusions = Excluding(new XpTarget.Channel(_category));
        IReadOnlySet<RoleId> noRoles = new HashSet<RoleId>();

        exclusions.ExcludesMessage(_member, noRoles, _text, _parents).ShouldBeTrue();
        exclusions.ExcludesMessage(_member, noRoles, _thread, _parents).ShouldBeTrue();
    }

    [Fact]
    public void AnExcludedChannel_DoesNotCoverItsCategory_OrAChannelInAnotherCategory()
    {
        var exclusions = Excluding(new XpTarget.Channel(_text));
        var elsewhere = new Dictionary<ChannelId, ChannelId?>
        {
            [new ChannelId(50)] = new ChannelId(51),
        };

        exclusions.ExcludesChannel(_category, _parents).ShouldBeFalse();
        exclusions.ExcludesChannel(new ChannelId(50), elsewhere).ShouldBeFalse();
        exclusions.ExcludesChannel(_thread, _parents).ShouldBeTrue();
    }

    [Fact]
    public void AnAlwaysEarnChannel_InANeverEarnCategory_Earns_WithItsThreads_AndNothingElseInTheCategory()
    {
        var exclusions = XpExclusions
            .Empty.With(_category, ChannelRule.Never)
            .With(_text, ChannelRule.Always);
        var sibling = new ChannelId(70);
        var parents = new Dictionary<ChannelId, ChannelId?>(_parents) { [sibling] = _category };

        exclusions.ExcludesChannel(_text, parents).ShouldBeFalse();
        exclusions.ExcludesChannel(_thread, parents).ShouldBeFalse();
        exclusions.ExcludesChannel(sibling, parents).ShouldBeTrue();
        exclusions.ExcludesChannel(_category, parents).ShouldBeTrue();
    }

    [Fact]
    public void ANeverEarnThread_InAnAlwaysEarnChannel_IsExcluded_AndTheChannelIsNot()
    {
        var exclusions = XpExclusions
            .Empty.With(_category, ChannelRule.Never)
            .With(_text, ChannelRule.Always)
            .With(_thread, ChannelRule.Never);

        exclusions.ExcludesChannel(_thread, _parents).ShouldBeTrue();
        exclusions.ExcludesChannel(_text, _parents).ShouldBeFalse();
    }

    [Fact]
    public void AnAlwaysEarnRule_IsNotAnExclusion()
    {
        var exclusions = XpExclusions.Empty.With(_channel, ChannelRule.Always);

        exclusions.Excludes(new XpTarget.Channel(_channel)).ShouldBeFalse();
        exclusions.Targets.ShouldBeEmpty();
        exclusions.NeverEarning().ShouldBeEmpty();
    }

    [Fact]
    public void AParentLoop_EndsTheWalk()
    {
        var loop = new Dictionary<ChannelId, ChannelId?>
        {
            [new ChannelId(60)] = new ChannelId(61),
            [new ChannelId(61)] = new ChannelId(60),
        };

        Excluding(new XpTarget.Channel(_channel))
            .ExcludesChannel(new ChannelId(60), loop)
            .ShouldBeFalse();
    }

    [Fact]
    public void AMember_IsExcludedByThemselvesOrARole_NeverByAChannel()
    {
        var exclusions = Excluding(
            new XpTarget.Channel(new ChannelId(_member.Value)),
            new XpTarget.Role(_excludedRole)
        );

        exclusions.ExcludesMember(_member, Roles()).ShouldBeFalse();
        exclusions.ExcludesMember(_member, Roles(_excludedRole)).ShouldBeTrue();
        Excluding(new XpTarget.Member(_member)).ExcludesMember(_member, Roles()).ShouldBeTrue();
    }

    [Fact]
    public void Excludes_ChecksEachKindOfTarget()
    {
        var exclusions = Excluding(
            new XpTarget.Channel(_channel),
            new XpTarget.Member(_member),
            new XpTarget.Role(_excludedRole)
        );

        exclusions.Excludes(new XpTarget.Channel(_channel)).ShouldBeTrue();
        exclusions.Excludes(new XpTarget.Member(_member)).ShouldBeTrue();
        exclusions.Excludes(new XpTarget.Role(_excludedRole)).ShouldBeTrue();
        exclusions.Excludes(new XpTarget.Role(new RoleId(_member.Value))).ShouldBeFalse();
    }

    [Fact]
    public void IgnoringDiagnosticsTargets_ReturnsOnlyTheNewOnes_InTheOrderGiven()
    {
        var start = DiagnosticsIgnoreList
            .Empty.Add([new DiagnosticsTarget.Role(new RoleId(5))])
            .Document;

        var (ignores, added) = start.Add([
            new DiagnosticsTarget.Member(new UserId(9)),
            new DiagnosticsTarget.Role(new RoleId(5)),
            new DiagnosticsTarget.Role(new RoleId(1)),
            new DiagnosticsTarget.Member(new UserId(9)),
        ]);

        added.ShouldBe([
            new DiagnosticsTarget.Member(new UserId(9)),
            new DiagnosticsTarget.Role(new RoleId(1)),
        ]);
        ignores.Ignores(new DiagnosticsTarget.Role(new RoleId(1))).ShouldBeTrue();
        ignores.Targets.Count.ShouldBe(3);
    }

    [Fact]
    public void UnignoringDiagnosticsTargets_ReturnsOnlyTheOnesThatWereIgnored()
    {
        var start = DiagnosticsIgnoreList
            .Empty.Add([
                new DiagnosticsTarget.Role(new RoleId(5)),
                new DiagnosticsTarget.Member(new UserId(9)),
            ])
            .Document;

        var (ignores, removed) = start.Remove([
            new DiagnosticsTarget.Member(new UserId(9)),
            new DiagnosticsTarget.Member(new UserId(10)),
        ]);

        removed.ShouldBe([new DiagnosticsTarget.Member(new UserId(9))]);
        ignores.Targets.ShouldBe([new DiagnosticsTarget.Role(new RoleId(5))]);
    }

    [Fact]
    public void UnignoringADiagnosticsRole_RemovesOnlyThatRole()
    {
        var start = DiagnosticsIgnoreList
            .Empty.Add([
                new DiagnosticsTarget.Role(new RoleId(5)),
                new DiagnosticsTarget.Role(new RoleId(6)),
            ])
            .Document;

        var (ignores, removed) = start.Remove([new DiagnosticsTarget.Role(new RoleId(5))]);

        removed.ShouldBe([new DiagnosticsTarget.Role(new RoleId(5))]);
        ignores.Targets.ShouldBe([new DiagnosticsTarget.Role(new RoleId(6))]);
    }

    [Fact]
    public void WithNone_ClearsTheOverride_AndSettingTheSameValueChangesNothing()
    {
        var overrides = MessageLogOverrides.Empty.With(_text, ChannelRule.Never);

        overrides.For(_text).ShouldBe(Some(ChannelRule.Never));
        overrides.With(_text, None).ShouldBe(MessageLogOverrides.Empty);
        overrides.With(_text, ChannelRule.Never).ShouldBe(overrides);
        SpamFilterOverrides
            .Empty.With(_text, ChannelRule.Never)
            .With(_text, None)
            .ShouldBe(SpamFilterOverrides.Empty);
    }

    [Fact]
    public void WithNoOverrideAnywhere_AMessageIsLogged() =>
        MessageLogOverrides.Empty.ShouldLog(_thread, _parents).ShouldBeTrue();

    [Theory]
    [InlineData(1UL, false)]
    [InlineData(2UL, false)]
    [InlineData(3UL, false)]
    public void AnOverride_OnTheChannelOrAnyParent_Decides(ulong where, bool expected) =>
        MessageLogOverrides
            .Empty.With(new ChannelId(where), ChannelRule.Never)
            .ShouldLog(_thread, _parents)
            .ShouldBe(expected);

    [Fact]
    public void TheNearestOverride_Wins()
    {
        var overrides = MessageLogOverrides
            .Empty.With(_category, ChannelRule.Never)
            .With(_text, ChannelRule.Always);

        overrides.ShouldLog(_thread, _parents).ShouldBeTrue();
        overrides.With(_thread, ChannelRule.Never).ShouldLog(_thread, _parents).ShouldBeFalse();
    }

    [Fact]
    public void AChannelMissingFromTheMap_IsItsOwnRoot() =>
        MessageLogOverrides
            .Empty.With(_category, ChannelRule.Never)
            .ShouldLog(new ChannelId(50), _parents)
            .ShouldBeTrue();

    /// <summary>The walk reaches the last parent in the map: one step per entry, plus the channel itself.</summary>
    [Fact]
    public void AnOverride_OnTheLastParent_IsReached()
    {
        Dictionary<ChannelId, ChannelId?> parents = new() { [_thread] = _text };

        MessageLogOverrides
            .Empty.With(_text, ChannelRule.Never)
            .ShouldLog(_thread, parents)
            .ShouldBeFalse();
    }

    /// <summary>Discord can't make a loop, but the walk is total: it stops, then logs as with no override.</summary>
    [Fact]
    public void ALoopInTheParents_Stops_AndLogs()
    {
        Dictionary<ChannelId, ChannelId?> loop = new() { [_text] = _thread, [_thread] = _text };

        MessageLogOverrides
            .Empty.With(_category, ChannelRule.Never)
            .ShouldLog(_thread, loop)
            .ShouldBeTrue();
    }

    [Fact]
    public void Ids_OrderByTheirValue()
    {
        new ChannelId(9).CompareTo(new ChannelId(10)).ShouldBeLessThan(0);
        new RoleId(10).CompareTo(new RoleId(9)).ShouldBeGreaterThan(0);
        new UserId(5).CompareTo(new UserId(5)).ShouldBe(0);
        new GuildId(ulong.MaxValue).CompareTo(new GuildId(1)).ShouldBeGreaterThan(0);
    }
}
