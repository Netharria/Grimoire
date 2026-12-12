// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Attributes;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Shared;

/// <summary>The <c>[RequireModuleEnabled]</c> check reads a failed lookup as a failure, not as "disabled".</summary>
public sealed class RequireModuleEnabledCheckTests
{
    [Fact]
    public void On_Passes()
        => RequireModuleEnabledCheck.Answer(true, _ => throw new InvalidOperationException()).ShouldBeNull();

    [Fact]
    public void Off_SaysDisabled()
        => RequireModuleEnabledCheck.Answer(false, _ => throw new InvalidOperationException())
            .ShouldBe("This module is disabled in this server.");

    [Fact]
    public void AFailedLookup_SaysTheSettingsCouldNotBeLoaded_AndReportsIt()
    {
        Error? reported = null;

        RequireModuleEnabledCheck.Answer(Fin.Fail<bool>(new Unavailable("down")), error => reported = error)
            .ShouldBe("Could not load this server's settings. Please try again later.");
        reported.ShouldBeOfType<Unavailable>();
    }
}
