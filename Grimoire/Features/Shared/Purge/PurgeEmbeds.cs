// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Shared.Purge;

/// <summary><c>/Purge</c>'s wording: the reply, the progress, the mod log line and the audit reason. Pure.</summary>
public static class PurgeEmbeds
{
    public const string ProgressTitle = "Purging messages";
    public const string NothingToPurge = "No messages to purge.";
    public const string OlderMessagesStay =
        "Older messages stay: Discord bulk deletes only messages under 14 days old.";
    public const string LookedThroughLimit = "Looked through the newest 1000 messages in this channel.";

    /// <summary>The reply: green when every batch went, yellow when nothing was purged or a batch failed.</summary>
    [Pure]
    public static Reply Reply(PurgeResult result) => result switch
    {
        PurgeResult.Done { Deleted: 0 } done => Functional.Boundary.Reply.Of(GrimoireColor.Yellow,
            WithStop(NothingToPurge, done.Stop)),
        PurgeResult.Done done => Functional.Boundary.Reply.Of(GrimoireColor.Green,
            WithStop($"Purged {Messages(done.Deleted)}.", done.Stop)),
        PurgeResult.Stopped stopped => Functional.Boundary.Reply.Of(GrimoireColor.Yellow,
            $"Purged {stopped.Deleted} of {Messages(stopped.Asked)}. Then Discord refused: {stopped.Error.Message}"),
        _ => throw new InvariantViolationException($"Unknown purge result {result}.")
    };

    /// <summary>The counted progress: "Deleted 200 of 1000 messages…".</summary>
    [Pure]
    public static string Progress(int deleted, int total) => $"Deleted {deleted} of {Messages(total)}…";

    /// <summary>The mod log line: who purged how many, whose, and where.</summary>
    [Pure]
    public static GuildLogMessage Log(PurgeRequest request, int deleted) =>
        GuildLogMessage.Text(request.Call.Guild, GuildLogType.Moderation, request.Call.At,
            $"{UserExtensions.Mention(request.Call.Acting.Invoker.User.Id)} purged {Messages(deleted)}"
            + (request.Target is PurgeTarget.Author(var user) ? $" from {UserExtensions.Mention(user.Id)}" : "")
            + $" in {ChannelExtensions.Mention(request.Channel)}",
            GrimoireColor.Purple);

    /// <summary>The audit log's reason, in plain text, without mentions.</summary>
    [Pure]
    public static string Reason(PurgeRequest request) => request.Target switch
    {
        PurgeTarget.Author(var user) =>
            $"/Purge of {user.Username.Value}'s messages by {request.Call.Acting.ModeratorName}",
        _ => $"/Purge by {request.Call.Acting.ModeratorName}"
    };

    /// <summary>"1 message", "3 messages".</summary>
    [Pure]
    public static string Messages(int count) => $"{count} {(count == 1 ? "message" : "messages")}";

    private static string WithStop(string text, PurgeStop stop) => stop switch
    {
        PurgeStop.Age => $"{text}\n{OlderMessagesStay}",
        PurgeStop.ScanLimit => $"{text}\n{LookedThroughLimit}",
        _ => text
    };
}
