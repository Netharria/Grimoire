// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.MessageLogging;
using Grimoire.IntegrationTests.Database.Dapper;
using LanguageExt;

namespace Grimoire.IntegrationTests.Logging;

/// <summary>Test reads of the logging tables, through the production statements where one reads them back.</summary>
internal static class LoggingRows
{
    /// <summary>A saved message with its history, as the delete log reads it.</summary>
    public static async Task<Option<StoredMessage>> MessageAsync(this DatabaseTestEnv rows, GuildId guild,
        MessageId message)
        => (await rows.Optional<MessageLogSql.StoredRow>(MessageLogSql.ForDelete(guild, message)))
            .Map(row => row.ToStored());

    /// <summary>A message's recorded reactions, present or removed, as the delete logs read them.</summary>
    public static async Task<Seq<StoredReaction>> ReactionsAsync(this DatabaseTestEnv rows, MessageId message)
        => (await rows.Query<MessageLogSql.StoredReactionRow>(MessageLogSql.ReactionsOf([message])))
            .Map(row => row.ToStored());
}
