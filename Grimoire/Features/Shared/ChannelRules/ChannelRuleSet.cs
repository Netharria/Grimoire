// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.Functional.Boundary;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Shared.ChannelRules;

/// <summary>A channel's rule in a setting that follows the channel hierarchy. No rule means it follows its parent.</summary>
/// <summary>How a setting's rules read: "✖ Never log", "logged", and so on.</summary>
/// <param name="Noun">What the setting is, mid-sentence: "message log".</param>
/// <param name="Never">A Never rule's label: "✖ Never log".</param>
/// <param name="Always">An Always rule's label: "✔ Always log".</param>
/// <param name="Applies">What a channel the setting covers is: "logged".</param>
/// <param name="Skipped">What a channel the setting leaves out is: "not logged".</param>
/// <param name="NeverMenu">The Never menu's placeholder: "✖ Never log these channels…".</param>
/// <param name="AlwaysMenu">The Always menu's placeholder: "✔ Always log these channels…".</param>
public sealed record RuleWords(
    string Noun,
    string Never,
    string Always,
    string Applies,
    string Skipped,
    string NeverMenu,
    string AlwaysMenu)
{
    [Pure]
    public string Label(ChannelRule option) => option is ChannelRule.Always ? Always : Never;

    [Pure]
    public string Effect(ChannelRule option) => option is ChannelRule.Always ? Applies : Skipped;
}

/// <summary>
///     One setting shown by the channel rules editor: its custom id prefix, telemetry name, wording, module and
///     permission, and how to read and change its rules in its document.
/// </summary>
/// <param name="Feature">The custom ids' prefix, at most five characters.</param>
/// <param name="Editor">The bounded telemetry name: <c>log_channels</c>.</param>
/// <param name="Title">The editor's heading: "Message log · channels".</param>
/// <param name="Default">The heading's sentence on channels without a rule.</param>
public sealed record ChannelRuleSet<TDoc>(
    string Feature,
    string Editor,
    string Title,
    string Default,
    RuleWords Words,
    Module Module,
    DiscordPermission Permission,
    Func<TDoc, Map<ChannelId, ChannelRule>> Rules,
    Func<TDoc, ChannelId, Option<ChannelRule>, TDoc> With)
    where TDoc : class, ISettingsDocument<TDoc>
{
    /// <summary>Buttons beside the pager: another view of the same editor.</summary>
    public Func<int, Seq<DiscordButtonComponent>> Tabs { get; init; } = _ => [];

    /// <summary>The launcher's button: opens the editor on its first page.</summary>
    [Pure]
    public InteractionId Open => ChannelRuleIds.Of(Feature, ChannelRuleIds.Open, 0);
}

public static class ChannelRuleIds
{
    public const string Open = "open";
    public const string Page = "page";
    public const string Never = "never";
    public const string Always = "always";
    public const string Clear = "clear";

    private const long StampModulus = 1_000_000;

    /// <summary>"<paramref name="feature" />:<paramref name="action" />:<paramref name="page" />".</summary>
    [Pure]
    public static InteractionId Of(string feature, string action, int page) =>
        new(feature, action, page.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    ///     A select menu's id: "<paramref name="feature" />:<paramref name="action" />:page.stamp", with a stamp from
    ///     <paramref name="drawn" /> that differs on each redraw.
    /// </summary>
    [Pure]
    public static InteractionId Menu(string feature, string action, int page, DateTimeOffset drawn) =>
        new(feature, action, string.Create(CultureInfo.InvariantCulture,
            $"{page}.{drawn.ToUnixTimeMilliseconds() % StampModulus}"));

    /// <summary>
    ///     The page in an id's last part ("3", or a menu's "3.123456"), or None when it isn't a page number.
    /// </summary>
    [Pure]
    public static Option<int> PageOf(InteractionId id) =>
        id.Token.Split('.') switch
        {
            [var page] => Number(page),
            [var page, var stamp] when Number(stamp).IsSome => Number(page),
            _ => None
        };

    private static Option<int> Number(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture,
            out var number)
            ? Some(number)
            : None;
}

/// <summary>What one menu choice does to each picked channel.</summary>
public closed record ChannelRuleChange
{
    /// <summary>The channels picked, in the order picked.</summary>
    public Seq<ChannelId> Picked => this switch
    {
        Set set => set.Channels,
        Clear clear => clear.Channels
    };

    /// <summary>
    ///     The rules after the change, and the channels it changed, in the order picked: a Set changes a channel
    ///     whose rule differs, a Clear one that has a rule.
    /// </summary>
    [Pure]
    public (Map<ChannelId, ChannelRule> Rules, Seq<ChannelId> Changed) Apply(Map<ChannelId, ChannelRule> rules) =>
        Picked.Distinct().Fold((Rules: rules, Changed: Seq<ChannelId>()), (state, channel) =>
            (this, state.Rules.Find(channel)) switch
            {
                (Set set, var current) when current != Some(set.Option) =>
                    (state.Rules.AddOrUpdate(channel, set.Option), state.Changed.Add(channel)),
                (Clear, { IsSome: true }) => (state.Rules.Remove(channel), state.Changed.Add(channel)),
                (Set or Clear, _) => state
            });

    /// <summary>Gives each channel the rule.</summary>
    public sealed record Set(Seq<ChannelId> Channels, ChannelRule Option) : ChannelRuleChange;

    /// <summary>Removes each channel's rule.</summary>
    public sealed record Clear(Seq<ChannelId> Channels) : ChannelRuleChange;
}
