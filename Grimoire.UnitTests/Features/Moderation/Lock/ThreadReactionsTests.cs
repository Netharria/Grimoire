// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Lock;

namespace Grimoire.UnitTests.Features.Moderation.Lock;

/// <summary>Which reactions the thread lock looks at.</summary>
public sealed class ThreadReactionsTests
{
    [Theory]
    [InlineData(true, 40UL, true)]
    [InlineData(false, 40UL, false)]
    [InlineData(true, 2UL, false)]
    public void AReactionInAThread_ByAnyoneButTheBot_IsWatched(
        bool inThread,
        ulong user,
        bool watched
    ) => ThreadReactions.Watched(inThread, user, 2).ShouldBe(watched);
}
