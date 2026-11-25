// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Moderation.Sins;

/// <summary>The sin commands' replies, log posts and /SinLog pages (spec 3.6). Pure.</summary>
public static class SinEmbeds
{
    /// <summary>A page holds at most this many characters, as before the port; a line is never split.</summary>
    public const int PageLength = 2048;

    public const string NoLogs = "That user does not have any logs";
    public const string NothingRecent = "Nothing inside the auto-pardon window.";
    public const string NoReason = "No reason given";

    public const string PublishedPostStays =
        "Its post in the public ban log stays; delete it there if needed.";

    /// <summary>The order the summary line counts types in.</summary>
    private static readonly SinType[] _summaryOrder = [SinType.Warn, SinType.Mute, SinType.Ban, SinType.Kick];

    // ----- /SinLog -----

    [Pure]
    public static string Title(UserSnapshot target) => $"Sin log for {target.Username.Value}";

    /// <summary>The reply: the pages, or one of the two empty messages.</summary>
    [Pure]
    public static Reply Log(UserSnapshot target, SinLogView view) =>
        view.HasAny
            ? Reply.Pages(GrimoireColor.Green, Title(target), Pages(Lines(view)))
            : Reply.Of(GrimoireColor.Green, NoLogs, Title(target));

    /// <summary>Each listed sin, then the summary of the older ones, if any.</summary>
    [Pure]
    public static Seq<string> Lines(SinLogView view)
    {
        var listed = view.Listed.Map(Line);
        var lines = listed.IsEmpty ? Seq(NothingRecent + "\n") : listed;
        return view.Older.IsEmpty ? lines : lines.Add("\n" + OlderSummary(view.Older));
    }

    /// <summary>One sin, struck through with a note when it no longer counts (UX 2, UX 3, UX 8).</summary>
    [Pure]
    public static string Line(SinLogEntry entry)
    {
        var sin = entry.Sin;
        var line = $"**{sin.Id} : {sin.Type}** : {Timestamp(sin.At)}\n"
                   + $"\tReason: {ReasonText(sin.Reason)}\n"
                   + $"\tModerator: {ModeratorText(sin.Actor)}\n";
        return entry.Standing switch
        {
            SinStanding.Active => line,
            SinStanding.Pardoned pardoned =>
                $"~~{line}~~**Pardoned by: {ModerationEmbeds.Mention(pardoned.By)} on {Timestamp(pardoned.At)}**\n"
                + pardoned.Reason.Match(reason => $"\tPardon reason: {reason.Value}\n", () => string.Empty),
            SinStanding.Lapsed lapsed => $"~~{line}~~*Lapsed on {Timestamp(lapsed.At)}*\n",
            _ => throw new UnreachableException($"Unhandled standing {entry.Standing}.")
        };
    }

    /// <summary>"**Older than the auto-pardon window:** 212 mutes, 4 warns. Use `show: Full` to list them."</summary>
    [Pure]
    public static string OlderSummary(SinCounts older) =>
        "**Older than the auto-pardon window:** "
        + string.Join(", ", _summaryOrder.Where(type => older[type] > 0).Select(type => Count(older[type], type)))
        + ". Use `show: Full` to list them.";

    /// <summary>Lines packed into pages of at most <see cref="PageLength" /> characters, never splitting a line.</summary>
    [Pure]
    public static Seq<string> Pages(Seq<string> lines)
    {
        var pages = new List<string>();
        var page = new StringBuilder(PageLength);
        foreach (var line in lines)
        {
            if (page.Length > 0 && page.Length + line.Length > PageLength)
            {
                pages.Add(page.ToString());
                page.Clear();
            }

            page.Append(line);
        }

        if (page.Length > 0)
            pages.Add(page.ToString());
        return toSeq(pages);
    }

    /// <summary>/SinLog type:Mod: the sins a moderator issued, all time, in today's order.</summary>
    [Pure]
    public static DiscordEmbed ModeratorCounts(UserSnapshot moderator, SinCounts counts) =>
        AddCounts(new DiscordEmbedBuilder().WithAuthor($"Moderation log for {moderator.Username.Value}"), counts,
                SinType.Ban, SinType.Mute, SinType.Warn, SinType.Kick)
            .WithColor(GrimoireColor.Purple)
            .Build();

    /// <summary>One inline field per type, in the order given (SIN-5): "Bans", "Mutes", "Warns", "Kicks".</summary>
    [Pure]
    public static DiscordEmbedBuilder AddCounts(DiscordEmbedBuilder embed, SinCounts counts, params SinType[] shown)
    {
        foreach (var type in shown)
            embed.AddField(Plural(type), counts[type].ToString(CultureInfo.InvariantCulture), true);
        return embed;
    }

    // ----- /Pardon, /Reason, /Forget (UX 1, UX 4: one embed for the reply and the log) -----

    /// <summary>A first pardon, or a reason added to an existing one (UX 1).</summary>
    [Pure]
    public static DiscordEmbed Pardoned(FoundSin found, ModeratorCall call, ModerationReason reason, bool first) =>
        first
            ? Action("Pardoned", found, call, reason).Build()
            : WithPrevious(Action("Pardon reason updated", found, call, reason), found.Sin.Pardon.Bind(p => p.Reason))
                .Build();

    /// <summary>The re-pardon's log: headed "Pardon reason changed", with the old reason and the new (UX 1).</summary>
    [Pure]
    public static DiscordEmbed PardonChanged(FoundSin found, ModeratorCall call, ModerationReason reason) =>
        WithPrevious(Action("Pardon reason changed", found, call, reason), found.Sin.Pardon.Bind(p => p.Reason))
            .Build();

    [Pure]
    public static DiscordEmbed ReasonUpdated(FoundSin found, ModeratorCall call, ModerationReason reason) =>
        WithPrevious(Action("Reason updated", found, call, reason), found.Sin.Reason).Build();

    /// <summary>Says the public post stays when the sin was published (UX 5).</summary>
    [Pure]
    public static DiscordEmbed Forgotten(FoundSin found, ModeratorCall call)
    {
        var embed = ModerationEmbeds.Action("Sin forgotten", found.Sin.User, found.Sin.Id,
            Some<ModerationActor>(call.Acting.Actor), None, None, GrimoireColor.Green, call.At);
        return (found.Published ? embed.WithDescription(PublishedPostStays) : embed).Build();
    }

    private static DiscordEmbedBuilder Action(string title, FoundSin found, ModeratorCall call,
        ModerationReason reason) =>
        ModerationEmbeds.Action(title, found.Sin.User, found.Sin.Id, Some<ModerationActor>(call.Acting.Actor),
            Some(reason), None, GrimoireColor.Green, call.At);

    private static DiscordEmbedBuilder WithPrevious(DiscordEmbedBuilder embed, Option<ModerationReason> previous) =>
        embed.AddField("Previous reason", ReasonText(previous));

    // ----- shared wording -----

    [Pure]
    public static string ReasonText(Option<ModerationReason> reason) =>
        reason.Match(value => value.Value, () => NoReason);

    private static string ModeratorText(ModerationActor actor) =>
        ModerationEmbeds.MentionOf(actor).IfNone("System");

    private static string Timestamp(DateTimeOffset at) => $"<t:{at.ToUnixTimeSeconds()}:f>";

    private static string Count(int count, SinType type) =>
        count == 1 ? $"1 {type.ToString().ToLowerInvariant()}" : $"{count} {Plural(type).ToLowerInvariant()}";

    private static string Plural(SinType type) => $"{type}s";
}
