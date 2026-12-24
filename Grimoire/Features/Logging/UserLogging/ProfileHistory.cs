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
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Logging.UserLogging;

/// <summary>Reads and writes a member's history.</summary>
public static class ProfileHistory<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>
{
    public static Eff<RT, StoredProfile> Latest(GuildId guild, UserId user) =>
        Db<RT>
            .QuerySingle<UserLogSql.LatestRow>(UserLogSql.Latest(guild, user))
            .Map(row => row.ToStored());

    /// <summary>
    ///     Writes the changed values in one transaction under the user's lock. Nothing to write writes nothing.
    /// </summary>
    public static Eff<RT, Unit> Record(
        MemberProfile profile,
        Seq<ProfileChange> changes,
        DateTimeOffset at
    ) =>
        Effect.Unless(
            changes.IsEmpty,
            Db<RT>.Transaction(session =>
                from _ in session.Execute(UserLogSql.Lock(profile.User))
                from __ in session.Execute(
                    UserLogSql.Record(profile, changes.Map(change => change.Field), at)
                )
                select unit
            )
        );
}
