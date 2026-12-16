// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Data;

namespace Grimoire.Features.Moderation.PublishSins;

/// <summary>The published-message statements. Pure.</summary>
public static class PublishSql
{
    public const string StoredName = "PublishedMessages.Stored";
    public const string RememberName = "PublishedMessages.Remember";

    /// <summary>The public post made before for this sin and type, if any. A read, so it's retried.</summary>
    public static Sql Stored(SinId sin, PublishType what) =>
        Sql.Read(StoredName, """
                             SELECT "MessageId" FROM "PublishedMessages" WHERE "SinId" = @Sin AND "PublishType" = @Type
                             """, new { Sin = sin, Type = (int)what });

    /// <summary>
    ///     Remembers the post, replacing an older one's id, in one upsert. <c>FOR KEY SHARE</c> holds the sin against a
    ///     concurrent /Forget; a sin already forgotten writes nothing. Always one row: whether it was found.
    /// </summary>
    public static Sql Remember(SinId sin, PublishType what, MessageId message) =>
        Sql.Write(RememberName, """
                                WITH sin AS (
                                    SELECT "Id" FROM "Sins" WHERE "Id" = @Sin FOR KEY SHARE
                                ), saved AS (
                                    INSERT INTO "PublishedMessages" ("SinId", "PublishType", "MessageId")
                                    SELECT "Id", @Type, @Message FROM sin
                                    ON CONFLICT ("SinId", "PublishType") DO UPDATE SET "MessageId" = EXCLUDED."MessageId"
                                )
                                SELECT EXISTS (SELECT 1 FROM sin)
                                """, new { Sin = sin, Type = (int)what, Message = message });
}
