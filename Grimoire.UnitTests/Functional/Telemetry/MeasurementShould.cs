// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.UnitTests.Functional.Telemetry;

/// <summary>Assertions on a measurement the listener saw.</summary>
internal static class MeasurementShould
{
    public static void ShouldMeasure(
        this (string Instrument, double Value, Dictionary<string, object?> Tags) measured,
        string instrument,
        double value,
        Dictionary<string, object?> tags
    )
    {
        measured.Instrument.ShouldBe(instrument);
        measured.Value.ShouldBe(value);
        measured.Tags.ShouldBe(tags, ignoreOrder: true);
    }
}
