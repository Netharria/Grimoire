// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Logging.MessageLogging;

[UsedImplicitly]
internal sealed class MessageEditEvents(EventRunner runner) : IEventHandler<MessageUpdatedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, MessageUpdatedEventArgs args) =>
        EditedMessage
            .From(args)
            .Match(
                edit =>
                    runner.Run(LogEdit<GrimoireRuntime>.Handler, edit.Guild, () =>
                        LogEdit<GrimoireRuntime>.Run(edit)
                    ),
                () => Task.CompletedTask
            );
}

/// <summary>An edit, copied from the event.</summary>
/// <param name="At">Discord's edit time.</param>
public sealed record EditedMessage(
    GuildId Guild,
    ChannelId Channel,
    string ChannelName,
    MessageId Message,
    string After,
    DateTimeOffset At
)
{
    /// <summary>The edit an event reports, through <see cref="Of" />.</summary>
    public static Option<EditedMessage> From(MessageUpdatedEventArgs args) =>
        Of(
            args.Guild?.Id,
            new EditedPlace(
                args.Channel.GetChannelId(),
                args.Channel.Name,
                args.Message.GetMessageId()
            ),
            CachedAuthor.Of(
                args.Message.WebhookId is not null,
                args.Message.Author?.Id,
                args.Message.Author?.IsBot ?? false
            ),
            args.Message.EditedTimestamp,
            args.MessageBefore?.Content,
            args.Message.Content
        );

    /// <summary>
    ///     None for a DM, a bot's message (the bot's own included; a webhook's is kept), an update that isn't an edit
    ///     (no edit time), or one whose cached text is the same.
    /// </summary>
    [Pure]
    public static Option<EditedMessage> Of(
        ulong? guild,
        EditedPlace place,
        Option<CachedAuthor> author,
        DateTimeOffset? editedAt,
        string? before,
        string after
    ) =>
        guild is null
        || author.Exists(known => known is CachedAuthor.Bot)
        || editedAt is null
        || (before is not null && string.Equals(before, after, StringComparison.Ordinal))
            ? None
            : new EditedMessage(
                new GuildId(guild.Value),
                place.Channel,
                place.ChannelName,
                place.Message,
                after,
                editedAt.Value
            );
}

/// <summary>Where an edited message is.</summary>
public sealed record EditedPlace(ChannelId Channel, string ChannelName, MessageId Message);

public static class LogEdit<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildLogIO>
{
    public const string Handler = "MessageUpdated";

    public static Eff<RT, Unit> Run(EditedMessage edit) =>
        Settings<RT>
            .IsEnabled(edit.Guild, Module.MessageLog)
            .Bind(enabled => enabled ? Checked(edit) : Effect.Done<RT>());

    private static Eff<RT, Unit> Checked(EditedMessage edit) =>
        MessageContent
            .Create(edit.After)
            .ToFin()
            .Match(after => Read(edit, after), Eff<RT, Unit>.Fail);

    private static Eff<RT, Unit> Read(EditedMessage edit, MessageContent after) =>
        Db<RT>
            .QueryOptional<MessageLogSql.StoredRow>(MessageLogSql.ForEdit(edit.Guild, edit.Message))
            .Bind(row =>
                row.Match(
                    found => Decide(edit, found.ToStored(), after),
                    () => MessageLogTelemetry<RT>.Logged(MessageLogged.Unsaved)
                )
            );

    private static Eff<RT, Unit> Decide(
        EditedMessage edit,
        StoredMessage stored,
        MessageContent after
    ) =>
        EditDecision.Of(stored, after) switch
        {
            EditDecision.Record(var before, _) => Record(edit, stored, before, after),
            EditDecision.Ignore(var why) => MessageLogTelemetry<RT>.Logged(why),
        };

    private static Eff<RT, Unit> Record(
        EditedMessage edit,
        StoredMessage stored,
        Option<MessageContent> before,
        MessageContent after
    ) =>
        from recorded in Db<RT>.Execute(MessageLogSql.RecordEdit(edit.Message, after, edit.At))
        from _ in MessageLogTelemetry<RT>.Logged(
            recorded > 0 ? MessageLogged.Recorded : MessageLogged.AlreadyDeleted
        )
        from __ in Effect.When(recorded > 0, Post(edit, stored, before, after))
        select unit;

    private static Eff<RT, Unit> Post(
        EditedMessage edit,
        StoredMessage stored,
        Option<MessageContent> before,
        MessageContent after
    ) =>
        GuildLogs<RT>.PostEach(
            edit.Guild,
            GuildLogType.MessageEdited,
            Eff<RT, Seq<GuildLogMessage>>.Lift(() =>
                MessageLogEmbeds
                    .Edited(stored, edit, before, after)
                    .Map(embed =>
                        GuildLogMessage.Embed(
                            edit.Guild,
                            GuildLogType.MessageEdited,
                            edit.At,
                            embed.Build()
                        )
                    )
            )
        );
}

/// <summary>What an edit does to the log.</summary>
public closed record EditDecision
{
    /// <summary>Ignored when deleted or unchanged (compared ordinally); otherwise recorded. Pure.</summary>
    [Pure]
    public static EditDecision Of(StoredMessage stored, MessageContent after) =>
        stored.State switch
        {
            MessageState.Live(var before)
                when before.Map(text => text.Value) == Some(after.Value) => new Ignore(
                MessageLogged.Unchanged
            ),
            MessageState.Live(var before) => new Record(before, after),
            MessageState.Deleted => new Ignore(MessageLogged.AlreadyDeleted),
        };

    /// <summary>The message is deleted, or its text didn't change.</summary>
    public sealed record Ignore(MessageLogged Why) : EditDecision;

    public sealed record Record(Option<MessageContent> Before, MessageContent After) : EditDecision;

    /// <summary>This case as a <see cref="EditDecision" />.</summary>
    public EditDecision As() => this;
}
