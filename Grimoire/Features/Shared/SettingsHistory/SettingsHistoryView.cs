// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text;
using Grimoire.Functional.Boundary;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;

namespace Grimoire.Features.Shared.SettingsHistory;

/// <summary>
///     The page <c>/settings history</c> shows. Pure. Each describer compares a version with the one before it.
/// </summary>
internal static class SettingsHistoryView
{
    /// <summary>How many versions a page shows. The query reads one more, to describe the oldest shown.</summary>
    public const int Shown = 10;

    public const int ChangesPerVersion = 5;

    /// <summary>Under Discord's 4,096-character embed description, with room for the footer.</summary>
    private const int PageLength = 3800;

    public static Reply Render<T>(
        string name,
        SettingsHistory<T> history,
        Func<T, T, Seq<string>> changes
    )
        where T : class, ISettingsDocument<T>
    {
        var title = $"{name} settings: {history.Total} version{(history.Total == 1 ? "" : "s")}";
        if (history.Newest.IsEmpty)
            return Reply.Of(
                GrimoireColor.Purple,
                $"Nothing has been changed in the {name.ToLowerInvariant()} settings yet.",
                title
            );

        var shown = history.Newest.Take(Shown).ToSeq();
        var blocks = toSeq(
            shown.Select(
                (version, index) =>
                {
                    var before = history
                        .Newest.Skip(index + 1)
                        .Head.Map(older => older.Document)
                        .IfNone(T.Empty);
                    return Block(version, changes(before, version.Document));
                }
            )
        );
        var footer =
            history.Total > shown.Count
                ? $"\nShowing the latest {shown.Count} of {history.Total}."
                : "";
        return Reply.Pages(GrimoireColor.Purple, title, Paginate(blocks, footer));
    }

    private static string Block<T>(SettingsVersion<T> version, Seq<string> changes)
    {
        var text = new StringBuilder($"**v{version.Version}** · ");
        text.Append(
            version.Provenance switch
            {
                Provenance.Copied => "carried over from the old settings",
                Provenance.SetBy(var moderator, var at) =>
                    $"<@{moderator.Value}> · <t:{at.ToUnixTimeSeconds()}:R>",
            }
        );
        var listed = changes.Take(ChangesPerVersion).ToSeq();
        foreach (var change in listed.IsEmpty ? Seq("No visible change") : listed)
            text.Append($"\n• {change}");
        if (changes.Count > ChangesPerVersion)
            text.Append($"\n• and {changes.Count - ChangesPerVersion} more");
        return text.ToString();
    }

    /// <summary>Whole versions per page; the footer goes on the last page.</summary>
    private static Seq<string> Paginate(Seq<string> blocks, string footer)
    {
        var pages = blocks.Fold(Seq<string>(), (done, block) =>
            done.Last.Match(
                last =>
                    last.Length + block.Length + 2 <= PageLength
                        ? done.Init.Add($"{last}\n\n{block}")
                        : done.Add(block),
                () => done.Add(block)
            )
        );
        return pages.Init.Add(pages.Last.IfNone("") + footer);
    }

    public static Seq<string> Changes(ModuleStates before, ModuleStates after) =>
        Flag("Leveling", before.Leveling, after.Leveling)
        + Flag("User log", before.UserLog, after.UserLog)
        + Flag("Moderation", before.Moderation, after.Moderation)
        + Flag("Message log", before.MessageLog, after.MessageLog)
        + Flag("Custom commands", before.Commands, after.Commands)
        + Flag("Spam filter", before.AntiSpam, after.AntiSpam);

    private static Seq<string> Flag(string module, bool before, bool after) =>
        before == after ? [] : [$"{module} turned {(after ? "on" : "off")}"];

    private static string Channel(ChannelId id) => $"<#{id.Value}>";

    private static string Role(RoleId id) => $"<@&{id.Value}>";

    private static string User(UserId id) => $"<@{id.Value}>";

    public static Seq<string> Changes(GeneralConfig before, GeneralConfig after) =>
        Field(
            "Moderation log",
            before.ModerationLogChannel,
            after.ModerationLogChannel,
            Channel,
            "off"
        )
        + Field(
            "User command channel",
            before.UserCommandChannel,
            after.UserCommandChannel,
            Channel,
            "any channel"
        );

    private static Seq<string> Field<V>(
        string name,
        V? before,
        V? after,
        Func<V, string> show,
        string none
    )
        where V : struct =>
        Nullable.Equals(before, after)
            ? []
            : [$"{name}: {ShowOr(before, show, none)} → {ShowOr(after, show, none)}"];

    private static string ShowOr<V>(V? value, Func<V, string> show, string none)
        where V : struct => value is { } present ? show(present) : none;

    public static Seq<string> Changes(LevelingConfig before, LevelingConfig after) =>
        Field(
            "XP per message",
            before.XpGainAmount,
            after.XpGainAmount,
            value => Number(value.Value),
            "default"
        )
        + Field(
            "XP timeout",
            before.XpTimeout,
            after.XpTimeout,
            value => DurationText.Of(value.Value),
            "default"
        )
        + Field(
            "Level base",
            before.LevelScalingBase,
            after.LevelScalingBase,
            value => Number(value.Value),
            "default"
        )
        + Field(
            "Level modifier",
            before.LevelScalingModifier,
            after.LevelScalingModifier,
            value => Number(value.Value),
            "default"
        )
        + Field("Level-up log", before.LogChannel, after.LogChannel, Channel, "off");

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static Seq<string> Changes(MessageLogConfig before, MessageLogConfig after) =>
        Field("Delete log", before.DeleteLogChannel, after.DeleteLogChannel, Channel, "off")
        + Field(
            "Bulk delete log",
            before.BulkDeleteLogChannel,
            after.BulkDeleteLogChannel,
            Channel,
            "off"
        )
        + Field("Edit log", before.EditLogChannel, after.EditLogChannel, Channel, "off")
        + Field(
            "Reaction removal log",
            before.ReactionLogChannel,
            after.ReactionLogChannel,
            Channel,
            "off"
        )
        + Field(
            "Reaction removal window",
            before.QuickRemoval?.Value,
            after.QuickRemoval?.Value,
            DurationText.Of,
            "default"
        );

    public static Seq<string> Changes(ModerationConfig before, ModerationConfig after) =>
        Field(
            "Public ban log",
            before.PublicModerationLogChannel,
            after.PublicModerationLogChannel,
            Channel,
            "off"
        )
        + Field(
            "Auto-pardon after",
            before.AutoPardonAfter,
            after.AutoPardonAfter,
            window => DurationText.Of(window.Length),
            "never"
        )
        + Field("Mute role", before.MuteRole, after.MuteRole, Role, "none");

    public static Seq<string> Changes(UserLogConfig before, UserLogConfig after) =>
        Field("Join log", before.JoinLogChannel, after.JoinLogChannel, Channel, "off")
        + Field("Leave log", before.LeaveLogChannel, after.LeaveLogChannel, Channel, "off")
        + Field("Username log", before.UsernameLogChannel, after.UsernameLogChannel, Channel, "off")
        + Field("Nickname log", before.NicknameLogChannel, after.NicknameLogChannel, Channel, "off")
        + Field("Avatar log", before.AvatarLogChannel, after.AvatarLogChannel, Channel, "off");

    public static Seq<string> Changes(LevelRewards before, LevelRewards after) =>
        Entries(
            before.Roles,
            after.Roles,
            Role,
            reward =>
                $"at level {Number(reward.Level.Value)}"
                + (reward.Message is { } message ? " with a message" : ""),
            (was, now) =>
                was.Level != now.Level
                    ? $"moved from level {Number(was.Level.Value)} to {Number(now.Level.Value)}"
                    : "message changed"
        );

    private static Seq<string> Entries<K, V>(
        Map<K, V> before,
        Map<K, V> after,
        Func<K, string> key,
        Func<V, string> value,
        Func<V, V, string> changed
    )
        where V : notnull =>
        after
            .Pairs.ToSeq()
            .Choose(pair =>
                before
                    .Find(pair.Key)
                    .Match(
                        None: () => Some($"{key(pair.Key)} added {value(pair.Value)}"),
                        Some: was =>
                            Equals(was, pair.Value)
                                ? None
                                : Some($"{key(pair.Key)} {changed(was, pair.Value)}")
                    )
            )
        + before
            .Keys.ToSeq()
            .Filter(old => !after.ContainsKey(old))
            .Map(old => $"{key(old)} removed");

    public static Seq<string> Changes(XpExclusions before, XpExclusions after) =>
        Entries(before.Channels, after.Channels, Channel, Rule, (_, now) => $"now {Rule(now)}")
        + Members("XP ignored", before.Roles, after.Roles, Role)
        + Members("XP ignored", before.Members, after.Members, User);

    private static string Rule(ChannelRule rule) =>
        rule is ChannelRule.Always ? "always earning XP" : "never earning XP";

    private static Seq<string> Members<V>(
        string list,
        Set<V> before,
        Set<V> after,
        Func<V, string> show
    ) =>
        toSeq(after.Except(before)).Map(added => $"{show(added)} added to {list}")
        + toSeq(before.Except(after)).Map(removed => $"{show(removed)} removed from {list}");

    public static Seq<string> Changes(MessageLogOverrides before, MessageLogOverrides after) =>
        Entries(before.Channels, after.Channels, Channel, LogRule, (_, now) =>
            $"now {LogRule(now)}"
        );

    private static string LogRule(ChannelRule rule) =>
        rule is ChannelRule.Always ? "always logged" : "never logged";

    public static Seq<string> Changes(SpamFilterOverrides before, SpamFilterOverrides after) =>
        Entries(before.Channels, after.Channels, Channel, SpamRule, (_, now) =>
            $"now {SpamRule(now)}"
        );

    private static string SpamRule(ChannelRule rule) =>
        rule is ChannelRule.Always ? "always filtered" : "never filtered";

    public static Seq<string> Changes(DiagnosticsIgnoreList before, DiagnosticsIgnoreList after) =>
        Members("Diagnostics ignore", before.Roles, after.Roles, Role)
        + Members("Diagnostics ignore", before.Members, after.Members, User);
}
