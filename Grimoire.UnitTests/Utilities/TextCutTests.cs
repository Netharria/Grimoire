// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Utilities;

namespace Grimoire.UnitTests.Utilities;

public sealed class TextCutTests
{
    [Fact]
    public void ShortText_Unchanged() => TextCut.To("hello", 2000).ShouldBe("hello");

    [Fact]
    public void ExactLength_Unchanged()
    {
        var text = new string('a', 2000);
        TextCut.To(text, 2000).ShouldBe(text);
    }

    [Fact]
    public void OneOver_EndsWithEllipsis()
    {
        var result = TextCut.To(new string('a', 2001), 2000);
        result.Length.ShouldBe(2000);
        result.ShouldEndWith("…");
    }

    [Fact]
    public void NeverSplitsASurrogatePair() =>
        TextCut
            .To(new string('a', 98) + "\U0001F600" + new string('b', 10), 100)
            .ShouldBe(new string('a', 98) + "…");
}
