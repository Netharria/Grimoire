// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;

namespace Grimoire.Features.Shared.ChannelRules;

/// <summary>
///     A setting's rules in the order shown: channels outside a category, then each category that has a rule or holds a
///     channel with one, with its channels' rules under it, then the rules on channels the layout doesn't list.
/// </summary>
public sealed record ChannelRuleTree(Seq<RuleLine> Lines)
{
    /// <summary>The lines of <paramref name="page" />, clamped.</summary>
    [Pure]
    public Seq<RuleLine> Page(int page) =>
        this.Lines.Skip(this.Clamp(page) * PageSize).Take(PageSize);

    /// <summary>The page, between the first and the last.</summary>
    [Pure]
    public int Clamp(int page) => Math.Clamp(page, 0, this.Pages - 1);

    public int Pages => Math.Max(1, (this.Lines.Count + PageSize - 1) / PageSize);

    public const int PageSize = 20;

    [Pure]
    public static ChannelRuleTree Of(Map<ChannelId, ChannelRule> rules, GuildLayout layout)
    {
        var channels = layout.Channels.Map(found => found.Channel);
        var categories = channels.Filter(IsCategory);
        var categoryIds = toHashSet(categories.Map(category => category.Id));
        var loose = channels
            .Filter(channel => !IsCategory(channel) && !channel.Parent.Exists(categoryIds.Contains))
            .Choose(channel =>
                rules
                    .Find(channel.Id)
                    .Map(option =>
                        new RuleLine.Rule(
                            channel.Id,
                            false,
                            0,
                            option,
                            option is ChannelRule.Always
                        ).As()
                    )
            );
        var grouped = categories.Bind(category =>
            Group(category, channels.Filter(channel => channel.Parent == Some(category.Id)), rules)
        );
        var listed = toHashSet(channels.Map(channel => channel.Id));
        var unlisted = rules
            .Pairs.ToSeq()
            .Filter(rule => !listed.Contains(rule.Key))
            .Map(rule => new RuleLine.Unlisted(rule.Key, rule.Value).As());
        return new ChannelRuleTree(loose + grouped + unlisted);
    }

    /// <summary>
    ///     What a channel without its own rule follows: its category's rule, "the default" when there is none, or its
    ///     channel when the layout doesn't list it (a thread). Reads "follows #Staff (not logged)".
    /// </summary>
    [Pure]
    public static string Follows(
        ChannelId channel,
        Map<ChannelId, ChannelRule> rules,
        GuildLayout layout,
        RuleWords words
    ) =>
        layout
            .Channel(channel)
            .Match(
                found =>
                    found
                        .Channel.Parent.Bind(parent =>
                            rules
                                .Find(parent)
                                .Map(option =>
                                    $"follows {MentionText.Of(parent)} ({words.Effect(option)})"
                                )
                        )
                        .IfNone($"uses the default ({words.Applies})"),
                () => "follows its channel"
            );

    private static bool IsCategory(ChannelSnapshot channel) =>
        channel.Type is DiscordChannelType.Category;

    private static Seq<RuleLine> Group(
        ChannelSnapshot category,
        Seq<ChannelSnapshot> children,
        Map<ChannelId, ChannelRule> rules
    )
    {
        var own = rules.Find(category.Id);
        var ruled = children.Choose(child =>
            rules.Find(child.Id).Map(option => (child.Id, option))
        );
        if (own.IsNone && ruled.IsEmpty)
            return [];
        var followed = own.IfNone(ChannelRule.Always);
        var head = own.Match(
            option =>
                new RuleLine.Rule(category.Id, true, 0, option, option is ChannelRule.Always).As(),
            () => new RuleLine.Heading(category.Id)
        );
        var lines = ruled.Map(rule =>
            new RuleLine.Rule(rule.Id, false, 1, rule.option, rule.option == followed).As()
        );
        var rest = children.Count - ruled.Count;
        return head.Cons(lines)
            + (
                own.IsSome && rest > 0
                    ? Seq<RuleLine>(new RuleLine.Followers(category.Id, rest))
                    : []
            );
    }
}

/// <summary>One line of the rules tree.</summary>
public closed record RuleLine
{
    /// <summary>
    ///     A channel or category with a rule, at <paramref name="Depth" /> 0 (a category or a channel outside one) or 1
    ///     (a channel in a category). <paramref name="Redundant" />: the rule is what the channel would follow anyway.
    /// </summary>
    public sealed record Rule(
        ChannelId Channel,
        bool IsCategory,
        int Depth,
        ChannelRule Option,
        bool Redundant
    ) : RuleLine;

    /// <summary>A category with no rule of its own, above the channels in it that have one.</summary>
    public sealed record Heading(ChannelId Category) : RuleLine;

    /// <summary>The channels in a category with a rule that have none of their own and so follow it.</summary>
    public sealed record Followers(ChannelId Category, int Count) : RuleLine;

    /// <summary>A rule on a channel the server's layout doesn't list: a thread, or a channel deleted since.</summary>
    public sealed record Unlisted(ChannelId Channel, ChannelRule Option) : RuleLine;

    /// <summary>This case as a <see cref="RuleLine" />.</summary>
    public RuleLine As() => this;
}
