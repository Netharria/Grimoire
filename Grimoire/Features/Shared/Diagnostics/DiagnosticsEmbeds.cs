// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text;
using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>
///     The diagnostics' shared wording: the report joined from each module's section, the progress, and the ignore
///     list's replies, pages and log lines. Pure.
/// </summary>
public static class DiagnosticsEmbeds
{
    public const string Title = "Server diagnostics";
    public const string FileName = "server-diagnostics.md";
    public const string IgnoreTitle = "Ignored by the diagnostics";
    public const int MaxDescriptionLength = 4000;

    public const string Reading = "Step 1 of 3: reading this server's settings, channels and roles…";
    public const string Planning = "Step 3 of 3: working out what /Diagnostics Fix can do…";

    public const string NothingToIgnore =
        "Only roles and members can be ignored. Administrator roles are always left out and @everyone cannot be.";

    public const string NothingToStopIgnoring = "Only roles and members can be on the ignore list.";
    public const string AlreadyIgnored = "Those roles and members are already ignored.";
    public const string NotIgnored = "None of those roles or members are ignored.";

    private const int MaxFieldLength = 1024;
    private const int MaxFieldsPerPage = 25;

    /// <summary>Room for field names and values, under Discord's 6,000 for a whole embed with title and footer.</summary>
    private const int MaxFieldTextPerPage = 5500;

    public const string RecentTitle = "Recent problems";

    /// <summary>The modules in the report's order.</summary>
    public static readonly Seq<Module> Order =
        [Module.Moderation, Module.General, Module.AntiSpam, Module.MessageLog, Module.UserLog, Module.Leveling];

    [Pure]
    public static string Checking(int channels, int roles) =>
        $"Step 2 of 3: checking {Count(channels, "channel")} and {Count(roles, "role")}…";

    [Pure]
    public static string Checked(int done, int total) => $"Checked {done} of {total} channels…";

    /// <summary>The reply: the summary embed, with the whole report attached.</summary>
    [Pure]
    public static Reply Report(Diagnosis diagnosis) =>
        Reply.Of(Summary(diagnosis)).WithFile(FileName, Text(diagnosis));

    /// <summary>
    ///     The summary: each module's section under its heading, the modules skipped, and what <c>/Diagnostics Fix</c>
    ///     would do. Yellow with problems, green without.
    /// </summary>
    [Pure]
    public static DiscordEmbed Summary(Diagnosis diagnosis)
    {
        var description = Body(diagnosis, diagnosis.Modules.Map(module => module.Embed), TextStyle.Markdown);
        return new DiscordEmbedBuilder()
            .WithColor(diagnosis.Problems > 0 ? GrimoireColor.Yellow : GrimoireColor.Green)
            .WithTitle(Title)
            .WithDescription(description.Length <= MaxDescriptionLength
                ? description
                : description[..(MaxDescriptionLength - 3)] + "...")
            .Build();
    }

    /// <summary>The attached Markdown report: the same summary, with names for mentions, then each module's details.</summary>
    [Pure]
    public static string Text(Diagnosis diagnosis)
    {
        var sections = diagnosis.Modules.Map(module => module.File);
        var style = TextStyle.File(diagnosis.Layout);
        return ($"# {Title}\n\n" + Body(diagnosis, sections, style) + "\n\n"
                + string.Concat(sections.Map(section => section.Details))
                + RepairSection(diagnosis.Plan, style)).TrimEnd('\n') + "\n";
    }

    /// <summary>A module in words, as its section is headed.</summary>
    [Pure]
    public static string Name(Module module) => module switch
    {
        Module.Moderation => "Moderation",
        Module.General => "General",
        Module.AntiSpam => "Spam filter",
        Module.MessageLog => "Message log",
        Module.UserLog => "User log",
        Module.Leveling => "Leveling",
        Module.Commands => "Custom commands",
        _ => module.ToString()
    };

    /// <summary>The line for a module whose checks were skipped because it's off.</summary>
    [Pure]
    public static string Skipped(Module module) => $"{Name(module)} is off, so its checks were skipped.";

    /// <summary>
    ///     "Recent problems": the recorded issues that still hold or can't be checked, newest first, each with its fix
    ///     (automatic when Fix's plan would clear it), when it was last seen and how often; and how many were cleared.
    ///     Empty with neither.
    /// </summary>
    [Pure]
    public static string Recent(RecentProblems recent, TextStyle style, bool file)
    {
        var cleared = recent.Cleared.Count;
        if (recent.Shown.IsEmpty)
            return cleared == 0
                ? string.Empty
                : $"{style.Heading(RecentTitle)}\nCleared {Count(cleared, "problem")} that {(cleared == 1 ? "is" : "are")} fixed now.";

        var intro = "Problems I ran into in the past week that are still there, newest first."
                    + (cleared > 0
                        ? $" I cleared {cleared} that {(cleared == 1 ? "is" : "are")} fixed now."
                        : string.Empty);
        return $"{style.Heading(RecentTitle)}\n{intro}\n"
               + string.Join("\n", recent.Shown.Map(problem => "- " + RecentLine(problem, style, file)));
    }

    /// <summary>"I can't post the delete log in #x. *Automatic:* run `/Diagnostics Fix`. — last seen &lt;t:…:R&gt;, 4 times."</summary>
    [Pure]
    public static string RecentLine(RecentProblem problem, TextStyle style, bool file)
    {
        var issue = problem.Issue;
        var fix = problem.Automatic
            ? $"{style.Italic("Automatic:")} run {style.Code("/Diagnostics Fix")}."
            : $"{style.Italic("By hand:")} {Uncapitalised(issue.SuggestedFix)}";
        var seen = file
            ? issue.LastSeen.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
              + " UTC"
            : $"<t:{issue.LastSeen.ToUnixTimeSeconds()}:R>";
        return $"{issue.Summary} {fix} — last seen {seen}" + (issue.Count > 1 ? $", {issue.Count} times." : ".");
    }

    /// <summary>The text with its first letter lowered, unless it starts an acronym or a name in capitals.</summary>
    [Pure]
    public static string Uncapitalised(string text) =>
        text.Length > 1 && char.IsUpper(text[0]) && !char.IsUpper(text[1])
            ? char.ToLowerInvariant(text[0]) + text[1..]
            : text;

    /// <summary>The attached report's list of what Fix would change for the logs and for what Discord refused.</summary>
    [Pure]
    private static string RepairSection(FixPlan plan, TextStyle style)
    {
        var text = new StringBuilder();
        foreach (var purpose in Seq(FixPurpose.LogChannel, FixPurpose.RefusedPermission))
        {
            var channels = toSeq(plan.Edits.Filter(edit => edit.Purposes.Contains(purpose)).Map(edit => edit.Channel)
                .DistinctBy(channel => channel.Id));
            if (channels.IsEmpty)
                continue;

            text.Append($"{style.Bold(ModerationDiagnosticsEmbeds.Purpose(purpose))} "
                        + $"({Count(channels.Count, "channel")})\n\n");
            text.Append(MarkdownText.Table(channels.Map(channel =>
                ModerationDiagnosticsEmbeds.Named(channel, style)), 3)).Append('\n');
        }

        return text.Length == 0
            ? string.Empty
            : Heading("What /Diagnostics Fix would change for the logs and refused permissions") + text;
    }

    /// <summary>"1 channel", "12 channels".</summary>
    [Pure]
    public static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    /// <summary>A section's heading in the attached Markdown file.</summary>
    [Pure]
    public static string Heading(string title) => $"### {title}\n\n";

    /// <summary>The reply to Add or Remove that changed the list: the changed targets, and how many were skipped.</summary>
    [Pure]
    public static string Changed(Seq<DiagnosticsTarget> changed, bool ignored, int skipped) =>
        $"{string.Join(' ', changed.Map(Mention))} {(changed.Count == 1 ? "is" : "are")} "
        + $"{(ignored ? "now" : "no longer")} ignored by the diagnostics."
        + (skipped > 0 ? $"\nSkipped {skipped} item(s) that are not roles or members." : string.Empty);

    /// <summary>The green reply to Add or Remove naming the changed targets, posted to the mod log with who changed them.</summary>
    [Pure]
    public static Reply Saved(IgnoreRequest request, Seq<DiagnosticsTarget> changed, bool ignored)
    {
        var text = Changed(changed, ignored, request.Skipped);
        return Reply.Of(GrimoireColor.Green, text).Logged(Logged(request.Call, text));
    }

    /// <summary>The mod log line for a change to the list: who changed it, and the reply.</summary>
    [Pure]
    public static GuildLogMessage Logged(ModeratorCall call, string changed) =>
        GuildLogMessage.Text(call.Guild, GuildLogType.Moderation, call.At,
            $"<@{call.Acting.Moderator.Value}>: {changed}", GrimoireColor.DarkPurple);

    /// <summary>
    ///     The ignore list as embed fields: Roles, then Members, each split between mentions into "(continued)"
    ///     fields, and the fields split into as many pages as they need.
    /// </summary>
    [Pure]
    public static Reply View(Seq<RoleId> roles, Seq<UserId> members)
    {
        var pages = toSeq(PackFields([
                .. Section("Roles", roles.Map(role => $"<@&{role.Value}>")),
                .. Section("Members", members.Map(member => $"<@{member.Value}>"))
            ])
            .Select(fields => fields.Aggregate(
                    new DiscordEmbedBuilder().WithTitle(IgnoreTitle).WithColor(GrimoireColor.Purple),
                    (embed, field) => embed.AddField(field.Name, field.Value))
                .Build()));
        return new Reply(pages.Head.IfNone(() => new DiscordEmbedBuilder().WithTitle(IgnoreTitle).Build()),
            pages.Tail, None);
    }

    [Pure]
    private static string Body(Diagnosis diagnosis, Seq<DiagnosticsSection> sections, TextStyle style)
    {
        var recent = Recent(diagnosis.Recent, style, style != TextStyle.Markdown);
        var parts = sections.Map(section => $"{style.Heading(Name(section.Module))}\n{section.Summary}")
                    + (diagnosis.Skipped.IsEmpty ? [] : Seq(string.Join("\n", diagnosis.Skipped.Map(Skipped))))
                    + (recent.Length > 0 ? Seq(recent) : []);
        var closing = diagnosis.Problems > 0
            ? CanDo(diagnosis, sections, style)
            : StillWould(sections, diagnosis.RepairChanges, style, diagnosis.FixChannels);
        return string.Join("\n\n", closing.Length > 0 ? parts.Add(closing) : parts).Trim();
    }

    /// <summary>
    ///     What <c>/Diagnostics Fix</c> would do: how many problems it fixes, then what it would change, as a list, then
    ///     how many are left to people.
    /// </summary>
    [Pure]
    private static string CanDo(Diagnosis diagnosis, Seq<DiagnosticsSection> sections, TextStyle style)
    {
        var automatic = diagnosis.Automatic;
        var byHand = diagnosis.Problems - automatic;
        var changes = sections.Bind(section => section.FixChanges) + diagnosis.RepairChanges;
        var fix = style.Code("/Diagnostics Fix");
        var rest = byHand == 0
            ? "The attached report lists every channel."
            : automatic > 0
                ? $"The other {byHand} need you: see the attached report."
                : "They need you: see the attached report.";
        if (changes.IsEmpty)
            return rest;

        var fixes = automatic > 0
            ? style.Bold($"{fix} can fix {automatic} of {Count(diagnosis.Problems, "problem")}.")
            : $"{fix} can't fix these problems.";
        return $"{fixes} It would update {Count(diagnosis.FixChannels, "channel")}"
               + (diagnosis.RepairChanges.IsEmpty ? " so mutes and locks keep working" : string.Empty) + ":\n"
               + Bullets(changes) + "\n" + rest;
    }

    /// <summary>With no problems: what Fix would still change, so mutes and locks keep working later.</summary>
    [Pure]
    private static string StillWould(Seq<DiagnosticsSection> sections, Seq<string> repairs, TextStyle style,
        int channels)
    {
        var changes = sections.Bind(section => section.FixChanges) + repairs;
        return changes.IsEmpty
            ? string.Empty
            : $"{style.Code("/Diagnostics Fix")} would still update {Count(channels, "channel")}, so mutes and locks keep "
              + $"working if permissions change later:\n{Bullets(changes).TrimEnd('\n')}";
    }

    [Pure]
    private static string Bullets(Seq<string> lines) => string.Concat(lines.Map(line => $"- {line}\n"));

    [Pure]
    private static string Mention(DiagnosticsTarget target) => target switch
    {
        DiagnosticsTarget.Role(var role) => $"<@&{role.Value}>",
        DiagnosticsTarget.Member(var member) => $"<@{member.Value}>",
        _ => throw new UnreachableException($"Unhandled diagnostics target {target}.")
    };

    [Pure]
    private static IEnumerable<(string Name, string Value)> Section(string name, Seq<string> mentions) =>
        PagedReplyExtensions.Paginate(mentions, MaxFieldLength)
            .DefaultIfEmpty("None")
            .Select((text, index) => (index == 0 ? name : $"{name} (continued)", text.Replace('\n', ' ')));

    [Pure]
    private static IEnumerable<IReadOnlyList<(string Name, string Value)>> PackFields(
        IEnumerable<(string Name, string Value)> fields)
    {
        List<(string Name, string Value)> page = [];
        var length = 0;
        foreach (var field in fields)
        {
            var size = field.Name.Length + field.Value.Length;
            if (page.Count > 0 && (page.Count == MaxFieldsPerPage || length + size > MaxFieldTextPerPage))
            {
                yield return page;
                page = [];
                length = 0;
            }

            page.Add(field);
            length += size;
        }

        if (page.Count > 0)
            yield return page;
    }
}
