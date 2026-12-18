// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.CustomCommands;

/// <summary>What came of a use that named a command.</summary>
public enum CommandUse
{
    /// <summary>Posted and counted.</summary>
    Ran,

    /// <summary>No command has that name.</summary>
    Unknown,

    /// <summary>The command's roles leave the member out.</summary>
    NotAllowed,

    /// <summary>The command was only placeholders, and the use filled none.</summary>
    Empty,

    /// <summary>Discord refused the post: the bot can't send, or can't embed, in the channel.</summary>
    Refused
}

/// <summary>Where a use came from.</summary>
public enum CommandTrigger
{
    Text,
    Slash
}

public static class CustomCommandTelemetry
{
    [Pure]
    public static string Of(CommandUse use) => use switch
    {
        CommandUse.Ran => "ran",
        CommandUse.Unknown => "unknown",
        CommandUse.NotAllowed => "not_allowed",
        CommandUse.Empty => "empty",
        CommandUse.Refused => "refused",
        _ => throw new ArgumentOutOfRangeException(nameof(use), use, null)
    };

    [Pure]
    public static string Of(CommandTrigger trigger) => trigger switch
    {
        CommandTrigger.Text => "text",
        CommandTrigger.Slash => "slash",
        _ => throw new ArgumentOutOfRangeException(nameof(trigger), trigger, null)
    };
}

public static class CustomCommandTelemetry<RT> where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>
    ///     A use counted by trigger and outcome; a text use's outcome is also the message's
    ///     <c>grimoire.message.command</c> tag, which the tail sampler reads.
    /// </summary>
    public static Eff<RT, Unit> Used(CommandTrigger trigger, CommandUse use) =>
        from _ in Effect.When(trigger is CommandTrigger.Text,
            Telemetry<RT>.Tag(Tags.Of((TelemetryNames.MessageCommand, CustomCommandTelemetry.Of(use)))))
        from __ in Telemetry<RT>.Count(Counter.CustomCommandUses, Tags.Of(
            (TelemetryNames.CustomCommandTrigger, CustomCommandTelemetry.Of(trigger)),
            (TelemetryNames.CustomCommandOutcome, CustomCommandTelemetry.Of(use))))
        select unit;

    /// <summary>A saved version: <c>added</c> for a new name, <c>updated</c> for a new version of one.</summary>
    public static Eff<RT, Unit> Saved(bool existed) =>
        Telemetry<RT>.Count(Counter.CustomCommandSaves,
            Tags.Of((TelemetryNames.CustomCommandSave, existed ? "updated" : "added")));

    /// <summary>The rows and keys a committed batch folded.</summary>
    public static Eff<RT, Unit> Compacted(int keys, int rows) =>
        from _ in Effect.When(rows > 0, Telemetry<RT>.Add(Counter.CustomCommandUsageCompacted, rows,
            Tags.Of((TelemetryNames.CustomCommandCompactedKind, "rows"))))
        from __ in Effect.When(keys > 0, Telemetry<RT>.Add(Counter.CustomCommandUsageCompacted, keys,
            Tags.Of((TelemetryNames.CustomCommandCompactedKind, "keys"))))
        select unit;

    /// <summary>Whether the last batch's totals matched, on the item span.</summary>
    public static Eff<RT, Unit> Checked(bool matched) =>
        Telemetry<RT>.Tag(Tags.Of((TelemetryNames.CustomCommandCompactionCheck,
            matched ? "matched" : "mismatched")));
}
