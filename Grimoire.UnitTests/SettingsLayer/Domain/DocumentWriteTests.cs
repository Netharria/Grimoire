// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Documents;
using LanguageExt;

namespace Grimoire.UnitTests.SettingsLayer.Domain;

/// <summary>The pure write decision.</summary>
public sealed class DocumentWriteTests
{
    private static Fin<(ModuleStates, string)> TurnOn(ModuleStates modules) =>
        Fin.Succ((modules.With(ToggleableModule.Leveling, true), "turned on"));

    [Fact]
    public void WithNothingStored_TheChangeAppliesToEmpty_AsVersionOne()
    {
        var plan = DocumentWrite.Plan<ModuleStates, string>(None, TurnOn).ShouldSucceed();

        var insert = plan.ShouldBeOfType<WritePlan<ModuleStates, string>.Insert>();
        insert.Version.ShouldBe(1);
        insert.Document.ShouldBe(new ModuleStates { Leveling = true });
        insert.Result.ShouldBe("turned on");
    }

    [Fact]
    public void AChange_IsTheNextVersion()
    {
        var latest = new StoredDocument<ModuleStates>(4, new ModuleStates { UserLog = true });

        var insert = DocumentWrite
            .Plan<ModuleStates, string>(latest, TurnOn)
            .ShouldSucceed()
            .ShouldBeOfType<WritePlan<ModuleStates, string>.Insert>();

        insert.Version.ShouldBe(5);
        insert.Document.ShouldBe(new ModuleStates { UserLog = true, Leveling = true });
    }

    [Fact]
    public void AChangeThatLeavesItEqual_KeepsTheCurrentVersion()
    {
        var current = new ModuleStates { Leveling = true };

        DocumentWrite
            .Plan<ModuleStates, string>(new StoredDocument<ModuleStates>(2, current), TurnOn)
            .ShouldSucceed()
            .ShouldBe(new WritePlan<ModuleStates, string>.Keep(current));
    }

    [Fact]
    public void AnEqualButDifferentInstance_IsStillKept()
    {
        var current = new ModuleStates { Leveling = true };

        DocumentWrite
            .Plan<ModuleStates, Unit>(new StoredDocument<ModuleStates>(1, current), _ =>
                (new ModuleStates { Leveling = true }, unit)
            )
            .ShouldSucceed()
            .ShouldBeOfType<WritePlan<ModuleStates, Unit>.Keep>();
    }

    [Fact]
    public void ARefusedChange_FailsThePlan_WithItsError() =>
        DocumentWrite
            .Plan<ModuleStates, Unit>(None, _ =>
                Fin.Fail<(ModuleStates, Unit)>(new Invalid("refused"))
            )
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("refused");
}
