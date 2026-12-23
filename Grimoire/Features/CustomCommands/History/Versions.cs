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

namespace Grimoire.Features.CustomCommands.History;

/// <summary>A command's versions, read for the history command and the version picker.</summary>
public static class Versions<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>A page of versions numbered <paramref name="upTo" /> or lower, or the newest when None.</summary>
    public static Eff<RT, VersionPage> Page(
        GuildId guild,
        CustomCommandName name,
        Option<int> upTo
    ) =>
        Db<RT>
            .Query<CustomCommandSql.VersionRow>(
                CustomCommandSql.VersionPage(guild, name, upTo, VersionPage.Size)
            )
            .Map(rows => new VersionPage(
                rows.Map(row => row.ToEntry()),
                rows.Head.Map(row => row.Total).IfNone(0)
            ));

    /// <summary>The whole version <paramref name="entry" /> lists; <c>NotFound</c> once it was forgotten.</summary>
    public static Eff<RT, CommandVersion> Version(
        GuildId guild,
        CustomCommandName name,
        VersionEntry entry
    ) =>
        Find(guild, name, entry)
            .Bind(found => Effect.Require<RT, CommandVersion>(found, NotFound(name)));

    /// <summary>The whole version <paramref name="entry" /> lists; None once it was forgotten.</summary>
    public static Eff<RT, Option<CommandVersion>> Find(
        GuildId guild,
        CustomCommandName name,
        VersionEntry entry
    ) =>
        Db<RT>
            .QueryOptional<CustomCommandSql.CommandRow>(
                CustomCommandSql.Version(guild, name, entry.CreatedAt)
            )
            .Map(row => row.Map(found => new CommandVersion(found.ToCommand(), entry.Number)));

    public static NotFound NotFound(CustomCommandName name) =>
        new($"Version not found for command `{name}`.");
}
