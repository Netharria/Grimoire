// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.UnitTests.Domain;

/// <summary>
///     The optional reason a sin starts with. The [Obsolete] <c>Sin.For…</c> bridge these tests used to cover went with
///     its last caller, the spam filter (spec 3.7); a sin is recorded as a <see cref="NewSin" />: see
///     <see cref="NewSinTests" />.
/// </summary>
public sealed class SinTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void CreateIfNotBlank_TreatsNothingOrWhitespaceAsNoReason(string? input)
        => ModerationReason.CreateIfNotBlank(input).ShouldSucceed().IsNone.ShouldBeTrue();

    [Fact]
    public void CreateIfNotBlank_KeepsARealReason_Trimmed()
        => ModerationReason.CreateIfNotBlank("  rude  ").ShouldSucceed().ShouldBe(ModerationReason.Create("rude").ShouldSucceed());
}
