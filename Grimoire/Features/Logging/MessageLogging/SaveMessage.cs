// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Messages;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Logging.MessageLogging;

/// <summary>
///     The <c>message_log</c> step of <c>HandleMessage</c>, which applies the module, kind and poster gate: saves the
///     message unless an override says its channel isn't logged.
/// </summary>
public static class SaveMessage<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Unit> Run(MessageContext message) =>
        Settings<RT>
            .Read<MessageLogOverrides>(message.Guild)
            .Bind(overrides =>
                overrides.ShouldLog(message.Channel, message.Parents)
                    ? Save(message)
                    : MessageLogTelemetry<RT>.Logged(MessageLogged.NotLogged)
            );

    private static Eff<RT, Unit> Save(MessageContext message) =>
        from record in Checked(message)
        from saved in Db<RT>.WriteReturning<int>(MessageLogSql.Save(record))
        from _ in MessageLogTelemetry<RT>.Logged(
            saved > 0 ? MessageLogged.Saved : MessageLogged.Replayed
        )
        select unit;

    private static Eff<RT, MessageRecord> Checked(MessageContext message) =>
        MessageRecord
            .Of(message)
            .ToFin()
            .Match(Eff<RT, MessageRecord>.Pure, Eff<RT, MessageRecord>.Fail);
}

/// <summary>A message as the log saves it, checked.</summary>
public sealed record MessageRecord(
    MessageId Id,
    GuildId Guild,
    ChannelId Channel,
    UserId Author,
    DateTimeOffset CreatedAt,
    MessageContent Content,
    Option<MessageId> ReplyTo,
    Seq<(AttachmentId Id, AttachmentUrl Url)> Attachments
)
{
    /// <summary>Invalid when the text is over 4,000 characters. Pure.</summary>
    [Pure]
    public static Validation<Error, MessageRecord> Of(MessageContext message) =>
        MessageContent
            .Create(message.Copy.Content)
            .Map(content => new MessageRecord(
                message.Message,
                message.Guild,
                message.Channel,
                message.Copy.Author,
                message.Copy.CreatedAt,
                content,
                message.Copy.ReplyTo,
                message.Copy.Attachments
            ));
}
