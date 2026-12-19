// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Leveling;
using Grimoire.Features.Leveling.Ignores;
using Grimoire.Features.Shared.ChannelRules;
using Grimoire.Features.Shared.ListEditor;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Leveling.LevelingFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Leveling.Ignores;

public sealed class IgnoreTests
{
    private const ulong UserIdValue = 323456789012345678;

    private static readonly XpTarget _user = new XpTarget.Member(new UserId(UserIdValue));

    private readonly TestEnv _env = Seeded(new TestEnv());

    private static ModeratorCall TheCall => ModeratorCall.Of(Slash("Ignore View"), Call()).ShouldSucceed();

    private static XpExclusions Rules(params (ChannelId Channel, XpChannelOption Option)[] rules) =>
        rules.Aggregate(XpExclusions.Empty, (document, rule) => document.With(rule.Channel, rule.Option));

    [Fact]
    public void TheView_ListsChannelRules_ThenEachKindById_AndLeavesOutEmptySections()
    {
        var exclusions = XpExclusions.Empty.Add([_user, new XpTarget.Member(new UserId(5))]).Document;

        var reply = LevelingEmbeds.Ignores(exclusions, ["<#1> · ✖ Never earn"]);

        reply.Embed.Author!.Name.ShouldBe(LevelingEmbeds.IgnoresTitle);
        reply.Embed.Description.ShouldBe($"**Channels**\n<#1> · ✖ Never earn\n\n**Users**\n<@5>\n<@{UserIdValue}>");
    }

    [Fact]
    public void TheView_WithNothing_SaysSo()
        => LevelingEmbeds.Ignores(XpExclusions.Empty, []).Embed.Description.ShouldBe(LevelingEmbeds.NoIgnores);

    [Fact]
    public void TheView_WithHundredsOfItems_IsPaged()
    {
        var many = XpExclusions.Empty.Add(Enumerable.Range(1, 400)
            .Select(XpTarget (id) => new XpTarget.Member(new UserId(100_000_000_000_000_000UL + (ulong)id)))).Document;

        LevelingEmbeds.Ignores(many, []).FollowUps.IsEmpty.ShouldBeFalse();
    }

    [Fact]
    public void TheView_OrdersRolesById()
    {
        var exclusions = XpExclusions.Empty.Add([
            new XpTarget.Role(new RoleId(7)), new XpTarget.Role(new RoleId(6))
        ]).Document;

        LevelingEmbeds.Ignores(exclusions, []).Embed.Description.ShouldBe("**Roles**\n<@&6>\n<@&7>");
    }

    [Fact]
    public async Task ViewIgnores_ShowsTheChannelRulesAsTheTree()
    {
        this._env.Discord
            .Has(new ChannelSnapshot(Category, Guild, "staff", DiscordChannelType.Category, None))
            .Has(new ChannelSnapshot(General, Guild, "general", DiscordChannelType.Text, Category));
        this._env.Settings.Has(Guild,
            Rules((Category, XpChannelOption.NeverEarn), (General, XpChannelOption.AlwaysEarn)));

        var reply = await this._env.Run(ViewIgnores<GrimoireRuntime>.Run(TheCall)).ShouldSucceed();

        reply.Embed.Description.ShouldBe($"**Channels**\n📁 <#{Category}> · ✖ Never earn\n"
                                         + $"└ <#{General}> · ✔ Always earn");
    }

    [Fact]
    public void TheChannelRules_ReadAndWriteXpOptions()
    {
        var set = XpIgnoreEditors.Channels;
        var document = set.With(XpExclusions.Empty, General, RuleOption.Always);

        document.Channels.Find(General).ShouldBe(Some(XpChannelOption.AlwaysEarn));
        set.Rules(document).Find(General).ShouldBe(Some(RuleOption.Always));
        set.With(document, General, None).ShouldBe(XpExclusions.Empty);
    }

    [Fact]
    public void TheMembersList_AddsAndRemoves_ReturningOnlyWhatChanged_InTheOrderPicked()
    {
        var set = XpIgnoreEditors.Members;
        var start = XpExclusions.Empty.Add([new XpTarget.Role(Bronze)]).Document;
        Seq<ListTarget> picked = [new ListTarget.Member(Earner), new ListTarget.Role(Bronze)];

        var (added, newlyAdded) = set.Add(start, picked);
        var (removed, gone) = set.Remove(added, [new ListTarget.Role(Silver), new ListTarget.Member(Earner)]);

        newlyAdded.ShouldBe([new ListTarget.Member(Earner)]);
        set.Items(added).ShouldBe([new ListTarget.Role(Bronze), new ListTarget.Member(Earner)]);
        gone.ShouldBe([new ListTarget.Member(Earner)]);
        removed.ShouldBe(start);
    }

    [Fact]
    public void TheTabs_SwitchBetweenTheTwoEditors_WithTheShownOneDisabled()
    {
        var onChannels = XpIgnoreEditors.Channels.Tabs(0);
        var onMembers = XpIgnoreEditors.Members.Tabs(0);

        onChannels.Map(button => (button.CustomId, button.Disabled))
            .ShouldBe([("xpch:tab:0", true), ("xpm:page:0", false)]);
        onMembers.Map(button => (button.CustomId, button.Disabled))
            .ShouldBe([("xpch:page:0", false), ("xpm:tab:0", true)]);
    }

    [Fact]
    public void TheRoutes_AnswerBothEditors_WithLevelingsGateAndManageServer()
    {
        var channels = XpIgnoreRoutes<GrimoireRuntime>.Of(new InteractionId("xpch", "never", "0")).ShouldBeSome();
        var members = XpIgnoreRoutes<GrimoireRuntime>.Of(new InteractionId("xpm", "add", "2")).ShouldBeSome();

        (channels.Name, channels.Gate, channels.Requires)
            .ShouldBe(("xp_channels.never", Grimoire.Settings.Enums.Module.Leveling, DiscordPermission.ManageGuild));
        members.Name.ShouldBe("xp_members.add");
        XpIgnoreRoutes<GrimoireRuntime>.Of(new InteractionId("xpch", "tab", "0")).IsNone.ShouldBeTrue();
        XpIgnoreRoutes<GrimoireRuntime>.Of(new InteractionId("spam", "never", "0")).IsNone.ShouldBeTrue();
    }
}
