// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.ChannelRules;

/// <summary>
///     One menu choice: one settings write for every picked channel, then the editor redrawn in place with what
///     changed, and a moderation log line when anything did.
/// </summary>
public static class ApplyChannelRule<RT>
    where RT : Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Answer> Run<TDoc>(
        ChannelRuleSet<TDoc> set,
        ChannelRuleChange change,
        int page,
        ModeratorCall call
    )
        where TDoc : class, ISettingsDocument<TDoc> =>
        from layout in Discord<RT>.GetLayout(call.Guild)
        from write in Settings<RT>.Update<TDoc, Seq<ChannelId>>(call, document =>
            Fin.Succ(ApplyChannelRule.Change(set, document, change))
        )
        from document in Settings<RT>.Read<TDoc>(call.Guild)
        let changed = write.Match(channels => channels, () => Seq<ChannelId>())
        from _ in ChannelRuleTelemetry<RT>.Changed(set.Editor, change, changed.Count)
        select ApplyChannelRule.Redrawn(
            set,
            change,
            changed,
            set.Rules(document),
            layout,
            page,
            call
        );
}

public static class ApplyChannelRule
{
    /// <summary>The moderation log line: "@Mara set ✖ Never log on #a, #b." or "@Mara removed the message log rule from #a."</summary>
    [Pure]
    public static GuildLogMessage Log(
        RuleWords words,
        ChannelRuleChange change,
        Seq<ChannelId> changed,
        ModeratorCall call
    ) =>
        GuildLogMessage.Text(
            call.Guild,
            GuildLogType.Moderation,
            call.At,
            $"{MentionText.Of(call.Acting.Moderator)} "
                + (
                    change is ChannelRuleChange.Set set
                        ? $"set {words.Label(set.Option)} on {AllOf(changed)}."
                        : $"removed the {words.Noun} rule from {AllOf(changed)}."
                ),
            GrimoireColor.Purple
        );

    /// <summary>The document with the change made, and the channels it changed.</summary>
    [Pure]
    public static (TDoc Document, Seq<ChannelId> Changed) Change<TDoc>(
        ChannelRuleSet<TDoc> set,
        TDoc document,
        ChannelRuleChange change
    )
        where TDoc : class, ISettingsDocument<TDoc>
    {
        var (rules, changed) = change.Apply(set.Rules(document));
        return (
            changed.Fold(document, (current, channel) =>
                set.With(current, channel, rules.Find(channel))
            ),
            changed
        );
    }

    /// <summary>The editor redrawn with the status, logged when something changed.</summary>
    [Pure]
    public static Answer Redrawn<TDoc>(
        ChannelRuleSet<TDoc> set,
        ChannelRuleChange change,
        Seq<ChannelId> changed,
        Map<ChannelId, ChannelRule> rules,
        GuildLayout layout,
        int page,
        ModeratorCall call
    )
        where TDoc : class, ISettingsDocument<TDoc>
    {
        var view = ChannelRulesView.Of(
            set,
            ChannelRuleTree.Of(rules, layout),
            page,
            Status(set.Words, change, changed, rules, layout),
            call.At
        );
        Answer answer = new Answer.Update(view);
        return changed.IsEmpty ? answer : answer.Logged(Log(set.Words, change, changed, call));
    }

    /// <summary>
    ///     "✖ Never log set on #a, #b." and "#c already had that rule."; for a removal, one line per channel on what
    ///     it follows now, "Removed the rule from #a; it now follows #Staff (not logged)." or "#b has no rule; it uses
    ///     the default (logged)."
    /// </summary>
    [Pure]
    public static string Status(
        RuleWords words,
        ChannelRuleChange change,
        Seq<ChannelId> changed,
        Map<ChannelId, ChannelRule> rules,
        GuildLayout layout
    )
    {
        var picked = change.Picked.Distinct();
        var changedSet = toHashSet(changed);
        var unchanged = picked.Filter(channel => !changedSet.Contains(channel));
        return change switch
        {
            ChannelRuleChange.Set set => string.Join(
                '\n',
                Seq(
                        changed.IsEmpty
                            ? string.Empty
                            : $"{words.Label(set.Option)} set on {List(changed)}.",
                        unchanged.IsEmpty
                            ? string.Empty
                            : $"{List(unchanged)} already had that rule."
                    )
                    .Filter(line => line.Length > 0)
            ),
            ChannelRuleChange.Clear => Lines(
                picked.Map(channel =>
                    changedSet.Contains(channel)
                        ? $"Removed the rule from {MentionText.Of(channel)}; it now "
                            + ChannelRuleTree.Follows(channel, rules, layout, words)
                            + "."
                        : $"{MentionText.Of(channel)} has no rule; it "
                            + ChannelRuleTree.Follows(channel, rules, layout, words)
                            + "."
                )
            ),
        };
    }

    private static string AllOf(Seq<ChannelId> channels) =>
        string.Join(", ", channels.Map(MentionText.Of));

    private static string List(Seq<ChannelId> channels) =>
        string.Join(", ", channels.Take(Named).Map(MentionText.Of))
        + (channels.Count > Named ? $" and {channels.Count - Named} more" : string.Empty);

    /// <summary>At most this many channels are named in the status, then "and N more".</summary>
    public const int Named = 5;

    private static string Lines(Seq<string> lines) =>
        string.Join('\n', lines.Take(Named))
        + (lines.Count > Named ? $"\n…and {lines.Count - Named} more." : string.Empty);
}
