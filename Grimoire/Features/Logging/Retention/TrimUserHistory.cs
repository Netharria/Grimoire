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

namespace Grimoire.Features.Logging.Retention;

/// <summary>
///     Trims every member's avatars and display names (per guild) and every user's usernames to the newest
///     <c>keep</c>, in one statement.
/// </summary>
public static class TrimUserHistory<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>
{
    public static Eff<RT, Unit> Run(int keep) =>
        from trimmed in Db<RT>.WriteReturning<RetentionSql.TrimmedCounts>(RetentionSql.TrimHistory(keep))
        from _ in RetentionTelemetry<RT>.Deleted(RetainedTable.Avatars, trimmed.Avatars)
        from __ in RetentionTelemetry<RT>.Deleted(RetainedTable.DisplayNames, trimmed.DisplayNames)
        from ___ in RetentionTelemetry<RT>.Deleted(RetainedTable.Usernames, trimmed.Usernames)
        select unit;
}
