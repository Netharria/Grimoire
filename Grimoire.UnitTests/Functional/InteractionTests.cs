// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Functional.Boundary;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Functional;

public sealed class InteractionTests
{
    private static Interaction Submitted =>
        new(
            Slash("interaction"),
            new InteractionId("cc", "save", "0"),
            InteractionSource.Modal,
            false,
            [],
            [("content", "hello")],
            None
        );

    [Fact]
    public void A_field_is_its_text() => Submitted.Field("content").ShouldBe("hello");

    [Fact]
    public void A_field_left_out_is_empty() => Submitted.Field("title").ShouldBe("");
}
