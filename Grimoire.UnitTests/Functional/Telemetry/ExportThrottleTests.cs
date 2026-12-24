// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Diagnostics.Tracing;
using Grimoire.Functional.Telemetry;

namespace Grimoire.UnitTests.Functional.Telemetry;

/// <summary>Which OpenTelemetry SDK warnings reach the log, at most once a minute each.</summary>
public sealed class ExportThrottleTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("OpenTelemetry-Exporter-OpenTelemetryProtocol", true)]
    [InlineData("OpenTelemetry-Sdk", true)]
    [InlineData("Microsoft-Extensions-Logging", false)]
    [InlineData("opentelemetry-sdk", false)]
    public void OnlyTheSdksSources_AreHeard(string source, bool heard) =>
        ExportThrottle.Listens(source).ShouldBe(heard);

    [Theory]
    [InlineData(EventLevel.Critical, true)]
    [InlineData(EventLevel.Error, true)]
    [InlineData(EventLevel.Warning, true)]
    [InlineData(EventLevel.Informational, false)]
    [InlineData(EventLevel.Verbose, false)]
    public void AFirstEvent_IsWritten_WhenAWarningOrWorse(EventLevel level, bool written) =>
        ExportThrottle.Writes(level, None, _now).ShouldBe(written);

    [Theory]
    [InlineData(59, false)]
    [InlineData(60, true)]
    [InlineData(61, true)]
    public void ARepeat_IsWritten_OnlyAMinuteAfterTheLast(int secondsSince, bool written) =>
        ExportThrottle
            .Writes(EventLevel.Warning, Some(_now.AddSeconds(-secondsSince)), _now)
            .ShouldBe(written);

    [Fact]
    public void TheMessage_IsTheTemplateFilledFromThePayload() =>
        ExportThrottle
            .MessageOf("Export failed: {0} ({1})", ["timeout", 3], "ExportFailed")
            .ShouldBe("Export failed: timeout (3)");

    [Fact]
    public void TheMessage_IsTheTemplate_WithoutAPayload() =>
        ExportThrottle.MessageOf("Dropped {0}", [], "Dropped").ShouldBe("Dropped {0}");

    [Fact]
    public void TheMessage_IsTheEventsName_WithoutATemplate() =>
        ExportThrottle.MessageOf(null, ["x"], "ExportFailed").ShouldBe("ExportFailed");

    [Fact]
    public void TheMessage_IsGeneric_WithNothingElse() =>
        ExportThrottle.MessageOf(null, null, null).ShouldBe("an SDK warning");

    [Fact]
    public void AnEmptyTemplate_IsKept_OverTheEventsName() =>
        ExportThrottle.MessageOf("", ["x"], "ExportFailed").ShouldBe("");
}
