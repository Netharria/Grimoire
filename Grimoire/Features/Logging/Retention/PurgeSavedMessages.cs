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
///     Deletes the oldest saved messages created at or before the cutoff, at most a batch, with their history,
///     attachments, reactions and proxy links.
/// </summary>
public static class PurgeSavedMessages<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>
{
    public static Eff<RT, Unit> Run(DateTimeOffset cutoff, int batch) =>
        from deleted in Db<RT>.Execute(RetentionSql.PurgeMessages(cutoff, batch))
        from _ in RetentionTelemetry<RT>.Deleted(RetainedTable.Messages, deleted)
        select unit;
}
