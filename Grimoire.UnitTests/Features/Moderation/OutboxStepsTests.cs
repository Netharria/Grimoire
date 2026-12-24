// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.Moderation;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Moderation;

public sealed class OutboxStepsTests
{
    private static readonly Error _failure = new Unavailable("Discord could not be reached.");

    [Fact]
    public async Task A_failure_outside_shutdown_does_nothing() =>
        await new TestEnv()
            .Run(OutboxSteps<GrimoireRuntime>.RethrowAtShutdown(_failure))
            .ShouldSucceed();
}
