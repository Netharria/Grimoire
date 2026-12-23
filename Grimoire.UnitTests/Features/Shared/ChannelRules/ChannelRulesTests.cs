// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Logging.Settings;
using Grimoire.Features.Shared.ChannelRules;
using Grimoire.Features.Shared.Editors;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared.ChannelRules;

/// <summary>The shared channel rules editor, through the message log's description.</summary>
public sealed class ChannelRulesTests
{
    private static readonly ChannelId Staff = new(100);
    private static readonly ChannelId Appeals = new(101);
    private static readonly ChannelId ModChat = new(102);
    private static readonly ChannelId Events = new(200);
    private static readonly ChannelId EventChat = new(201);
    private static readonly ChannelId Loose = new(300);
    private static readonly ChannelId Thread = new(400);

    private static readonly Seq<ChannelSnapshot> _channels =
    [
        Channel(Loose, DiscordChannelType.Text, None),
        Channel(Staff, DiscordChannelType.Category, None),
        Channel(Appeals, DiscordChannelType.Text, Staff),
        Channel(ModChat, DiscordChannelType.Text, Staff),
        Channel(Events, DiscordChannelType.Category, None),
        Channel(EventChat, DiscordChannelType.Text, Events),
    ];

    private static readonly ChannelRuleSet<MessageLogOverrides> Set = MessageLogChannels.Rules;
    private static readonly RuleWords Words = Set.Words;

    private readonly TestEnv _env = new();

    public ChannelRulesTests()
    {
        Seed(this._env.Discord);
        foreach (var channel in _channels)
            this._env.Discord.Has(channel);
    }

    private static GuildLayout Layout =>
        new(Guild, [], _channels.Map(channel => new ChannelLayout(channel, [])), TheBot);

    private static ModeratorCall TheCall =>
        ModeratorCall.Of(Slash("interaction"), Call()).ShouldSucceed();

    private MessageLogOverrides Stored =>
        this
            ._env.Settings.Versions<MessageLogOverrides>(Guild)
            .Last.Map(version => version.Document)
            .IfNone(MessageLogOverrides.Empty);

    private static ChannelSnapshot Channel(
        ChannelId id,
        DiscordChannelType type,
        Option<ChannelId> parent
    ) => new(id, Guild, $"c{id}", type, parent);

    private static Map<ChannelId, ChannelRule> Rules(
        params (ChannelId Channel, ChannelRule Option)[] rules
    ) => toMap(rules);

    private static string Text(DiscordInteractionResponseBuilder message, int index) =>
        message.Components.OfType<DiscordTextDisplayComponent>().ElementAt(index).Content;

    private static IReadOnlyList<string?> Ids(DiscordInteractionResponseBuilder message) =>
        [
            .. message
                .Components.OfType<DiscordActionRowComponent>()
                .SelectMany(row => row.Components)
                .Select(component => component.CustomId),
        ];

    [Fact]
    public void TheTree_PutsLooseChannelsFirst_ThenEachCategoryWithItsRules_ThenUnlisted()
    {
        var tree = ChannelRuleTree.Of(
            Rules(
                (Staff, ChannelRule.Never),
                (Appeals, ChannelRule.Always),
                (EventChat, ChannelRule.Never),
                (Loose, ChannelRule.Never),
                (Thread, ChannelRule.Always)
            ),
            Layout
        );

        tree.Lines.ShouldBe([
            new RuleLine.Rule(Loose, false, 0, ChannelRule.Never, false),
            new RuleLine.Rule(Staff, true, 0, ChannelRule.Never, false),
            new RuleLine.Rule(Appeals, false, 1, ChannelRule.Always, false),
            new RuleLine.Followers(Staff, 1),
            new RuleLine.Heading(Events),
            new RuleLine.Rule(EventChat, false, 1, ChannelRule.Never, false),
            new RuleLine.Unlisted(Thread, ChannelRule.Always),
        ]);
    }

    [Fact]
    public void ARuleTheChannelWouldFollowAnyway_IsRedundant()
    {
        var tree = ChannelRuleTree.Of(
            Rules(
                (Staff, ChannelRule.Never),
                (ModChat, ChannelRule.Never),
                (Loose, ChannelRule.Always)
            ),
            Layout
        );

        tree.Lines.ShouldContain(new RuleLine.Rule(ModChat, false, 1, ChannelRule.Never, true));
        tree.Lines.ShouldContain(new RuleLine.Rule(Loose, false, 0, ChannelRule.Always, true));
    }

    [Fact]
    public void ACategoryWithoutRules_IsLeftOut() =>
        ChannelRuleTree
            .Of(Rules((Loose, ChannelRule.Never)), Layout)
            .Lines.ShouldNotContain(line => line is RuleLine.Heading);

    [Fact]
    public void TheLines_ReadAsTheEditorShowsThem()
    {
        ChannelRulesView
            .Line(new RuleLine.Rule(Staff, true, 0, ChannelRule.Never, false), Words)
            .ShouldBe("📁 <#100> · ✖ Never log");
        ChannelRulesView
            .Line(new RuleLine.Rule(Appeals, false, 1, ChannelRule.Always, false), Words)
            .ShouldBe("└ <#101> · ✔ Always log");
        ChannelRulesView
            .Line(new RuleLine.Rule(ModChat, false, 1, ChannelRule.Never, true), Words)
            .ShouldBe("-# └ <#102> · ✖ Never log *(same as its category)*");
        ChannelRulesView
            .Line(new RuleLine.Followers(Staff, 4), Words)
            .ShouldBe("-# └ and 4 more channels follow <#100>");
        ChannelRulesView
            .Line(new RuleLine.Unlisted(Thread, ChannelRule.Always), Words)
            .ShouldBe("<#400> · ✔ Always log *(a thread, or a deleted channel)*");
    }

    [Fact]
    public void WhatAChannelFollows_IsItsCategorysRule_TheDefault_OrItsChannel()
    {
        var rules = Rules((Staff, ChannelRule.Never));

        ChannelRuleTree
            .Follows(Appeals, rules, Layout, Words)
            .ShouldBe("follows <#100> (not logged)");
        ChannelRuleTree
            .Follows(EventChat, rules, Layout, Words)
            .ShouldBe("uses the default (logged)");
        ChannelRuleTree.Follows(Staff, rules, Layout, Words).ShouldBe("uses the default (logged)");
        ChannelRuleTree.Follows(Thread, rules, Layout, Words).ShouldBe("follows its channel");
    }

    [Fact]
    public void TheEditor_HasTheThreeMenus_AndAPagerOnlyWithMorePages()
    {
        var one = ChannelRulesView.Of(
            Set,
            ChannelRuleTree.Of(Rules((Loose, ChannelRule.Never)), Layout),
            0,
            "",
            At
        );
        var many = new ChannelRuleTree(
            toSeq(
                Enumerable
                    .Range(1, 45)
                    .Select(id =>
                        (RuleLine)new RuleLine.Unlisted(new ChannelId((ulong)id), ChannelRule.Never)
                    )
            )
        );
        var paged = ChannelRulesView.Of(Set, many, 1, "", At);

        Ids(one).ShouldBe(["mlog:never:0.0", "mlog:always:0.0", "mlog:clear:0.0"]);
        Ids(paged)
            .ShouldBe([
                "mlog:never:1.0",
                "mlog:always:1.0",
                "mlog:clear:1.0",
                "mlog:page:0",
                "mlog:page:2",
            ]);
        Text(paged, 2).ShouldBe("-# Page 2 of 3");
        Text(one, 0).ShouldStartWith("## Message log · channels\n");
        many.Page(2).Count.ShouldBe(5);
        many.Clamp(9).ShouldBe(2);
    }

    [Fact]
    public void EachRedraw_GivesTheMenusNewIds_ThatStillNameThePage()
    {
        var before = SettingsEditorIds.Menu("mlog", "never", 2, At);
        var after = SettingsEditorIds.Menu("mlog", "never", 2, At.AddMilliseconds(1));

        before.ToString().ShouldBe("mlog:never:2.0");
        after.ShouldNotBe(before);
        SettingsEditorIds.PageOf(after).ShouldBe(Some(2));
        SettingsEditorIds.PageOf(new InteractionId("mlog", "never", "2.x")).IsNone.ShouldBeTrue();
        SettingsEditorIds.PageOf(new InteractionId("mlog", "never", "2.1.1")).IsNone.ShouldBeTrue();
    }

    [Fact]
    public void TheMenus_OfferEveryChannelKind_UpTo25()
    {
        var menu = ChannelRulesView
            .Of(Set, new ChannelRuleTree([]), 0, "", At)
            .Components.OfType<DiscordActionRowComponent>()
            .First()
            .Components.Single()
            .ShouldBeOfType<DiscordChannelSelectComponent>();

        menu.MaximumSelectedValues.ShouldBe(25);
        menu.ChannelTypes!.ShouldContain(DiscordChannelType.Category);
        menu.ChannelTypes!.ShouldContain(DiscordChannelType.PublicThread);
    }

    [Fact]
    public void AChange_ReportsOnlyTheChannelsItChanged()
    {
        var rules = Rules((Appeals, ChannelRule.Never));

        new ChannelRuleChange.Set([Appeals, Loose, Appeals], ChannelRule.Never)
            .Apply(rules)
            .Changed.ShouldBe([Loose]);
        new ChannelRuleChange.Clear([Loose, Appeals])
            .Apply(rules)
            .ShouldBe((Map<ChannelId, ChannelRule>(), Seq(Appeals)));
    }

    [Fact]
    public async Task Never_WritesEveryPickedChannelInOneVersion_RedrawsAndLogs()
    {
        var answer = await this
            ._env.Run(
                ApplyChannelRule<GrimoireRuntime>.Run(
                    Set,
                    new ChannelRuleChange.Set([Staff, Loose], ChannelRule.Never),
                    0,
                    TheCall
                )
            )
            .ShouldSucceed();

        this._env.Settings.Versions<MessageLogOverrides>(Guild).Count.ShouldBe(1);
        Stored.Channels.ShouldBe(Map((Staff, ChannelRule.Never), (Loose, ChannelRule.Never)));
        var update = answer.ShouldBeOfType<Answer.Update>();
        Text(update.Message, 2).ShouldBe("✖ Never log set on <#100>, <#300>.");
        var log = answer.Log.ShouldBeSome();
        log.Type.ShouldBe(GuildLogType.Moderation);
        log.Message.Embeds.Single()
            .Description.ShouldBe($"<@{Moderator}> set ✖ Never log on <#100>, <#300>.");
    }

    [Fact]
    public async Task Remove_SaysWhatEachChannelFollowsNow()
    {
        this._env.Settings.Has(
            Guild,
            MessageLogOverrides
                .Empty.With(Staff, ChannelRule.Never)
                .With(Appeals, ChannelRule.Always)
        );

        var answer = await this
            ._env.Run(
                ApplyChannelRule<GrimoireRuntime>.Run(
                    Set,
                    new ChannelRuleChange.Clear([Appeals, EventChat]),
                    0,
                    TheCall
                )
            )
            .ShouldSucceed();

        Text(answer.ShouldBeOfType<Answer.Update>().Message, 2)
            .ShouldBe(
                "Removed the rule from <#101>; it now follows <#100> (not logged).\n"
                    + "<#201> has no rule; it uses the default (logged)."
            );
        answer
            .Log.ShouldBeSome()
            .Message.Embeds.Single()
            .Description.ShouldBe($"<@{Moderator}> removed the message log rule from <#101>.");
    }

    [Fact]
    public async Task AChoiceThatChangesNothing_WritesNothing_AndLogsNothing()
    {
        this._env.Settings.Has(Guild, MessageLogOverrides.Empty.With(Loose, ChannelRule.Never));
        var before = this._env.Settings.Versions<MessageLogOverrides>(Guild).Count;

        var answer = await this
            ._env.Run(
                ApplyChannelRule<GrimoireRuntime>.Run(
                    Set,
                    new ChannelRuleChange.Set([Loose], ChannelRule.Never),
                    0,
                    TheCall
                )
            )
            .ShouldSucceed();

        this._env.Settings.Versions<MessageLogOverrides>(Guild).Count.ShouldBe(before);
        answer.Log.IsNone.ShouldBeTrue();
        Text(answer.ShouldBeOfType<Answer.Update>().Message, 2)
            .ShouldBe("<#300> already had that rule.");
    }

    [Fact]
    public async Task AnOutage_WritesNothing_AndFails()
    {
        this._env.Settings.Fails<MessageLogOverrides>(FakeDiscord.Outage());

        (
            await this
                ._env.Run(
                    ApplyChannelRule<GrimoireRuntime>.Run(
                        Set,
                        new ChannelRuleChange.Set([Loose], ChannelRule.Never),
                        0,
                        TheCall
                    )
                )
                .ShouldFail()
        ).ShouldBeOfType<Unavailable>();
    }

    [Fact]
    public void TheRoutes_CarryTheSetsModuleAndPermission_AndNeedAPage()
    {
        var route = ChannelRuleRoutes<GrimoireRuntime>
            .Of(Set, new InteractionId("mlog", "clear", "3"))
            .ShouldBeSome();

        (route.Name, route.Gate, route.Requires).ShouldBe(
            ("log_channels.clear", Module.MessageLog, DiscordPermission.ManageGuild)
        );
        ChannelRuleRoutes<GrimoireRuntime>
            .Of(Set, new InteractionId("mlog", "clear", "-1"))
            .IsNone.ShouldBeTrue();
        ChannelRuleRoutes<GrimoireRuntime>
            .Of(Set, new InteractionId("mlog", "other", "0"))
            .IsNone.ShouldBeTrue();
        ChannelRuleRoutes<GrimoireRuntime>
            .Of(Set, new InteractionId("spam", "clear", "0"))
            .IsNone.ShouldBeTrue();
    }

    [Fact]
    public void APickThatIsntAnId_IsLeftOut() =>
        ChannelRuleRoutes<GrimoireRuntime>
            .Picked(
                new Interaction(
                    Slash("interaction"),
                    new InteractionId("mlog", "never", "0"),
                    InteractionSource.Component,
                    true,
                    ["300", "x", "100"],
                    [],
                    None
                )
            )
            .ShouldBe([Loose, Staff]);
}
