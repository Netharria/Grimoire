// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;

namespace Grimoire.UnitTests.Functional.Discord;

public sealed class AuditLogReasonTests
{
    [Fact]
    public void AReasonOfTheLimit_IsKept()
    {
        var reason = new string('a', AuditLogReason.MaxLength);
        AuditLogReason.Fit(reason).ShouldBe(reason);
    }

    [Fact]
    public void ALongerReason_IsCutToTheLimit_WithAnEllipsis()
    {
        var fitted = AuditLogReason.Fit(new string('a', 1000));

        fitted.Length.ShouldBe(AuditLogReason.MaxLength);
        fitted.ShouldBe(new string('a', AuditLogReason.MaxLength - 1) + "…");
    }

    [Fact]
    public void TheCut_NeverSplitsASurrogatePair() =>
        AuditLogReason
            .Fit(new string('a', 510) + "\U0001F600" + new string('b', 10))
            .ShouldBe(new string('a', 510) + "…");

    [Fact]
    public void AnEmptyReason_IsKept() => AuditLogReason.Fit(string.Empty).ShouldBe(string.Empty);
}
