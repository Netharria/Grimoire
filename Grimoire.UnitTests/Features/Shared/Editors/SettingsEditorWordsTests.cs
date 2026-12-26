// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.Leveling.Ignores;
using Grimoire.Features.Logging.Settings;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.Features.Shared.ChannelRules;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Features.Shared.Editors;
using Grimoire.Features.Shared.ListEditor;
using Grimoire.Functional.Boundary;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Shared.Editors;

/// <summary>What the settings editors say: their launchers, ids, titles and menus.</summary>
public sealed class SettingsEditorWordsTests
{
    public static TheoryData<string, string, string, string> Launchers =>
        new()
        {
            { "spam", "Spam filter channels", "asked to edit them.", "spam:open:0" },
            { "mlog", "Message log channels", "asked to edit them.", "mlog:open:0" },
            { "diag", "Diagnostics ignore list", "asked to edit it.", "diag:open:0" },
            { "xp", "XP ignores", "asked to edit them.", "xpch:open:0" },
        };

    private static ModeratorCall Call =>
        ModeratorCall.Of(CallFixture.Slash("Edit"), CallFixture.Call()).ShouldSucceed();

    [Theory]
    [MemberData(nameof(Launchers))]
    public void Each_launcher_names_its_editor_and_opens_it(
        string feature,
        string title,
        string asked,
        string id
    )
    {
        Func<ModeratorCall, Reply> launcher = feature switch
        {
            "spam" => SpamFilterChannels.Launcher,
            "mlog" => MessageLogChannels.Launcher,
            "diag" => DiagnosticsIgnoreEditor.Launcher,
            _ => XpIgnoreEditors.Launcher,
        };

        var body = launcher(Call).Body.ShouldBeSome();

        var embed = body.Embed.ShouldBeSome();
        embed.Author!.Name.ShouldBe(title);
        embed.Description.ShouldBe($"<@{CallFixture.Moderator}> {asked}\n{EditorLauncher.Note}");
        body.Buttons.Map(button => (button.CustomId, button.Label))
            .ShouldBe([(id, "✏️ Open the editor")]);
    }

    [Fact]
    public void The_spam_filter_rules_say_filter()
    {
        var rules = SpamFilterChannels.Rules;

        (rules.Feature, rules.Editor, rules.Title, rules.Default).ShouldBe(
            (
                "spam",
                "spam_channels",
                "Spam filter · channels",
                "Messages are checked for spam everywhere unless a rule below says otherwise."
            )
        );
        rules.Words.ShouldBe(
            new RuleWords(
                "spam filter",
                "✖ Never filter",
                "✔ Always filter",
                "filtered",
                "not filtered",
                "✖ Never filter these channels…",
                "✔ Always filter these channels…"
            )
        );
    }

    [Fact]
    public void The_message_log_rules_say_log()
    {
        var rules = MessageLogChannels.Rules;

        (rules.Feature, rules.Editor, rules.Title, rules.Default).ShouldBe(
            (
                "mlog",
                "log_channels",
                "Message log · channels",
                "Messages are logged everywhere unless a rule below says otherwise."
            )
        );
        rules.Words.ShouldBe(
            new RuleWords(
                "message log",
                "✖ Never log",
                "✔ Always log",
                "logged",
                "not logged",
                "✖ Never log these channels…",
                "✔ Always log these channels…"
            )
        );
    }

    [Fact]
    public void The_diagnostics_ignore_list_says_ignore()
    {
        var list = DiagnosticsIgnoreEditor.List;

        (
            list.Feature,
            list.Editor,
            list.Title,
            list.Noun,
            list.Empty,
            list.AddMenu,
            list.RemoveMenu
        ).ShouldBe(
            (
                "diag",
                "diagnostics_ignores",
                "Diagnostics · ignored roles and members",
                "the diagnostics ignore list",
                "*No roles or members are ignored.*",
                "Ignore these roles or members…",
                "Stop ignoring these roles or members…"
            )
        );
        list.About.ShouldBe(
            "The diagnostics leave these out of Moderation's checks, e.g. moderators who may speak in locked channels. "
                + "Administrator roles are always left out."
        );
    }

    [Fact]
    public void The_diagnostics_ignore_list_shows_roles_then_members_each_by_id() =>
        DiagnosticsIgnoreEditor
            .Items(
                new DiagnosticsIgnoreList
                {
                    Roles = [new RoleId(9), new RoleId(3)],
                    Members = [new UserId(8), new UserId(2)],
                }
            )
            .ShouldBe([
                new ListTarget.Role(new RoleId(3)),
                new ListTarget.Role(new RoleId(9)),
                new ListTarget.Member(new UserId(2)),
                new ListTarget.Member(new UserId(8)),
            ]);

    [Fact]
    public void The_xp_channel_rules_say_earn()
    {
        var rules = XpIgnoreEditors.Channels;

        (rules.Feature, rules.Editor, rules.Title, rules.Default).ShouldBe(
            (
                "xpch",
                "xp_channels",
                "XP · channels",
                "Members earn XP everywhere unless a rule below says otherwise."
            )
        );
        rules.Words.ShouldBe(
            new RuleWords(
                "XP",
                "✖ Never earn",
                "✔ Always earn",
                "earns XP",
                "no XP",
                "✖ Never earn XP in these channels…",
                "✔ Always earn XP in these channels…"
            )
        );
    }

    [Fact]
    public void The_xp_ignore_list_says_ignore()
    {
        var list = XpIgnoreEditors.Members;

        (
            list.Feature,
            list.Editor,
            list.Title,
            list.About,
            list.Noun,
            list.Empty,
            list.AddMenu,
            list.RemoveMenu
        ).ShouldBe(
            (
                "xpm",
                "xp_members",
                "XP · ignored members and roles",
                "These members, and members with these roles, earn no XP anywhere.",
                "the XP ignore list",
                "*No members or roles are ignored.*",
                "Ignore these members or roles…",
                "Stop ignoring these members or roles…"
            )
        );
    }

    [Fact]
    public void The_xp_tabs_are_labelled()
    {
        XpIgnoreEditors
            .Channels.Tabs(0)
            .Map(button => button.Label)
            .ShouldBe(["Channels", "Members & roles"]);
        XpIgnoreEditors
            .Members.Tabs(0)
            .Map(button => button.Label)
            .ShouldBe(["Channels", "Members & roles"]);
    }

    [Fact]
    public void The_xp_ignore_list_shows_roles_then_members_each_by_id() =>
        XpIgnoreEditors
            .Items(
                XpExclusions
                    .Empty.Add([
                        new XpTarget.Role(new RoleId(9)),
                        new XpTarget.Member(new UserId(8)),
                        new XpTarget.Role(new RoleId(3)),
                        new XpTarget.Member(new UserId(2)),
                    ])
                    .Document
            )
            .ShouldBe([
                new ListTarget.Role(new RoleId(3)),
                new ListTarget.Role(new RoleId(9)),
                new ListTarget.Member(new UserId(2)),
                new ListTarget.Member(new UserId(8)),
            ]);
}
