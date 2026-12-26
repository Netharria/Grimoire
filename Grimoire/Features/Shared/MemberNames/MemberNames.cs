// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.MemberNames;

/// <summary>Members' stored names, for a report that names them by text.</summary>
public static class MemberNames<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>
{
    private const string Category = "Grimoire.MemberNames";

    /// <summary>
    ///     Each of <paramref name="users" /> that has a stored name, as <see cref="MemberNameWithId.Of" /> writes it. No
    ///     query without users. A failed read is logged and names nobody.
    /// </summary>
    public static Eff<RT, HashMap<UserId, string>> Of(GuildId guild, Seq<UserId> users) =>
        users.IsEmpty
            ? Eff<RT, HashMap<UserId, string>>.Pure([])
            : Db<RT>
                .Query<MemberNameSql.Named>(MemberNameSql.Of(guild, users.Distinct()))
                .Map(MemberNamesOf.Rows)
                .Match(Fin.Succ, Fin.Fail<HashMap<UserId, string>>)
                .Bind(result =>
                    result.Match(Eff<RT, HashMap<UserId, string>>.Pure, error =>
                        Unread(guild, error)
                    )
                );

    private static Eff<RT, HashMap<UserId, string>> Unread(GuildId guild, Error error) =>
        Log<RT>
            .Warning(
                Category,
                Boundary<RT>.ExceptionOf(error),
                "Could not read member names for guild {GuildId}: {Reason}",
                guild,
                error.Message
            )
            .Map(_ => HashMap<UserId, string>());
}

public static class MemberNamesOf
{
    /// <summary>The rows' names by member, leaving out a member with neither name.</summary>
    [Pure]
    public static HashMap<UserId, string> Rows(Seq<MemberNameSql.Named> rows) =>
        toHashMap(
            rows.Choose(row =>
                MemberNameWithId
                    .Of(Optional(row.DisplayName), Optional(row.Username), row.User)
                    .Map(name => (row.User, name))
            )
        );
}
