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

public static class CustomCommandTelemetry<RT>
    where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>
    ///     A use counted by trigger and outcome; a text use's outcome is also the message's
    ///     <c>grimoire.message.command</c> tag, which the tail sampler reads.
    /// </summary>
    public static Eff<RT, Unit> Used(CommandTrigger trigger, CommandUse use) =>
        from _ in Effect.When(
            trigger is CommandTrigger.Text,
            Telemetry<RT>.Tag(
                Tags.Of((CustomCommandTelemetry.MessageCommand, CustomCommandTelemetry.Of(use)))
            )
        )
        from __ in Telemetry<RT>.Count(
            Counter.CustomCommandUses,
            Tags.Of(
                (CustomCommandTelemetry.CustomCommandTrigger, CustomCommandTelemetry.Of(trigger)),
                (CustomCommandTelemetry.CustomCommandOutcome, CustomCommandTelemetry.Of(use))
            )
        )
        select unit;

    /// <summary>A save or a restore, by what came of it.</summary>
    public static Eff<RT, Unit> Saved(CommandSave save) =>
        Telemetry<RT>.Count(
            Counter.CustomCommandSaves,
            Tags.Of((CustomCommandTelemetry.CustomCommandSave, CustomCommandTelemetry.Of(save)))
        );

    /// <summary>The rows and keys a committed batch folded.</summary>
    public static Eff<RT, Unit> Compacted(int keys, int rows) =>
        from _ in Effect.When(
            rows > 0,
            Telemetry<RT>.Add(
                Counter.CustomCommandUsageCompacted,
                rows,
                Tags.Of((CustomCommandTelemetry.CustomCommandCompactedKind, "rows"))
            )
        )
        from __ in Effect.When(
            keys > 0,
            Telemetry<RT>.Add(
                Counter.CustomCommandUsageCompacted,
                keys,
                Tags.Of((CustomCommandTelemetry.CustomCommandCompactedKind, "keys"))
            )
        )
        select unit;

    /// <summary>Whether the last batch's totals matched, on the item span.</summary>
    public static Eff<RT, Unit> Checked(bool matched) =>
        Telemetry<RT>.Tag(
            Tags.Of(
                (
                    CustomCommandTelemetry.CustomCommandCompactionCheck,
                    matched ? "matched" : "mismatched"
                )
            )
        );
}

/// <summary>Where a use came from.</summary>
public enum CommandTrigger
{
    Text,
    Slash,
}

public static class CustomCommandTelemetry
{
    public const string MessageCommand = "grimoire.message.command";
    public const string CustomCommandTrigger = "grimoire.custom_command.trigger";
    public const string CustomCommandOutcome = "grimoire.custom_command.outcome";
    public const string CustomCommandSave = "grimoire.custom_command.save";
    public const string CustomCommandCompactedKind = "grimoire.custom_command.compacted.kind";
    public const string CustomCommandCompactionCheck = "grimoire.custom_command.compaction.check";

    [Pure]
    public static string Of(CommandUse use) =>
        use switch
        {
            CommandUse.Ran => "ran",
            CommandUse.Unknown => "unknown",
            CommandUse.NotAllowed => "not_allowed",
            CommandUse.Empty => "empty",
            CommandUse.Refused => "refused",
            _ => throw new ArgumentOutOfRangeException(nameof(use), use, null),
        };

    [Pure]
    public static string Of(CommandSave save) =>
        save switch
        {
            CommandSave.Added => "added",
            CommandSave.Updated => "updated",
            CommandSave.Changed => "changed",
            CommandSave.Forced => "forced",
            CommandSave.Restored => "restored",
            _ => throw new ArgumentOutOfRangeException(nameof(save), save, null),
        };

    [Pure]
    public static string Of(CommandTrigger trigger) =>
        trigger switch
        {
            CommandTrigger.Text => "text",
            CommandTrigger.Slash => "slash",
            _ => throw new ArgumentOutOfRangeException(nameof(trigger), trigger, null),
        };
}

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
    Refused,
}

/// <summary>What came of a save from the editor or a restore from the version picker.</summary>
public enum CommandSave
{
    /// <summary>A new name's first version.</summary>
    Added,

    /// <summary>A new version of a name, made from the version newest when the editor opened.</summary>
    Updated,

    /// <summary>Refused: someone else saved or forgot the command since the editor or picker opened.</summary>
    Changed,

    /// <summary>Saved anyway after a refusal.</summary>
    Forced,

    /// <summary>An older version saved again as the newest.</summary>
    Restored,
}
