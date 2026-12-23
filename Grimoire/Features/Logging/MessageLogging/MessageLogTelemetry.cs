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

namespace Grimoire.Features.Logging.MessageLogging;

public static class MessageLogTelemetry<RT>
    where RT : Has<Eff<RT>, ITelemetryIO>
{
    public static Eff<RT, Unit> Logged(MessageLogged logged) =>
        Telemetry<RT>.Tag(Tags.Of((MessageLogTelemetry.MessageLoggedTag, TagOf(logged))));

    public static Eff<RT, Unit> Deleter(Deleter deleter) =>
        Telemetry<RT>.Tag(Tags.Of((MessageLogTelemetry.MessageDeleter, deleter.Tag)));

    public static Eff<RT, Unit> Bulk(int count, int saved) =>
        Telemetry<RT>.Tag(
            Tags.Of((MessageLogTelemetry.BulkCount, count), (MessageLogTelemetry.BulkSaved, saved))
        );

    public static Eff<RT, Unit> Reaction(ReactionOutcome outcome) =>
        Telemetry<RT>.Tag(Tags.Of((MessageLogTelemetry.ReactionOutcomeTag, TagOf(outcome))));

    /// <summary>Counts a reaction removed within the window, as the reaction removal log posts it.</summary>
    public static Eff<RT, Unit> QuickRemoval() =>
        Telemetry<RT>.Count(Counter.QuickRemovals, Tags.Empty);

    public static Eff<RT, Unit> Cleared(int count) =>
        Telemetry<RT>.Tag(Tags.Of((MessageLogTelemetry.ReactionsCleared, count)));

    public static Eff<RT, Unit> Reactions(int count) =>
        Telemetry<RT>.Tag(Tags.Of((MessageLogTelemetry.MessageReactions, count)));

    /// <summary>The reaction outcome's tag value, in snake case. Pure.</summary>
    [Pure]
    public static string TagOf(ReactionOutcome outcome) =>
        outcome switch
        {
            ReactionOutcome.Recorded => "recorded",
            ReactionOutcome.Skipped => "skipped",
            ReactionOutcome.Quick => "quick",
            ReactionOutcome.Kept => "kept",
            ReactionOutcome.NotFound => "not_found",
            _ => "bot_removed",
        };

    /// <summary>The tag's value, in snake case. Pure.</summary>
    [Pure]
    public static string TagOf(MessageLogged logged) =>
        logged switch
        {
            MessageLogged.NotLogged => "not_logged",
            MessageLogged.Saved => "saved",
            MessageLogged.Replayed => "replayed",
            MessageLogged.Recorded => "recorded",
            MessageLogged.Unchanged => "unchanged",
            MessageLogged.Unsaved => "unsaved",
            MessageLogged.AlreadyDeleted => "already_deleted",
            _ => "linked_proxy",
        };
}

public enum ReactionOutcome
{
    /// <summary>An add recorded or revived.</summary>
    Recorded,

    /// <summary>An add on a message the log never saved, or of a reaction already present.</summary>
    Skipped,

    /// <summary>A removal within the window.</summary>
    Quick,

    /// <summary>A removal after the window.</summary>
    Kept,

    /// <summary>A removal with no present reaction recorded.</summary>
    NotFound,

    /// <summary>A removal the bot announced.</summary>
    BotRemoved,
}

/// <summary>What the message log did with an event: the <c>grimoire.message.logged</c> tag.</summary>
public enum MessageLogged
{
    /// <summary>The save: an override says the channel isn't logged.</summary>
    NotLogged,

    Saved,

    /// <summary>The save found the message already saved.</summary>
    Replayed,

    /// <summary>An edit or delete recorded.</summary>
    Recorded,

    /// <summary>An edit with the same text.</summary>
    Unchanged,

    /// <summary>An edit or delete of a message the log never saved.</summary>
    Unsaved,

    /// <summary>An edit or delete of a message already deleted, or purged before the record.</summary>
    AlreadyDeleted,

    /// <summary>A delete PluralKit explains: the original replaced by its proxy.</summary>
    LinkedProxy,
}

public static class MessageLogTelemetry
{
    public const string MessageLoggedTag = "grimoire.message.logged";
    public const string MessageDeleter = "grimoire.message.deleter";
    public const string MessageAttribution = "grimoire.message.attribution";
    public const string BulkCount = "grimoire.message.bulk.count";
    public const string BulkSaved = "grimoire.message.bulk.saved";
    public const string MessageReactions = "grimoire.message.reactions";
    public const string ReactionOutcomeTag = "grimoire.reaction.outcome";
    public const string ReactionsCleared = "grimoire.reaction.cleared";
}
