// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.UnitTests.Functional.Fakes;

/// <summary>The live claims, which are in memory, with each claim journaled.</summary>
public sealed class FakeDeleteClaims(Journal journal) : IDeleteClaimIO
{
    private readonly LiveDeleteClaimIO _claims = new();

    public IO<Option<DeleteAuditEntry>> Claim(
        Seq<DeleteAuditEntry> candidates,
        ClaimRule rule,
        DateTimeOffset now
    ) =>
        IO.lift(() => journal.Add($"claims Claim {rule}"))
            .Bind(_ => this._claims.Claim(candidates, rule, now));
}
