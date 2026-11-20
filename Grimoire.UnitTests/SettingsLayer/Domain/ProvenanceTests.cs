// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Documents;

namespace Grimoire.UnitTests.SettingsLayer.Domain;

public sealed class ProvenanceTests
{
    [Fact]
    public void TheLegacyCopysSentinels_AreCopied()
        => Provenance.FromDatabase(0, DateTimeOffset.MinValue).ShouldBe(new Provenance.Copied());

    [Fact]
    public void AModeratorAndTime_AreWhoSetIt()
    {
        var at = new DateTimeOffset(2026, 11, 19, 10, 0, 0, TimeSpan.Zero);

        Provenance.FromDatabase(123, at).ShouldBe(new Provenance.SetBy(new ModeratorId(123), at));
    }

    [Theory]
    [InlineData(0UL, false)]
    [InlineData(5UL, true)]
    public void OnlyBothSentinelsTogether_AreTheCopy(ulong setBy, bool atTheStartOfTime)
    {
        var at = atTheStartOfTime ? DateTimeOffset.MinValue : DateTimeOffset.UnixEpoch;

        Provenance.FromDatabase(setBy, at).ShouldBeOfType<Provenance.SetBy>();
    }
}
