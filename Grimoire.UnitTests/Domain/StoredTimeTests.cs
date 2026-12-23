// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.UnitTests.Domain;

public sealed class StoredTimeTests
{
    private static readonly DateTimeOffset _at = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ATime_IsTruncatedToTheMicrosecond() =>
        StoredTime
            .Of(_at.AddTicks((TimeSpan.TicksPerMicrosecond * 3) + 7))
            .ShouldBe(_at.AddTicks(TimeSpan.TicksPerMicrosecond * 3));

    [Fact]
    public void AWholeMicrosecond_IsKept() => StoredTime.Of(_at).ShouldBe(_at);

    [Fact]
    public void ATimeWithAnOffset_IsTheSameInstantInUtc()
    {
        var stored = StoredTime.Of(_at.ToOffset(TimeSpan.FromHours(-5)));

        stored.Offset.ShouldBe(TimeSpan.Zero);
        stored.UtcDateTime.ShouldBe(_at.UtcDateTime);
    }
}
