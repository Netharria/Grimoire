// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.TextCommands;
using Grimoire.Features.Shared;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation.Purge;

/// <summary><c>/Purge</c>: the shell. It copies what the core needs and hands it to the runner.</summary>
[RequirePermissions(DiscordPermission.ManageMessages)]
[Command("Purge")]
[Description("Delete several recent messages at once.")]
internal sealed class PurgeCommands(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("All")]
    [Description("Deletes the newest messages in this channel, pinned ones too.")]
    [PrivateReply(DirectMessageOnText = true)]
    public Task AllAsync(
        CommandContext ctx,
        [MinMaxValue(1, PurgeCount.Max)]
        [Parameter("count")]
        [Description("The number of messages to delete.")]
            int count
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                PurgeRequest.Validate(
                    invocation,
                    new PurgeInput(
                        call,
                        invocation.Channel,
                        new PurgeTarget.Everyone(),
                        count,
                        CommandMessage(ctx)
                    )
                ),
            PurgeMessages<CommandRuntime>.Run
        );

    private static Option<MessageId> CommandMessage(CommandContext ctx) =>
        ctx is TextCommandContext text ? Some(new MessageId(text.Message.Id)) : None;

    [UsedImplicitly]
    [Command("User")]
    [Description("Deletes this user's newest messages in this channel.")]
    [PrivateReply(DirectMessageOnText = true)]
    public Task UserAsync(
        CommandContext ctx,
        [Parameter("user")] [Description("The user to delete the messages of.")] DiscordUser user,
        [MinMaxValue(1, PurgeCount.Max)]
        [Parameter("count")]
        [Description("The number of matching messages to delete.")]
            int count
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                PurgeRequest.Validate(
                    invocation,
                    new PurgeInput(
                        call,
                        invocation.Channel,
                        new PurgeTarget.Author(UserSnapshot.From(user)),
                        count,
                        CommandMessage(ctx)
                    )
                ),
            PurgeMessages<CommandRuntime>.Run
        );
}

/// <summary>The command's arguments, as the shell copied them. Unchecked.</summary>
/// <param name="CommandMessage">A text command's own message; None for a slash command.</param>
public sealed record PurgeInput(
    ModeratorCallInput Call,
    ChannelId Channel,
    PurgeTarget Target,
    int Count,
    Option<MessageId> CommandMessage
);

/// <summary>A purge that may go ahead. Only <see cref="Validate" /> makes one.</summary>
public sealed record PurgeRequest
{
    private PurgeRequest(
        ModeratorCall call,
        ChannelId channel,
        PurgeTarget target,
        PurgeCount count,
        Option<MessageId> commandMessage
    )
    {
        this.Call = call;
        this.Channel = channel;
        this.Target = target;
        this.Count = count;
        this.CommandMessage = commandMessage;
    }

    public ModeratorCall Call { get; }
    public ChannelId Channel { get; }
    public PurgeTarget Target { get; }
    public PurgeCount Count { get; }

    /// <summary>A text command's own message: the scan starts before it, and it's deleted uncounted.</summary>
    public Option<MessageId> CommandMessage { get; }

    /// <summary>Pure and applicative: the call and the count.</summary>
    [Pure]
    public static Validation<Error, PurgeRequest> Validate(
        Invocation invocation,
        PurgeInput input
    ) =>
        (ModeratorCall.Of(invocation, input.Call), PurgeCount.Of(input.Count))
            .Apply(
                (call, count) =>
                    new PurgeRequest(call, input.Channel, input.Target, count, input.CommandMessage)
            )
            .As();
}

/// <summary>
///     Everything <c>/Purge</c> does, in order: reads the channel back a page at a time until the scan stops, then
///     deletes what it found a batch at a time, each announced to the delete log first. Every page is read before the
///     first delete. A failure in the first batch fails the command; a later one stops the purge, and the reply and the
///     mod log give what went.
/// </summary>
public static class PurgeMessages<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, IBotDeletionIO>,
        Has<Eff<RT>, ICommandIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IGuildIssueIO>
{
    public static Eff<RT, Reply> Run(PurgeRequest request) =>
        from scan in Scan(
            request,
            PurgeScan.Start(request.Target, request.Count, request.CommandMessage),
            PurgeWindow.Cutoff(request.Call.At)
        )
        let batches = PurgeBatches.Of(scan.Found, request.CommandMessage)
        from result in Delete(request, scan, batches, 0, true)
        from _ in Telemetry<RT>.Tag(
            Tags.Of(
                (ModerationTelemetry.PurgeScanned, scan.Scanned),
                (ModerationTelemetry.PurgeDeleted, result.DeletedCount),
                (ModerationTelemetry.PurgeStopTag, result.StopTag)
            )
        )
        select Replied(request, result);

    /// <summary>Reads pages until the scan stops.</summary>
    private static Eff<RT, PurgeScan> Scan(
        PurgeRequest request,
        PurgeScan scan,
        DateTimeOffset cutoff
    ) =>
        scan.NextPage.Match(
            page =>
                Discord<RT>
                    .GetMessages(request.Call.Guild, request.Channel, page.Before, page.Limit)
                    .Bind(messages =>
                        Scan(request, PurgeScan.Step(scan, messages, cutoff), cutoff)
                    ),
            () => Eff<RT, PurgeScan>.Pure(scan)
        );

    /// <summary>The batches in order; the first failing fails, a later one stops with what went.</summary>
    private static Eff<RT, PurgeResult> Delete(
        PurgeRequest request,
        PurgeScan scan,
        Seq<PurgeBatch> left,
        int deleted,
        bool first
    ) =>
        left.Head.Match(
            batch =>
                Attempted(request, batch, first)
                    .Bind(outcome =>
                        outcome.Match(
                            _ =>
                                Deleted(
                                    request,
                                    scan,
                                    left.Tail,
                                    deleted + PurgeBatches.Counted(batch, request.CommandMessage)
                                ),
                            error => Stopped(scan, deleted, error)
                        )
                    ),
            () =>
                Eff<RT, PurgeResult>.Pure(
                    new PurgeResult.Done(deleted, scan.Stop.IfNone(PurgeStop.End))
                )
        );

    /// <summary>The first batch's failure fails the command; a later one's is a value, unless stopping.</summary>
    private static Eff<RT, Fin<Unit>> Attempted(
        PurgeRequest request,
        PurgeBatch batch,
        bool first
    ) =>
        first
            ? DeleteBatch(request, batch).Map(Fin.Succ)
            : Boundary<RT>
                .Attempt(DeleteBatch(request, batch))
                .Bind(outcome =>
                    outcome.Match(
                        _ => Eff<RT, Fin<Unit>>.Pure(outcome),
                        error =>
                            Boundary<RT>.ShuttingDown.Bind(stopping =>
                                stopping
                                    ? Eff<RT, Fin<Unit>>.Fail(error)
                                    : Eff<RT, Fin<Unit>>.Pure(outcome)
                            )
                    )
                );

    /// <summary>Announced to the delete log, then deleted: one by the single delete, more in one bulk.</summary>
    private static Eff<RT, Unit> DeleteBatch(PurgeRequest request, PurgeBatch batch) =>
        from _ in BotDeletions<RT>.Expect(
            batch.Messages,
            new BotDeletion.Purged(request.Call.Acting.Invoker.User.Id)
        )
        from __ in Remove(request, batch)
        select unit;

    private static Eff<RT, Unit> Remove(PurgeRequest request, PurgeBatch batch) =>
        batch is PurgeBatch.Single single
            ? Discord<RT>.DeleteMessage(
                request.Channel,
                single.Message,
                PurgeMessages.Reason(request)
            )
            : Discord<RT>.BulkDelete(
                request.Call.Guild,
                request.Channel,
                batch.Messages,
                PurgeMessages.Reason(request)
            );

    /// <summary>The progress, while batches are left, then the next batch.</summary>
    private static Eff<RT, PurgeResult> Deleted(
        PurgeRequest request,
        PurgeScan scan,
        Seq<PurgeBatch> left,
        int deleted
    ) =>
        from _ in Effect.When(
            !left.IsEmpty,
            Command<RT>.Progress(
                PurgeMessages.ProgressTitle,
                PurgeMessages.Progress(deleted, scan.Found.Count),
                deleted,
                scan.Found.Count
            )
        )
        from result in Delete(request, scan, left, deleted, false)
        select result;

    private static Eff<RT, PurgeResult> Stopped(PurgeScan scan, int deleted, Error error) =>
        from _ in BotRefusals<RT>.Report(error, Category)
        from __ in Log<RT>.Information(
            Category,
            "A purge stopped after {Deleted} of {Asked} messages: {Reason}",
            deleted,
            scan.Found.Count,
            error.Message
        )
        select new PurgeResult.Stopped(deleted, scan.Found.Count, error).As();

    private const string Category = "Grimoire.Purge";

    private static Reply Replied(PurgeRequest request, PurgeResult result) =>
        result.DeletedCount > 0
            ? PurgeMessages.Reply(result).Logged(PurgeMessages.Log(request, result.DeletedCount))
            : PurgeMessages.Reply(result);
}

/// <summary>How a purge ended.</summary>
public closed record PurgeResult
{
    public int DeletedCount =>
        this switch
        {
            Done done => done.Deleted,
            Stopped stopped => stopped.Deleted,
        };

    /// <summary>The <c>grimoire.purge.stop</c> tag.</summary>
    public string StopTag =>
        this switch
        {
            Done { Stop: PurgeStop.ScanLimit } => "scan_limit",
            Done done => done.Stop.ToString().ToLowerInvariant(),
            Stopped => "failed",
        };

    /// <summary>Every batch went through; <paramref name="Deleted" /> is 0 when nothing matched.</summary>
    public sealed record Done(int Deleted, PurgeStop Stop) : PurgeResult;

    /// <summary>A later batch failed: <paramref name="Deleted" /> of the <paramref name="Asked" /> went.</summary>
    public sealed record Stopped(int Deleted, int Asked, Error Error) : PurgeResult;

    /// <summary>This case as a <see cref="PurgeResult" />.</summary>
    public PurgeResult As() => this;
}

public static class PurgeMessages
{
    /// <summary>The mod log line: who purged how many, whose, and where.</summary>
    [Pure]
    public static GuildLogMessage Log(PurgeRequest request, int deleted) =>
        GuildLogMessage.Text(
            request.Call.Guild,
            GuildLogType.Moderation,
            request.Call.At,
            $"{MentionText.Of(request.Call.Acting.Invoker.User.Id)} purged {Messages(deleted)}"
                + (
                    request.Target is PurgeTarget.Author(var user)
                        ? $" from {MentionText.Of(user.Id)}"
                        : ""
                )
                + $" in {MentionText.Of(request.Channel)}",
            GrimoireColor.Purple
        );

    /// <summary>"1 message", "3 messages".</summary>
    [Pure]
    public static string Messages(int count) => $"{count} {(count == 1 ? "message" : "messages")}";

    public const string LookedThroughLimit =
        "Looked through the newest 1000 messages in this channel.";

    public const string OlderMessagesStay =
        "Older messages stay: Discord bulk deletes only messages under 14 days old.";

    /// <summary>The counted progress: "Deleted 200 of 1000 messages…".</summary>
    [Pure]
    public static string Progress(int deleted, int total) =>
        $"Deleted {deleted} of {Messages(total)}…";

    public const string ProgressTitle = "Purging messages";
    public const string NothingToPurge = "No messages to purge.";

    /// <summary>The audit log's reason, in plain text, without mentions.</summary>
    [Pure]
    public static string Reason(PurgeRequest request) =>
        request.Target switch
        {
            PurgeTarget.Author(var user) =>
                $"/Purge of {user.Username.Value}'s messages by {request.Call.Acting.ModeratorName}",
            PurgeTarget.Everyone => $"/Purge by {request.Call.Acting.ModeratorName}",
        };

    /// <summary>The reply: green when every batch went, yellow when nothing was purged or a batch failed.</summary>
    [Pure]
    public static Reply Reply(PurgeResult result) =>
        result switch
        {
            PurgeResult.Done { Deleted: 0 } done => Functional.Boundary.Reply.Of(
                GrimoireColor.Yellow,
                WithStop(NothingToPurge, done.Stop)
            ),
            PurgeResult.Done done => Functional.Boundary.Reply.Of(
                GrimoireColor.Green,
                WithStop($"Purged {Messages(done.Deleted)}.", done.Stop)
            ),
            PurgeResult.Stopped stopped => Functional.Boundary.Reply.Of(
                GrimoireColor.Yellow,
                $"Purged {stopped.Deleted} of {Messages(stopped.Asked)}. Then Discord refused: {stopped.Error.Message}"
            ),
        };

    private static string WithStop(string text, PurgeStop stop) =>
        stop switch
        {
            PurgeStop.Age => $"{text}\n{OlderMessagesStay}",
            PurgeStop.ScanLimit => $"{text}\n{LookedThroughLimit}",
            _ => text,
        };
}
