// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Enums;
using Grimoire.Utilities;
using LanguageExt;

namespace Grimoire.Features.Moderation.Diagnostics;

/// <summary>
///     <c>/Diagnostics Fix</c>'s and <c>/Mutes Create</c>'s wording: the progress, the reply and its attached report,
///     the audit log reason and the mod log line. Pure.
/// </summary>
public static class FixEmbeds
{
    public const string Title = "Diagnostics fix";
    public const string FileName = "diagnostics-fix.md";
    public const string FixCommand = "/Diagnostics Fix";
    public const string CreateTitle = "Mute role";
    public const string CreateCommand = "/Mutes Create";
    public const string MuteRoleName = "Muted";

    public const string Creating = "Step 1 of 3: creating the mute role…";
    public const string CheckingAgain = "Step 3 of 3: checking again…";

    public const string NothingToChange =
        "Nothing to change: every channel already has what mutes and locks need.";

    /// <summary>Who runs Fix: <c>/Diagnostics Fix</c>.</summary>
    public static FixCaller Fix { get; } = new(Title, FixCommand);

    /// <summary>Who runs Fix: <c>/Mutes Create</c>, once the role is made.</summary>
    public static FixCaller Create { get; } = new(CreateTitle, CreateCommand);

    [Pure]
    public static string Updating(int channels) => $"Step 2 of 3: updating {DiagnosticsEmbeds.Count(channels, "channel")}…";

    [Pure]
    public static string Updated(int done, int total) => $"Updated {done} of {total} channels…";

    /// <summary>The audit log reason on each write: "/Diagnostics Fix, run by admin: so mutes and locks work here."</summary>
    [Pure]
    public static string Reason(FixCaller caller, ModeratorCall call) =>
        $"{caller.Command}, run by {call.Acting.ModeratorName}: so mutes and locks work here.";

    /// <summary><c>/Diagnostics Fix</c>'s reply: the summary embed, with the whole report attached.</summary>
    [Pure]
    public static Reply Reply(FixOutcome outcome) =>
        WithReport(Embed(Title, Colour(outcome), Body(outcome, TextStyle.Markdown)), outcome);

    /// <summary><c>/Mutes Create</c>'s reply: the role made and saved, then Fix's summary, with Fix's report attached.</summary>
    [Pure]
    public static Reply Created(RoleSnapshot role, FixOutcome outcome) =>
        WithReport(Embed(CreateTitle, Colour(outcome),
            $"Created <@&{role.Id.Value}> and saved it as the mute role.\n\n{Body(outcome, TextStyle.Markdown)}"), outcome);

    /// <summary><c>/Mutes Create</c>'s refusal when the mute role is already set and present.</summary>
    [Pure]
    public static Invalid AlreadySet(RoleSnapshot role) =>
        new($"<@&{role.Id.Value}> is already the mute role. Run `{FixCommand}` to update its permissions, or "
            + "`/Mutes Set` to choose another.");

    /// <summary><c>/Mutes Create</c>'s reply when the role was made but the setting couldn't be saved.</summary>
    [Pure]
    public static Reply NotSaved(RoleSnapshot role) =>
        Functional.Boundary.Reply.Of(GrimoireColor.Yellow,
            $"I made <@&{role.Id.Value}> but couldn't save it as the mute role. Run `/Mutes Set` with it to try again.",
            CreateTitle);

    /// <summary>The mod log line for the new role.</summary>
    [Pure]
    public static GuildLogMessage RoleCreated(ModeratorCall call, RoleSnapshot role) =>
        GuildLogMessage.Text(call.Guild, GuildLogType.Moderation, call.At,
            $"<@{call.Acting.Moderator.Value}> created <@&{role.Id.Value}> to use as the mute role.", GrimoireColor.Purple);

    /// <summary>
    ///     The mod log line, with no channel names: "@admin ran `/Diagnostics Fix`: updated 15 channels so mutes and
    ///     locks keep working; 2 channels couldn't be updated. 1 problem is left to fix by hand."
    /// </summary>
    [Pure]
    public static GuildLogMessage Logged(ModeratorCall call, FixCaller caller, FixOutcome outcome)
    {
        var failed = outcome.Failures.Count;
        var byHand = ByHand(outcome);
        var text = $"<@{call.Acting.Moderator.Value}> ran `{caller.Command}`: updated "
                   + $"{DiagnosticsEmbeds.Count(outcome.ChannelsChanged, "channel")} so mutes and locks keep working"
                   + (failed > 0
                       ? $"; {DiagnosticsEmbeds.Count(failed, "channel")} couldn't be updated."
                       : ".")
                   + (byHand > 0
                       ? $" {DiagnosticsEmbeds.Count(byHand, "problem")} {(byHand == 1 ? "is" : "are")} left to fix by hand."
                       : string.Empty);
        return GuildLogMessage.Text(call.Guild, GuildLogType.Moderation, call.At, text, GrimoireColor.Purple);
    }

    /// <summary>The attached Markdown report: the reply's text, what changed, what couldn't, and what's still to do.</summary>
    [Pure]
    public static string Text(FixOutcome outcome)
    {
        var style = TextStyle.File(outcome.Before);
        var still = ModerationDiagnosticsEmbeds.Section(outcome.Left, outcome.Still, TextStyle.File(outcome.After));
        var text = new StringBuilder($"# {Title}\n\n").Append(Body(outcome, style)).Append("\n\n");
        text.Append(Changed(outcome, style));
        text.Append(CouldNot(outcome, style));
        text.Append("## Still to do\n\n").Append(still.Summary).Append("\n\n").Append(still.Details);
        return text.ToString().TrimEnd('\n') + "\n";
    }

    /// <summary>The problems left that only people can fix: those the checks find after the run, less those Fix could.</summary>
    [Pure]
    public static int ByHand(FixOutcome outcome) => outcome.Left.Problems - outcome.Left.Automatic;

    [Pure]
    private static Reply WithReport(DiscordEmbed embed, FixOutcome outcome) =>
        Functional.Boundary.Reply.Of(embed).WithFile(FileName, Text(outcome));

    [Pure]
    private static DiscordEmbed Embed(string title, DiscordColor colour, string description) =>
        new DiscordEmbedBuilder()
            .WithColor(colour)
            .WithTitle(title)
            .WithDescription(description.Length <= DiagnosticsEmbeds.MaxDescriptionLength
                ? description
                : description[..(DiagnosticsEmbeds.MaxDescriptionLength - 3)] + "...")
            .Build();

    /// <summary>Green when nothing is left and nothing failed; yellow otherwise.</summary>
    [Pure]
    private static DiscordColor Colour(FixOutcome outcome) =>
        outcome.Left.Problems == 0 && outcome.Failures.IsEmpty && !outcome.StoppedByOutage
            ? GrimoireColor.Green
            : GrimoireColor.Yellow;

    /// <summary>
    ///     "**Fixed 3 of 4 problems.** I updated 15 channels so mutes and locks keep working:", what was done by
    ///     purpose, then what failed or stopped and what needs people.
    /// </summary>
    [Pure]
    public static string Body(FixOutcome outcome, TextStyle style)
    {
        var done = Done(outcome);
        var head = outcome.Results.IsEmpty
            ? NothingToChange
            : outcome.ChannelsChanged == 0
                ? "I couldn't update any channel."
                : (outcome.Found.Problems > 0
                      ? style.Bold($"Fixed {outcome.Fixed} of {DiagnosticsEmbeds.Count(outcome.Found.Problems, "problem")}.")
                        + " "
                      : string.Empty)
                  + $"I updated {DiagnosticsEmbeds.Count(outcome.ChannelsChanged, "channel")} so mutes and locks keep "
                  + "working:\n" + string.Concat(done.Map(line => $"- {line}\n"));
        var tail = Tail(outcome, style);
        return (head.TrimEnd('\n') + (tail.Length > 0 ? "\n\n" + tail : string.Empty)).Trim();
    }

    /// <summary>What stopped or failed, and what's left to people.</summary>
    [Pure]
    private static string Tail(FixOutcome outcome, TextStyle style)
    {
        var failed = outcome.Failures.Count;
        var byHand = ByHand(outcome);
        var others = byHand == 1
            ? outcome.Fixed > 0 ? "The other problem needs you" : "1 problem needs you"
            : outcome.Fixed > 0
                ? $"The other {byHand} problems need you"
                : $"{byHand} problems need you";
        var stopped = outcome.StoppedByOutage
            ? Some($"Discord stopped answering after I'd updated {outcome.ChannelsChanged} of "
                   + $"{outcome.ChannelsPlanned} channels. Run {style.Code(FixCommand)} again later.")
            : None;
        var couldNot = failed > 0 ? Some($"Couldn't update {DiagnosticsEmbeds.Count(failed, "channel")}.") : None;
        var hand = byHand > 0 ? Some($"{others}.") : None;
        var parts = Seq(stopped, couldNot, hand).Somes();
        if (parts.IsEmpty)
            return string.Empty;

        var where = parts.Count > 1 ? (parts.Count == 2 ? "Both are" : "All are") : "It's";
        return string.Join(" ", parts) + $" {where} in the attached report.";
    }

    /// <summary>What was done, from the writes that succeeded, by purpose.</summary>
    [Pure]
    private static Seq<string> Done(FixOutcome outcome)
    {
        int ChannelsFor(FixPurpose purpose) =>
            outcome.Results.Filter(result => result is StepResult.Done && result.Step.Purpose == purpose)
                .Map(result => result.Step.Channel.Id).Distinct().Count;

        var mute = ChannelsFor(FixPurpose.MuteRoleDeny);
        var bot = ChannelsFor(FixPurpose.BotOverwrite);
        var which = bot == outcome.ChannelsChanged && bot == 2 ? "both channels"
            : bot == outcome.ChannelsChanged && bot > 2 ? $"all {bot} channels"
            : DiagnosticsEmbeds.Count(bot, "channel");
        var lockable = bot == 1
            ? "made sure I can lock 1 channel and still reply in it once it's locked"
            : $"made sure I can lock {which} and still reply in them once they're locked";
        return Seq(
                mute > 0 ? Some($"blocked muted members from posting in {DiagnosticsEmbeds.Count(mute, "channel")}") : None,
                bot > 0 ? Some(lockable) : Option<string>.None)
            .Somes();
    }

    /// <summary>"## What I changed": the channels written, by purpose, each category followed by its synced channels.</summary>
    [Pure]
    private static string Changed(FixOutcome outcome, TextStyle style)
    {
        var done = outcome.Results.Filter(result => result is StepResult.Done);
        if (done.IsEmpty)
            return string.Empty;

        var text = new StringBuilder("## What I changed\n\n");
        foreach (var purpose in Seq(FixPurpose.MuteRoleDeny, FixPurpose.BotOverwrite))
        {
            var channels = toSeq(done.Filter(result => result.Step.Purpose == purpose).Map(result => result.Step.Channel)
                .DistinctBy(channel => channel.Id));
            if (channels.IsEmpty)
                continue;

            text.Append($"{style.Bold(ModerationDiagnosticsEmbeds.Purpose(purpose))} "
                        + $"({DiagnosticsEmbeds.Count(channels.Count, "channel")})\n\n");
            text.Append(MarkdownText.Table(channels.Map(channel => ModerationDiagnosticsEmbeds.Named(channel, style)), 3))
                .Append('\n');
        }

        return text.ToString();
    }

    /// <summary>"## What I couldn't change": each failed or untried channel with why, the unsynced, the deleted.</summary>
    [Pure]
    private static string CouldNot(FixOutcome outcome, TextStyle style)
    {
        var failed = outcome.Failures.Map(failure =>
            $"- {ModerationDiagnosticsEmbeds.Named(failure.Step.Channel, style)}: {Why(failure.Error, style)}");
        var untried = outcome.Untried.Map(notTried =>
            $"- {ModerationDiagnosticsEmbeds.Named(notTried.Step.Channel, style)}: {WhyNot(notTried, style)}");
        var unsynced = outcome.Unsynced.Map(channel => channel.Parent.Match(
            parent => $"- {style.Channel(channel.Id)} is no longer synced with {style.Channel(parent)}.",
            () => string.Empty));
        var gone = outcome.Gone.IsEmpty
            ? Seq<string>()
            : [$"Deleted while I worked: {string.Join(", ", outcome.Gone.Map(channel => style.Channel(channel.Id)))}."];
        var lines = failed + untried + unsynced.Filter(line => line.Length > 0);
        if (lines.IsEmpty && gone.IsEmpty)
            return string.Empty;

        return "## What I couldn't change\n\n" + string.Concat(lines.Map(line => line + "\n"))
                                               + (lines.IsEmpty ? string.Empty : "\n")
                                               + string.Concat(gone.Map(line => line + "\n\n"));
    }

    [Pure]
    private static string Why(Error error, TextStyle style) => error switch
    {
        Forbidden { Refusal.Case: BotRefusal refusal } => $"I need {style.Bold(refusal.Permission)} there.",
        Forbidden => "Discord refused it.",
        Unavailable => "Discord didn't answer.",
        _ => error.Message
    };

    [Pure]
    private static string WhyNot(StepResult.NotTried notTried, TextStyle style) => notTried.Because switch
    {
        NotTriedBecause.Outage => "not tried: Discord stopped answering.",
        NotTriedBecause.CategoryFailed =>
            $"not tried: {style.Channel(notTried.Step.FixedAt)} couldn't be changed, so its synced channels were left "
            + "as they are.",
        _ => "not tried."
    };
}
