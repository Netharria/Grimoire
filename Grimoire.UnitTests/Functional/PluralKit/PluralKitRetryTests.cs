// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Functional.PluralKit;

namespace Grimoire.UnitTests.Functional.PluralKit;

public sealed class PluralKitRetryTests
{
    [Fact]
    public void TheReadSchedule_IsTwoRetries_DoublingFromHalfASecond()
    {
        var delays = PluralKitRetry.Reads.Run().Take(10).Select(delay => (double)delay).ToList();

        delays.Count.ShouldBe(2);
        delays[0].ShouldBeInRange(450, 550);
        delays[1].ShouldBeInRange(900, 1100);
    }
}
