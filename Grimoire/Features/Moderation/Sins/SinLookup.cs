// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.Sins;

/// <summary>The one lookup of "this guild's sin" the admin commands and /Publish share.</summary>
public static class SinLookup<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>The sin, if it's in this guild; otherwise <c>NotFound</c>. A read, so it's retried.</summary>
    public static Eff<RT, FoundSin> Find(GuildId guild, SinId sin) =>
        Db<RT>
            .QueryOptional<SinSql.FoundRow>(SinSql.Find(guild, sin))
            .Bind(row =>
                Effect.Require<RT, FoundSin>(
                    row.Map(found => found.ToFound()),
                    new NotFound(NotFoundMessage)
                )
            );

    /// <summary>The one rendering of a miss: NotFound, so yellow and ephemeral.</summary>
    public const string NotFoundMessage = "Could not find a sin with that ID.";
}
