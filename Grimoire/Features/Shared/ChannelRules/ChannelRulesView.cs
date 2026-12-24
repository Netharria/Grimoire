// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Commands;
using Grimoire.Features.Shared.Editors;
using Grimoire.Functional.Boundary;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;

namespace Grimoire.Features.Shared.ChannelRules;

/// <summary>The channel rules editor: the setting's heading, a page of its rules tree, three channel menus and a pager.</summary>
public static class ChannelRulesView
{
    public const string Hierarchy =
        "-# A channel follows the nearest rule above it: thread, channel, then its category.";

    public const string NoRules = "*No rules yet.*";
    public const string RemoveMenu = "🗑 Remove the rule from these channels…";

    /// <summary>The channel kinds the menus offer: every kind a server has, threads included.</summary>
    public static readonly IReadOnlyList<DiscordChannelType> Kinds =
    [
        DiscordChannelType.Category,
        DiscordChannelType.Text,
        DiscordChannelType.News,
        DiscordChannelType.Voice,
        DiscordChannelType.Stage,
        DiscordChannelType.GuildForum,
        DiscordChannelType.GuildMedia,
        DiscordChannelType.PublicThread,
        DiscordChannelType.PrivateThread,
        DiscordChannelType.NewsThread,
    ];

    /// <summary>
    ///     Top to bottom: the title, the default and how rules combine; the page's lines; <paramref name="status" />
    ///     and the page number; the Never, Always and Remove menus; then the pager and the set's tabs. Never pings.
    /// </summary>
    [Pure]
    public static DiscordInteractionResponseBuilder Of<TDoc>(
        ChannelRuleSet<TDoc> set,
        ChannelRuleTree tree,
        int page,
        string status,
        DateTimeOffset drawn
    )
        where TDoc : class, IChannelRuleDocument<TDoc>
    {
        var shown = tree.Clamp(page);
        var builder = new DiscordInteractionResponseBuilder()
            .EnableV2Components()
            .AddMentions([])
            .AddTextDisplayComponent($"## {set.Title}\n{set.Default}\n{Hierarchy}")
            .AddSeparatorComponent(new DiscordSeparatorComponent(true))
            .AddTextDisplayComponent(
                tree.Lines.IsEmpty
                    ? NoRules
                    : string.Join('\n', tree.Page(shown).Map(line => Line(line, set.Words)))
            )
            .AddSeparatorComponent(new DiscordSeparatorComponent(true));
        var footer = SettingsEditorView.Footer(status, shown, tree.Pages);
        if (footer.Length > 0)
            builder.AddTextDisplayComponent(footer);
        builder
            .AddActionRowComponent(
                Menu(set, ChannelRuleIds.Never, shown, drawn, set.Words.NeverMenu)
            )
            .AddActionRowComponent(
                Menu(set, ChannelRuleIds.Always, shown, drawn, set.Words.AlwaysMenu)
            )
            .AddActionRowComponent(Menu(set, ChannelRuleIds.Clear, shown, drawn, RemoveMenu));
        var buttons = SettingsEditorView.Pager(set.Feature, shown, tree.Pages) + set.Tabs(shown);
        return buttons.IsEmpty
            ? builder
            : builder.AddActionRowComponent(new DiscordActionRowComponent(buttons));
    }

    /// <summary>A read-only view of the rules: the tree's lines paged under <paramref name="title" />, or "None" without rules.</summary>
    [Pure]
    public static Reply Pages(ChannelRuleTree tree, RuleWords words, string title) =>
        Reply.Pages(
            GrimoireColor.Purple,
            title,
            tree.Lines.IsEmpty
                ? ["None"]
                : TextPages.Of(Lines(tree, words).Map(line => line + "\n"))
        );

    /// <summary>The tree's lines, as the editor shows them.</summary>
    [Pure]
    public static Seq<string> Lines(ChannelRuleTree tree, RuleWords words) =>
        tree.Lines.Map(line => Line(line, words));

    /// <summary>One line: "📁 #Staff · ✖ Never log", "└ #appeals · ✔ Always log", greyed when redundant.</summary>
    [Pure]
    public static string Line(RuleLine line, RuleWords words) =>
        line switch
        {
            RuleLine.Rule rule => (rule.Redundant ? "-# " : string.Empty)
                + (rule.Depth > 0 ? "└ " : string.Empty)
                + (rule.IsCategory ? "📁 " : string.Empty)
                + $"{MentionText.Of(rule.Channel)} · {words.Label(rule.Option)}"
                + (rule.Redundant ? Same(rule) : string.Empty),
            RuleLine.Heading heading => $"📁 {MentionText.Of(heading.Category)}",
            RuleLine.Followers followers =>
                $"-# └ and {followers.Count} more {(followers.Count == 1 ? "channel follows" : "channels follow")} "
                    + MentionText.Of(followers.Category),
            RuleLine.Unlisted unlisted =>
                $"{MentionText.Of(unlisted.Channel)} · {words.Label(unlisted.Option)} *(a thread, or a deleted channel)*",
        };

    private static string Same(RuleLine.Rule rule) =>
        rule.Depth > 0 ? " *(same as its category)*" : " *(same as the default)*";

    private static DiscordActionRowComponent Menu<TDoc>(
        ChannelRuleSet<TDoc> set,
        string action,
        int page,
        DateTimeOffset drawn,
        string placeholder
    )
        where TDoc : class, IChannelRuleDocument<TDoc> =>
        new([
            new DiscordChannelSelectComponent(
                SettingsEditorIds.Menu(set.Feature, action, page, drawn).ToString(),
                placeholder,
                Kinds,
                minOptions: 1,
                maxOptions: 25
            ),
        ]);
}
