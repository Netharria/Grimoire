// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;

namespace Grimoire.UnitTests.Features.Moderation.SpamFilter;

/// <summary>Who's spared and whether the bot can mute (spec 3.7). Pure.</summary>
public sealed class SpamRulesTests
{
    private static MemberSnapshot With(params DiscordPermission[] permissions) =>
        Member(Target, 10) with { Permissions = new DiscordPermissions(permissions) };

    [Theory]
    [InlineData(DiscordPermission.ManageChannels, true)]
    [InlineData(DiscordPermission.Administrator, true)]
    [InlineData(DiscordPermission.ManageMessages, false)] // SPAM-13
    [InlineData(DiscordPermission.SendMessages, false)]
    public void OnlyGuildLevelManageChannels_OrAdministrator_Exempts(DiscordPermission permission, bool exempt)
        => SpamRules.Exempt(With(permission), ownsTheGuild: false).ShouldBe(exempt);

    [Fact]
    public void TheOwner_IsExempt() => SpamRules.Exempt(With(), ownsTheGuild: true).ShouldBeTrue();

    private static RoleSnapshot Role(int position) => new(MuteRole, Guild, "Muted", position, DiscordPermissions.None, false);

    [Theory]
    [InlineData(40, true)]
    [InlineData(50, false)] // at the bot's top role
    [InlineData(60, false)] // SPAM-28
    public void TheBot_CanMute_OnlyBelowItsTopRole(int position, bool canMute)
        => SpamRules.CanMute(TheBot with { Permissions = new DiscordPermissions(DiscordPermission.ManageRoles) },
            Role(position)).ShouldBe(canMute);

    [Fact]
    public void TheBot_WithoutManageRoles_CantMute() // SPAM-27
        => SpamRules.CanMute(TheBot, Role(10)).ShouldBeFalse();

    [Fact]
    public void TheBot_AsAdministrator_CanMute()
        => SpamRules.CanMute(TheBot with { Permissions = new DiscordPermissions(DiscordPermission.Administrator) },
            Role(10)).ShouldBeTrue();
}

/// <summary>How long a spam mute lasts (spec 3.7, OQ-2; KI-63, DD-1).</summary>
public sealed class SpamEscalationTests
{
    [Theory]
    [InlineData(0, "1 Minute")]
    [InlineData(1, "2 Minutes")]
    [InlineData(2, "4 Minutes")]
    [InlineData(10, "1024 Minutes")]
    [InlineData(11, "1 Day")]
    [InlineData(40, "1 Day")]
    [InlineData(-1, "1 Minute")]
    public void TheLength_Doubles_UpToADay(int counted, string length)
        => SpamEscalation.Length(counted).ToString().ShouldBe(length);

    [Fact]
    public void TheCap_IsTheWindow() => SpamEscalation.Cap.Value.ShouldBe(SpamEscalation.Window);

    private static SinRecord Mute(long id, DateTimeOffset at, bool pardoned = false) =>
        new(new SinId(id), SinType.Mute, Target, Guild, new ModerationActor.System(), at, None,
            pardoned ? Some(new SinPardon(new ModeratorId(9), at, None)) : None);

    /// <summary>DD-1, KI-63: a pardoned mute doesn't count; a lapsed one doesn't either.</summary>
    [Fact]
    public void OnlyActiveMutes_Count()
    {
        var mutes = Seq(Mute(1, At.AddHours(-1)), Mute(2, At.AddHours(-2), pardoned: true), Mute(3, At.AddHours(-3)));

        SpamEscalation.Counted(mutes, AutoPardonWindow.Default, At).ShouldBe(2);
        SpamEscalation.Counted(mutes, AutoPardonWindow.Of(TimeSpan.FromMinutes(90)), At).ShouldBe(1);
    }
}

/// <summary>The spam filter's walk up the channel tree (spec 3.7, section 3.4): SPAM-18 to SPAM-23.</summary>
public sealed class SpamFilterOverridesTests
{
    private static readonly ChannelId _category = new(1);
    private static readonly ChannelId _channel = new(2);
    private static readonly ChannelId _thread = new(3);

    private static readonly IReadOnlyDictionary<ChannelId, ChannelId?> _tree =
        new Dictionary<ChannelId, ChannelId?> { [_thread] = _channel, [_channel] = _category, [_category] = null };

    private static SpamFilterOverrides With(params (ChannelId Channel, SpamFilterOverrideOption Option)[] entries) =>
        entries.Aggregate(SpamFilterOverrides.Empty, (overrides, entry) => overrides.With(entry.Channel, entry.Option));

    [Fact]
    public void NoOverride_Filters() => With().Filters(_thread, _tree).ShouldBeTrue();

    [Fact]
    public void ANeverOnTheCategory_StopsIt() // SPAM-20
        => With((_category, SpamFilterOverrideOption.NeverFilter)).Filters(_channel, _tree).ShouldBeFalse();

    [Fact]
    public void TheNearestOverride_Wins() // SPAM-21, SPAM-23
    {
        With((_category, SpamFilterOverrideOption.NeverFilter), (_channel, SpamFilterOverrideOption.AlwaysFilter))
            .Filters(_channel, _tree).ShouldBeTrue();
        With((_channel, SpamFilterOverrideOption.NeverFilter), (_thread, SpamFilterOverrideOption.AlwaysFilter))
            .Filters(_thread, _tree).ShouldBeTrue();
    }

    [Fact]
    public void ANeverOnTheParent_CoversItsThreads() // SPAM-19
        => With((_channel, SpamFilterOverrideOption.NeverFilter)).Filters(_thread, _tree).ShouldBeFalse();

    [Fact]
    public void ALoopInTheTree_Ends()
    {
        var loop = new Dictionary<ChannelId, ChannelId?> { [_channel] = _thread, [_thread] = _channel };

        With().Filters(_channel, loop).ShouldBeTrue();
    }
}
